using System.Collections.Concurrent;
using System.Text.Json;
using EqDual.Core.Util;
using NAudio.CoreAudioApi;

namespace EqDual.Core.ChatMix;

/// <summary>
/// Aplica el ChatMix con el volumen por app de Windows (el del mezclador de volumen): sin dispositivos
/// virtuales ni latencia. Lado chat: los procesos configurados (Discord); lado juego: el resto.
/// <para>
/// Todo el acceso a Core Audio ocurre en un único hilo MTA propio: los objetos COM se crean y usan
/// siempre en el mismo hilo, y las notificaciones de sesiones nuevas (que exigen MTA) funcionan.
/// </para>
/// <para>
/// El nivel "base" de cada app (el que eligió el usuario, sin ChatMix) se guarda por ejecutable y en disco.
/// Windows recuerda el volumen de cada app entre ejecuciones: sin esto, una app que se reabre llegaría
/// ya atenuada y se atenuaría otra vez.
/// </para>
/// </summary>
public sealed class ChatMixService : IDisposable
{
    /// <summary>Nivel del usuario, último volumen que puso EqDual y el factor del ChatMix con que lo puso.</summary>
    public sealed class AppVolume
    {
        public float Base { get; set; } = 1f;
        public float LastSet { get; set; } = -1f;
        public float LastFactor { get; set; } = 1f;
    }

    private readonly HashSet<string> _chatProcesses;
    private readonly string _statePath;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _worker;

    // Solo se tocan en el hilo de trabajo
    private readonly List<(MMDevice Device, AudioSessionManager Manager)> _devices = [];
    private readonly Dictionary<string, AppVolume> _apps;             // por ejecutable, en disco
    private readonly Dictionary<string, AppVolume> _sessions = [];    // por sesión, en memoria
    private Dictionary<string, (float LastSet, float LastFactor)> _appsBeforePass = [];
    private bool _stateDirty;
    private volatile bool _sessionsChanged;

    private int _value;
    private int _applyQueued;
    private volatile bool _disposed;

    public ChatMixService(IEnumerable<string> chatProcesses, int initialValue, string? statePath = null)
    {
        _chatProcesses = new HashSet<string>(chatProcesses, StringComparer.OrdinalIgnoreCase);
        _value = ChatMixCurve.Clamp(initialValue);
        _statePath = statePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EqDual", "chatmix-volumes.json");
        _apps = LoadState(_statePath);
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "EqDual ChatMix" };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    public int Value => Volatile.Read(ref _value);

    /// <summary>Cambia el ChatMix (se aplica en segundo plano). Devuelve el valor final (limitado a ±100).</summary>
    public int Set(int value)
    {
        var clamped = ChatMixCurve.Clamp(value);
        Volatile.Write(ref _value, clamped);
        // Girar la perilla genera muchos pasos: basta una aplicación pendiente, que usa el último valor
        if (Interlocked.Exchange(ref _applyQueued, 1) == 0)
            Post(() =>
            {
                Volatile.Write(ref _applyQueued, 0);
                ApplyAll();
            });
        return clamped;
    }

    /// <summary>
    /// Vuelve a enumerar las salidas activas. Se llama al arrancar y cuando cambian los dispositivos
    /// (al cambiar de audífono, las apps pasan a sonar por otra salida).
    /// </summary>
    public void Refresh() => Post(() =>
    {
        DisposeDevices();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                var manager = device.AudioSessionManager;
                // Llega en un hilo de COM: solo se marca y se encola (no se toca COM dentro de la notificación)
                manager.OnSessionCreated += (_, _) =>
                {
                    _sessionsChanged = true;
                    Set(Value);
                };
                _devices.Add((device, manager));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"ChatMix: no se pudieron leer las salidas de audio: {ex.Message}");
        }
        ApplyAll();
    });

    private void Post(Action action)
    {
        if (_disposed) return;
        try
        {
            _queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // Cerrando: ya no se aceptan tareas
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            Action? action;
            try
            {
                // Sin trabajo durante 2 s y con cambios pendientes: se guardan los niveles base
                if (!_queue.TryTake(out action, _stateDirty ? 2000 : Timeout.Infinite))
                {
                    if (_queue.IsCompleted) return;
                    SaveState();
                    continue;
                }
            }
            catch (InvalidOperationException)
            {
                return; // cola completada y vacía
            }
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // Una excepción sin capturar en este hilo cerraría la app
                Log.Error($"ChatMix: {ex.Message}");
            }
        }
    }

    private void ApplyAll() => ApplyAll(ChatMixCurve.Factors(Value));

    private void ApplyAll((float Game, float Chat) factors)
    {
        var refresh = _sessionsChanged;
        _sessionsChanged = false;
        // Las sesiones nuevas de una app se comparan con lo que EqDual había dejado antes de esta pasada
        // (si no, tras ajustar una, las demás de la misma app parecerían cambiadas por el usuario)
        _appsBeforePass = _apps.ToDictionary(kv => kv.Key, kv => (kv.Value.LastSet, kv.Value.LastFactor),
            StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>();
        foreach (var (_, manager) in _devices)
        {
            try
            {
                // La lista de sesiones es una foto: se rehace solo si Windows avisó de sesiones nuevas
                if (refresh) manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    try
                    {
                        ApplyTo(sessions[i], factors, seen);
                    }
                    catch (Exception ex)
                    {
                        // Una sesión que se cierra justo ahora puede fallar: se sigue con las demás
                        Log.Error($"ChatMix: no se pudo ajustar una sesión: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error($"ChatMix: no se pudieron leer las sesiones: {ex.Message}");
            }
        }
        foreach (var id in _sessions.Keys.Where(k => !seen.Contains(k)).ToList()) _sessions.Remove(id);
    }

    private void ApplyTo(AudioSessionControl session, (float Game, float Chat) factors, HashSet<string> seen)
    {
        if (session.IsSystemSoundsSession || session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired)
            return;
        var exe = ProcessInfo.ExeName(session.GetProcessID);
        if (exe is null || exe.Equals("EqDual.exe", StringComparison.OrdinalIgnoreCase)) return;
        var id = session.GetSessionInstanceIdentifier;
        seen.Add(id);
        var factor = _chatProcesses.Contains(exe) ? factors.Chat : factors.Game;
        var volume = session.SimpleAudioVolume;
        var current = volume.Volume;
        var key = exe.ToLowerInvariant();
        _apps.TryGetValue(key, out var app);

        // Cada sesión lleva su propio seguimiento; una sesión nueva parte de lo último que se sabe de su app
        // (Windows la abre con el volumen que recuerda para esa app)
        if (!_sessions.TryGetValue(id, out var tracked))
        {
            var before = _appsBeforePass.TryGetValue(key, out var b) ? b : (LastSet: -1f, LastFactor: 1f);
            tracked = new AppVolume { Base = app?.Base ?? 1f, LastSet = app is null ? -1f : before.LastSet, LastFactor = before.LastFactor };
            _sessions[id] = tracked;
            var (newBase, _) = ChatMixCurve.Resolve(app?.Base, tracked.LastSet, tracked.LastFactor, current, 1f);
            tracked.Base = newBase;
        }
        else
        {
            (tracked.Base, _) = ChatMixCurve.Resolve(tracked.Base, tracked.LastSet, tracked.LastFactor, current, 1f);
        }

        var target = Math.Clamp(tracked.Base * factor, 0f, 1f);
        if (Math.Abs(current - target) > 0.001f) volume.Volume = target;
        tracked.LastSet = target;
        tracked.LastFactor = factor;

        // Lo último de la app se guarda en disco para sus próximas sesiones (y entre reinicios)
        app ??= _apps[key] = new AppVolume();
        if (Math.Abs(app.Base - tracked.Base) > 0.0001f || Math.Abs(app.LastSet - target) > 0.0001f
            || Math.Abs(app.LastFactor - factor) > 0.0001f)
        {
            app.Base = tracked.Base;
            app.LastSet = target;
            app.LastFactor = factor;
            _stateDirty = true;
        }
    }

    private void Restore()
    {
        _sessionsChanged = true;
        ApplyAll((1f, 1f)); // factor 1 explícito: todas las apps vuelven a su nivel base
        SaveState();
    }

    private static Dictionary<string, AppVolume> LoadState(string path)
    {
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, AppVolume>>(File.ReadAllText(path)) is { } loaded)
                return new Dictionary<string, AppVolume>(
                    loaded.Where(kv => kv.Value is not null), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Error($"ChatMix: no se pudo leer {path}: {ex.Message}");
        }
        return new Dictionary<string, AppVolume>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveState()
    {
        _stateDirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            AtomicFile.WriteIfChanged(_statePath, JsonSerializer.Serialize(_apps));
        }
        catch (Exception ex)
        {
            Log.Error($"ChatMix: no se pudo guardar {_statePath}: {ex.Message}");
        }
    }

    private void DisposeDevices()
    {
        foreach (var (device, manager) in _devices)
        {
            manager.Dispose();
            device.Dispose();
        }
        _devices.Clear();
    }

    /// <summary>Devuelve todas las apps a su nivel base, guarda el estado y libera los objetos de audio.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Post(() =>
        {
            Restore();
            DisposeDevices();
        });
        _disposed = true;
        _queue.CompleteAdding();
        if (!_worker.Join(TimeSpan.FromSeconds(3))) Log.Error("ChatMix: el cierre tardó demasiado");
    }
}
