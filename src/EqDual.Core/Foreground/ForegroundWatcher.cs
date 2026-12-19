using System.Runtime.InteropServices;
using System.Text;
using EqDual.Core.Util;

namespace EqDual.Core.Foreground;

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

    /// <summary>Se lanza (en un hilo del sistema) con el nombre del ejecutable, p. ej. <c>cs2.exe</c>, o <c>null</c> si no se pudo leer.</summary>
    public event Action<string?>? ForegroundChanged;

    public ForegroundWatcher()
    {
        _debounceTimer = new Timer(_ => ForegroundChanged?.Invoke(CurrentExe()));
        _callback = (_, _, _, _, _, _, _) => _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
        _hook = Native.SetWinEventHook(Native.EventSystemForeground, Native.EventSystemForeground, IntPtr.Zero,
            _callback, 0, 0, Native.WinEventOutOfContext | Native.WinEventSkipOwnProcess);
        if (_hook == IntPtr.Zero) Log.Error("No se pudo instalar el hook de primer plano");
    }

    /// <summary>Ejecutable de la ventana en primer plano ahora mismo.</summary>
    public static string? CurrentExe()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == 0 ? null : ExeName(pid);
    }

    private static string? ExeName(uint pid)
    {
        // Acceso mínimo: funciona también con procesos elevados; uno protegido puede negarlo (→ null)
        var handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return Native.QueryFullProcessImageName(handle, 0, buffer, ref size)
                ? Path.GetFileName(buffer.ToString())
                : null;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        _debounceTimer.Dispose();
    }

    private static class Native
    {
        public const uint EventSystemForeground = 0x0003;
        public const uint WinEventOutOfContext = 0x0000;
        public const uint WinEventSkipOwnProcess = 0x0002;
        public const uint ProcessQueryLimitedInformation = 0x1000;

        public delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
