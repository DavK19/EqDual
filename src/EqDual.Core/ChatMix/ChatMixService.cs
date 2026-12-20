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
    /// <summary>Nivel del usuario y último volumen que puso esta app, por ejecutable (en minúsculas).</summary>
    public sealed class AppVolume
    {
        public float Base { get; set; } = 1f;
        public float LastSet { get; set; } = -1f;
    }

    private readonly HashSet<string> _chatProcesses;
    private readonly string _statePath;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _worker;

    // Solo se tocan en el hilo de trabajo
    private readonly List<(MMDevice Device, AudioSessionManager Manager)> _devices = [];
    private readonly Dictionary<string, AppVolume> _apps;
    private bool _stateDirty;
    private Dictionary<string, float> _passLastSet = [];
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

    private void ApplyAll()
    {
        var (game, chat) = ChatMixCurve.Factors(Value);
        var refresh = _sessionsChanged;
        _sessionsChanged = false;
        // Una app puede tener varias sesiones: todas se comparan con lo que EqDual había puesto antes
        // de esta pasada (si no, tras ajustar la primera, las demás parecerían cambiadas por el usuario)
        _passLastSet = _apps.ToDictionary(kv => kv.Key, kv => kv.Value.LastSet, StringComparer.OrdinalIgnoreCase);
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
                        ApplyTo(sessions[i], game, chat);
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
    }

    private void ApplyTo(AudioSessionControl session, float game, float chat)
    {
        if (session.IsSystemSoundsSession || session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired)
            return;
        var exe = ProcessInfo.ExeName(session.GetProcessID);
        if (exe is null || exe.Equals("EqDual.exe", StringComparison.OrdinalIgnoreCase)) return;
        var factor = _chatProcesses.Contains(exe) ? chat : game;
        var volume = session.SimpleAudioVolume;
        var current = volume.Volume;
        var key = exe.ToLowerInvariant();

        _apps.TryGetValue(key, out var app);
        var (baseVolume, target) = ChatMixCurve.Resolve(app?.Base, _passLastSet.GetValueOrDefault(key, -1f), current, factor);
        if (app is null) _apps[key] = app = new AppVolume();
        if (Math.Abs(app.Base - baseVolume) > 0.0001f) _stateDirty = true;
        app.Base = baseVolume;

        if (Math.Abs(current - target) > 0.001f) volume.Volume = target;
        if (Math.Abs(app.LastSet - target) > 0.0001f)
        {
            app.LastSet = target;
            _stateDirty = true;
        }
    }

    private void Restore()
    {
        Volatile.Write(ref _value, 0);
        _sessionsChanged = true;
        ApplyAll(); // con factor 1 todas las apps vuelven a su nivel base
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
