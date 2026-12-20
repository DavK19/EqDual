using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EqDual.Core.Util;

namespace EqDual.Core.Foreground;

/// <summary>App en primer plano.</summary>
/// <param name="Exe">Nombre del ejecutable (<c>msedge.exe</c>): identificador estable, el que se usa en las reglas.</param>
/// <param name="DisplayName">Nombre visible (<c>Microsoft Edge</c>), solo para mostrar.</param>
/// <param name="ProcessId">Proceso concreto (0 si no se sabe, p. ej. una regla creada desde un .exe).</param>
public sealed record ForegroundApp(string Exe, string DisplayName, uint ProcessId = 0);

/// <summary>
/// Avisa cuando cambia la app en primer plano, con <c>SetWinEventHook</c> fuera de proceso:
/// Windows notifica a esta app y no se inyecta nada en otros procesos (ni en juegos con anti-cheat).
/// IMPORTANTE: debe crearse en un hilo con bucle de mensajes (el hilo de la interfaz WPF).
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    // Alt-tab rápido o menús emergentes producen varios cambios seguidos: se avisa del último
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly Native.WinEventDelegate _callback; // referencia viva: si el GC la recoge, Windows llamaría a memoria liberada
    private readonly IntPtr _hook;
    private readonly Timer _debounceTimer;
    private const int MaxStoreRetries = 3;
    private int _storeRetries;

    // Leer los metadatos de un .exe toca el disco: se guarda el resultado por ruta
    private static readonly ConcurrentDictionary<string, string?> VersionNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (string Title, uint Pid)> WindowNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Se lanza (en un hilo del sistema) con la app en primer plano, o <c>null</c> si no se pudo leer.</summary>
    public event Action<ForegroundApp?>? ForegroundChanged;

    public ForegroundWatcher()
    {
        _debounceTimer = new Timer(_ =>
        {
            // Callback de temporizador del sistema: una excepción sin capturar cerraría la app
            try
            {
                var app = CurrentApp();
                // Una app de la Store recién enfocada puede mostrar el marco antes de acoplar su ventana real:
                // se vuelve a mirar unas veces antes de dar por bueno "ApplicationFrameHost"
                if (app is not null && IsStoreHost(app.Exe) && Interlocked.Increment(ref _storeRetries) <= MaxStoreRetries)
                {
                    _debounceTimer!.Change(Debounce, Timeout.InfiniteTimeSpan);
                    return;
                }
                ForegroundChanged?.Invoke(app);
            }
            catch (Exception ex)
            {
                Log.Error($"Error al procesar el cambio de app en primer plano: {ex}");
            }
        });
        _callback = (_, _, _, _, _, _, _) =>
        {
            Interlocked.Exchange(ref _storeRetries, 0); // un cambio de foco real reinicia los reintentos
            _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
        };
        _hook = Native.SetWinEventHook(Native.EventSystemForeground, Native.EventSystemForeground, IntPtr.Zero,
            _callback, 0, 0, Native.WinEventOutOfContext | Native.WinEventSkipOwnProcess);
        if (_hook == IntPtr.Zero) Log.Error("No se pudo instalar el hook de primer plano");
    }

    /// <summary>App de la ventana en primer plano ahora mismo.</summary>
    public static ForegroundApp? CurrentApp()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || ProcessInfo.ExePath(pid) is not { } path) return null;
        // Respaldo si el proceso no tiene ventana principal con título: la ventana raíz de la que tiene el foco
        // (si es un diálogo, normalmente la ventana que lo abrió). Solo se llega aquí con ejecutables sin nombre en
        // sus metadatos, en la práctica juegos; el caso raro de un diálogo dando el nombre se acepta
        var frame = Native.GetAncestor(hwnd, Native.GaRootOwner);
        // Solo si es del mismo proceso y visible: la ventana de otro programa nunca da el nombre, y si la raíz es
        // una ventana oculta del framework (WinForms, Delphi) se usa la propia ventana con el foco
        Native.GetWindowThreadProcessId(frame, out var framePid);
        if (framePid != pid) frame = IntPtr.Zero;
        else if (!Native.IsWindowVisible(frame)) frame = hwnd;

        // Las apps de la Microsoft Store se dibujan dentro de una ventana de ApplicationFrameHost.exe:
        // la app real es el proceso de su ventana hija (si no se encuentra, p. ej. minimizada, queda el host)
        if (IsStoreHost(Path.GetFileName(path))
            && StoreAppPid(hwnd, pid) is { } appPid
            && ProcessInfo.ExePath(appPid) is { } appPath)
        {
            path = appPath;
            pid = appPid; // el título debe salir de la app, no del host compartido
            frame = hwnd; // ...salvo que la app no tenga ventana propia: entonces el del marco que la contiene
        }
        return new ForegroundApp(Path.GetFileName(path), DisplayNameFor(path, pid, frame), pid);
    }

    /// <summary>
    /// Si la ventana en primer plano es de ese proceso, sin barra de título ni maximizada, y cubre todo su monitor:
    /// juegos en pantalla completa o sin bordes. Una ventana normal maximizada no cuenta (con la barra de tareas
    /// oculta también cubre el monitor). Videos o presentaciones a pantalla completa sí pueden contar.
    /// </summary>
    public static bool IsForegroundFullscreen(uint pid)
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out var owner);
        if (owner != pid || Native.IsZoomed(hwnd)) return false;
        if ((Native.GetWindowLong(hwnd, Native.GwlStyle) & Native.WsCaption) == Native.WsCaption) return false;
        if (!Native.GetWindowRect(hwnd, out var r)) return false;
        var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>() };
        if (!Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, Native.MonitorDefaultToNearest), ref info)) return false;
        var m = info.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>
    /// Nombre visible de un ejecutable: la "descripción del archivo" (la que muestra el Administrador de tareas) o
    /// el nombre del producto. Muchos juegos no traen ninguno (cs2.exe): entonces se usa el título de su ventana
    /// ("Counter-Strike 2"), si se conoce, y como último recurso el nombre del .exe sin extensión.
    /// </summary>
    /// <param name="pid">Proceso de la app, para leer el título de su ventana principal.</param>
    /// <remarks>
    /// Se usa la ventana principal del proceso (no la que tenga el foco, que puede ser un diálogo) y se conserva
    /// un título mientras viva el proceso del que salió: así el nombre no cambia con cada título ("Cargando…")
    /// ni entre varios procesos del mismo exe, y no reescribe la regla en cada Alt+Tab. Al cerrarse ese proceso
    /// (al reabrir la app) se vuelve a leer.
    /// </remarks>
    /// <param name="window">Ventana conocida de la app, por si el proceso no tiene ventana principal propia (las
    /// apps de la Store se dibujan dentro del marco de ApplicationFrameHost, que lleva el título).</param>
    public static string DisplayNameFor(string path, uint? pid = null, IntPtr window = default)
    {
        if (VersionNames.GetOrAdd(path, ReadVersionName) is { } name) return name;
        if (WindowNames.TryGetValue(path, out var known) && IsAlive(known.Pid)) return known.Title;
        var title = pid is { } p ? MainWindowTitle(p)?.Trim() : null;
        if (string.IsNullOrEmpty(title) && window != IntPtr.Zero) title = WindowTitle(window)?.Trim();
        if (string.IsNullOrEmpty(title) || pid is null) return known.Title ?? Path.GetFileNameWithoutExtension(path);
        // Primer título del proceso, guardado mientras viva: el nombre (y la regla en settings.json) cambia como
        // mucho una vez por cada apertura de la app
        WindowNames[path] = (title, pid.Value);
        return title;
    }

    /// <summary>Cuándo se inició el proceso, o <c>null</c> si no se puede saber (p. ej. sin acceso).</summary>
    public static DateTime? StartTime(uint pid)
    {
        var handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            return Native.GetProcessTimes(handle, out var created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created) : null;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    /// <summary>
    /// Si el proceso sigue abierto. Con acceso denegado (juegos con anticheat, procesos elevados) se da por vivo:
    /// si no, su nombre se releería en cada llamada.
    /// </summary>
    public static bool IsAlive(uint pid)
    {
        var handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() == Native.ErrorAccessDenied;
        try
        {
            return Native.GetExitCodeProcess(handle, out var code) && code == Native.StillActive;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    private static string? WindowTitle(IntPtr window)
    {
        var text = new System.Text.StringBuilder(256);
        return Native.GetWindowText(window, text, text.Capacity) > 0 ? text.ToString() : null;
    }

    private static string? MainWindowTitle(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.MainWindowTitle;
        }
        catch (Exception)
        {
            return null; // ya cerrado o sin acceso
        }
    }

    private static bool IsStoreHost(string exe) => exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Proceso de la primera ventana hija que no pertenece al host (la de la app de la Store).</summary>
    private static uint? StoreAppPid(IntPtr hostWindow, uint hostPid)
    {
        uint? found = null;
        Native.EnumChildWindows(hostWindow, (child, _) =>
        {
            Native.GetWindowThreadProcessId(child, out var childPid);
            if (childPid == 0 || childPid == hostPid) return true; // seguir buscando
            found = childPid;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// Nombre declarado por la app, o <c>null</c> si no trae uno útil: para apps de la Microsoft Store, el del
    /// paquete (el que muestra el menú Inicio); si no, la descripción o el producto del ejecutable. Un nombre igual
    /// al del archivo solo vale si es una palabra limpia (solo letras y espacios, como "Discord" en Discord.exe):
    /// "WhatsApp.Root", "MyGame-Win64-Shipping" o "cs2" son valores por defecto del proyecto y se ignoran.
    /// </summary>
    private static string? ReadVersionName(string path)
    {
        if (PackageDisplayName(path) is { } packaged) return packaged;
        var fileName = Path.GetFileNameWithoutExtension(path);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            foreach (var candidate in new[] { info.FileDescription, info.ProductName })
                if (!string.IsNullOrWhiteSpace(candidate) && !IsTechnicalDefault(candidate.Trim(), fileName))
                    return candidate.Trim();
        }
        catch (Exception)
        {
            // Sin acceso a los metadatos o ruta rara
        }
        return null;
    }

    private static bool IsTechnicalDefault(string name, string fileName) =>
        name.Equals(fileName, StringComparison.OrdinalIgnoreCase) && !name.All(c => char.IsLetter(c) || c == ' ');

    /// <summary>Nombre de una app empaquetada (carpeta WindowsApps), leído de su AppxManifest.xml.</summary>
    private static string? PackageDisplayName(string path)
    {
        const string marker = @"\WindowsApps\";
        var i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = path[(i + marker.Length)..];
        var slash = rest.IndexOf('\\');
        if (slash < 0) return null;
        var packageFullName = rest[..slash];
        var manifestPath = Path.Combine(path[..(i + marker.Length)], packageFullName, "AppxManifest.xml");
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(manifestPath);
            var all = doc.Descendants().ToList();
            var exe = Path.GetFileName(path);
            // La aplicación del paquete cuyo ejecutable es este; si no, el nombre del paquete
            var app = all.FirstOrDefault(e => e.Name.LocalName == "Application"
                && string.Equals(Path.GetFileName((string?)e.Attribute("Executable") ?? ""), exe, StringComparison.OrdinalIgnoreCase));
            var name = (string?)app?.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("DisplayName")
                ?? all.FirstOrDefault(e => e.Name.LocalName == "Properties")?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                var identity = (string?)all.FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Name");
                name = identity is null ? null : ResolveResource(packageFullName, identity, name);
            }
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch (Exception)
        {
            return null; // manifiesto ilegible o sin permiso
        }
    }

    /// <summary>Traduce un nombre "ms-resource:" del manifiesto al texto en el idioma del sistema.</summary>
    private static string? ResolveResource(string packageFullName, string packageName, string resource)
    {
        var key = resource["ms-resource:".Length..];
        var uri = key.StartsWith("//") ? $"ms-resource:{key}"
            : key.Contains('/') ? $"ms-resource://{packageName}/{key.TrimStart('/')}"
            : $"ms-resource://{packageName}/Resources/{key}";
        var text = new System.Text.StringBuilder(512);
        return Native.SHLoadIndirectString($"@{{{packageFullName}? {uri}}}", text, text.Capacity, IntPtr.Zero) == 0
            ? text.ToString() : null;
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        _debounceTimer.Dispose();
    }

    private static class Native
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int size, IntPtr reserved);

        public const uint ProcessQueryLimitedInformation = 0x1000, StillActive = 259;
        public const int ErrorAccessDenied = 5;
        public const uint GaRootOwner = 3;
        public const uint MonitorDefaultToNearest = 2;
        public const int GwlStyle = -16;
        public const int WsCaption = 0x00C00000;

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MonitorInfo
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll")]
        public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int maxCount);


        public const uint EventSystemForeground = 0x0003;
        public const uint WinEventOutOfContext = 0x0000;
        public const uint WinEventSkipOwnProcess = 0x0002;

        public delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    }
}
