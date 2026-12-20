using System.Collections.Concurrent;
using System.Text.Json;
using EqDual.Core.Util;
using NAudio.CoreAudioApi;

namespace EqDual.Core.ChatMix;

/// <summary>Canal del mezclador. El ChatMix atenúa Juego y Media hacia un lado, y Chat hacia el otro.</summary>
public enum MixerChannel { Game, Chat, Media }

/// <summary>App que está sonando, para el mezclador.</summary>
/// <param name="Volume">Nivel propio de la app (0–1), sin ChatMix ni volumen del canal.</param>
public sealed record MixerApp(string Exe, int ProcessId, float Volume, MixerChannel Channel);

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
        public float LastFactor { get; set; } = -1f; // desconocido (archivos sin el campo)
        /// <summary>EqDual la dejó en su nivel base al cerrar (lo que tenga después lo eligió el usuario).</summary>
        public bool Restored { get; set; }
    }

    private HashSet<string> _chatProcesses; // se reemplaza solo en el hilo de trabajo
    private HashSet<string> _mediaProcesses;
    private readonly float[] _channelVolumes = [1f, 1f, 1f]; // por MixerChannel; se escribe solo en el hilo de trabajo
    private Dictionary<string, (string Exe, int Pid)> _liveApps = new(StringComparer.OrdinalIgnoreCase); // última pasada
    private readonly string _statePath;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _worker;

    // Solo se tocan en el hilo de trabajo
    private readonly List<(MMDevice Device, AudioSessionManager Manager)> _devices = [];
    private readonly Dictionary<string, AppVolume> _apps;             // por ejecutable, en disco
    private readonly Dictionary<string, AppVolume> _sessions = [];    // por sesión, en memoria
    private readonly Dictionary<string, string> _sessionApp = [];     // sesión → ejecutable
    private Dictionary<string, (float LastSet, bool Restored)> _appsBeforePass = [];
    private bool _restoring;
    private bool _stateDirty;
    private bool _restored; // tras restaurar al cerrar, nada vuelve a atenuar
    private volatile bool _sessionsChanged;

    private int _value;
    private int _applyQueued;
    private volatile bool _disposed;

    /// <summary>Apareció una app nueva sonando (para refrescar el mezclador).</summary>
    public event Action? SessionsChanged;

    public ChatMixService(IEnumerable<string> chatProcesses, int initialValue, string? statePath = null,
        IEnumerable<string>? mediaProcesses = null, IReadOnlyDictionary<MixerChannel, int>? channelVolumes = null)
    {
        _chatProcesses = new HashSet<string>(chatProcesses, StringComparer.OrdinalIgnoreCase);
        _mediaProcesses = new HashSet<string>(mediaProcesses ?? [], StringComparer.OrdinalIgnoreCase);
        if (channelVolumes is not null)
            foreach (var (channel, volume) in channelVolumes) _channelVolumes[(int)channel] = Math.Clamp(volume, 0, 100) / 100f;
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

    /// <summary>Cambia qué procesos son el lado "chat" y vuelve a aplicar.</summary>
    public void SetChatProcesses(IEnumerable<string> chatProcesses)
    {
        var set = new HashSet<string>(chatProcesses, StringComparer.OrdinalIgnoreCase);
        Post(() =>
        {
            _chatProcesses = set;
            ApplyAll();
        });
    }

    /// <summary>Cambia qué procesos son el canal Media y vuelve a aplicar.</summary>
    public void SetMediaProcesses(IEnumerable<string> mediaProcesses)
    {
        var set = new HashSet<string>(mediaProcesses, StringComparer.OrdinalIgnoreCase);
        Post(() =>
        {
            _mediaProcesses = set;
            ApplyAll();
        });
    }

    /// <summary>Volumen de un canal (0–100): multiplica el de todas sus apps.</summary>
    public void SetChannelVolume(MixerChannel channel, int volume)
    {
        var v = Math.Clamp(volume, 0, 100) / 100f;
        Post(() =>
        {
            _channelVolumes[(int)channel] = v;
            ApplyAll();
        });
    }

    /// <summary>Nivel propio de una app (0–1), el que antes se elegía en el mezclador de Windows.</summary>
    public void SetAppVolume(string exe, float volume)
    {
        var v = Math.Clamp(volume, 0f, 1f);
        var key = exe.ToLowerInvariant();
        Post(() =>
        {
            if (_apps.TryGetValue(key, out var app)) app.Base = v;
            else _apps[key] = new AppVolume { Base = v };
            foreach (var (id, appKey) in _sessionApp)
                if (appKey == key && _sessions.TryGetValue(id, out var tracked)) tracked.Base = v;
            _stateDirty = true;
            ApplyAll();
        });
    }

    /// <summary>Apps que están sonando ahora, con su nivel propio y su canal.</summary>
    public Task<IReadOnlyList<MixerApp>> GetAppsAsync()
    {
        var result = new TaskCompletionSource<IReadOnlyList<MixerApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_disposed)
        {
            result.SetResult([]);
            return result.Task;
        }
        Post(() =>
        {
            try
            {
                _sessionsChanged = true; // se rehace la foto de sesiones para no mostrar apps ya cerradas
                ApplyAll();
                result.SetResult(_liveApps.Select(kv => new MixerApp(kv.Value.Exe, kv.Value.Pid,
                        _apps.TryGetValue(kv.Key, out var a) ? a.Base : 1f, ChannelOf(kv.Value.Exe)))
                    .OrderBy(a => a.Exe, StringComparer.OrdinalIgnoreCase).ToList());
            }
            catch (Exception ex)
            {
                result.SetException(ex);
            }
        });
        return result.Task;
    }

    private MixerChannel ChannelOf(string exe) =>
        _chatProcesses.Contains(exe) ? MixerChannel.Chat : _mediaProcesses.Contains(exe) ? MixerChannel.Media : MixerChannel.Game;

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
                    SessionsChanged?.Invoke();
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
        if (_restored) return;
        var refresh = _sessionsChanged;
        _sessionsChanged = false;
        // Las sesiones nuevas de una app se comparan con lo que EqDual había dejado antes de esta pasada
        // (si no, tras ajustar una, las demás de la misma app parecerían cambiadas por el usuario)
        _appsBeforePass = _apps.ToDictionary(kv => kv.Key, kv => (kv.Value.LastSet, kv.Value.Restored),
            StringComparer.OrdinalIgnoreCase);
        // Primero, en todas las salidas, se recogen los cambios del usuario en las sesiones conocidas (también
        // las que ya se cerraron): una app que se reinicia debe partir del nivel que eligió en el mezclador
        foreach (var (_, manager) in _devices)
        {
            try
            {
                CollectUserChanges(manager.Sessions);
            }
            catch (Exception ex)
            {
                Log.Error($"ChatMix: no se pudieron revisar las sesiones: {ex.Message}");
            }
        }

        var seen = new HashSet<string>();
        var live = new Dictionary<string, (string Exe, int Pid)>(StringComparer.OrdinalIgnoreCase);
        var allRead = true;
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
                        ApplyTo(sessions[i], factors, seen, live);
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
                allRead = false;
                Log.Error($"ChatMix: no se pudieron leer las sesiones: {ex.Message}");
            }
        }
        _liveApps = live;
        // Se olvidan las sesiones que ya no existen (solo si se pudo leer todo: si no, se perdería su seguimiento)
        if (allRead)
            foreach (var id in _sessions.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _sessions.Remove(id);
            _sessionApp.Remove(id);
        }
    }

    private void ApplyTo(AudioSessionControl session, (float Game, float Chat) factors, HashSet<string> seen,
        Dictionary<string, (string Exe, int Pid)> live)
    {
        if (session.IsSystemSoundsSession || session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired)
            return;
        var exe = ProcessInfo.ExeName(session.GetProcessID);
        if (exe is null || exe.Equals("EqDual.exe", StringComparison.OrdinalIgnoreCase)) return;
        var id = session.GetSessionInstanceIdentifier;
        seen.Add(id);
        // Solo las sesiones activas o pausadas (no las que quedaron de apps cerradas) aparecen en el mezclador
        if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive || !live.ContainsKey(exe))
            live[exe] = (exe, (int)session.GetProcessID);
        var channel = ChannelOf(exe);
        // Al restaurar (cierre), cada app vuelve a su nivel propio: sin ChatMix ni volumen de canal
        var factor = (channel == MixerChannel.Chat ? factors.Chat : factors.Game) * (_restoring ? 1f : _channelVolumes[(int)channel]);
        var volume = session.SimpleAudioVolume;
        var current = volume.Volume;
        var key = exe.ToLowerInvariant();
        _apps.TryGetValue(key, out var app);

        // Cada sesión lleva su propio seguimiento. Una sesión nueva parte de lo último que se sabe de su app:
        // Windows la abre con el volumen que recuerda para esa app
        var userChanged = false;
        if (!_sessions.TryGetValue(id, out var tracked))
        {
            var (lastSet, restored) = _appsBeforePass.TryGetValue(key, out var b) ? b : (-1f, false);
            // Si no coincide con lo último que puso EqDual, solo es fiable si EqDual la había restaurado al
            // cerrar (el usuario la cambió después, sin ChatMix de por medio); si no, podría venir de otra
            // sesión de la misma app con otro nivel, y se mantiene la base conocida
            var (newBase, _) = ChatMixCurve.Resolve(app?.Base, lastSet, restored ? 1f : -1f, current, 1f);
            tracked = new AppVolume { Base = newBase };
            _sessions[id] = tracked;
            _sessionApp[id] = key;
            userChanged = app is null || Math.Abs(newBase - app.Base) > 0.0001f;
        }
        else
        {
            var (newBase, _) = ChatMixCurve.Resolve(tracked.Base, tracked.LastSet, tracked.LastFactor, current, 1f);
            userChanged = Math.Abs(newBase - tracked.Base) > 0.0001f;
            tracked.Base = newBase;
        }

        var target = Math.Clamp(tracked.Base * factor, 0f, 1f);
        if (Math.Abs(current - target) > 0.001f) volume.Volume = target;
        tracked.LastSet = target;
        tracked.LastFactor = factor;

        // En disco, para las próximas sesiones de la app y entre reinicios. El nivel base solo se reemplaza
        // cuando el usuario lo cambió (con varias sesiones, la última enumerada no debe pisar a la que cambió)
        app ??= _apps[key] = new AppVolume { Base = tracked.Base };
        if (userChanged) app.Base = tracked.Base;
        if (userChanged || Math.Abs(app.LastSet - target) > 0.0001f || Math.Abs(app.LastFactor - factor) > 0.0001f
            || app.Restored != _restoring)
        {
            app.LastSet = target;
            app.LastFactor = factor;
            app.Restored = _restoring;
            _stateDirty = true;
        }
    }

    /// <summary>Actualiza el nivel base de las sesiones conocidas si el usuario las cambió en el mezclador.</summary>
    private void CollectUserChanges(SessionCollection sessions)
    {
        for (var i = 0; i < sessions.Count; i++)
        {
            try
            {
                var session = sessions[i];
                var id = session.GetSessionInstanceIdentifier;
                if (!_sessions.TryGetValue(id, out var tracked) || !_sessionApp.TryGetValue(id, out var key)) continue;
                var (newBase, _) = ChatMixCurve.Resolve(tracked.Base, tracked.LastSet, tracked.LastFactor,
                    session.SimpleAudioVolume.Volume, 1f);
                if (Math.Abs(newBase - tracked.Base) <= 0.0001f) continue;
                tracked.Base = newBase;
                if (_apps.TryGetValue(key, out var app))
                {
                    app.Base = newBase;
                    _stateDirty = true;
                }
            }
            catch (Exception)
            {
                // Sesión ya cerrada del todo: no se puede leer, se sigue con las demás
            }
        }
    }

    private void Restore()
    {
        _sessionsChanged = true;
        _restoring = true;
        ApplyAll((1f, 1f)); // factor 1 explícito: todas las apps vuelven a su nivel base
        _restored = true;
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
