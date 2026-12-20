using EqDual.Core.Util;
using NAudio.CoreAudioApi;

namespace EqDual.Core.ChatMix;

/// <summary>
/// Aplica el ChatMix con el volumen por app de Windows (el del mezclador de volumen): sin dispositivos
/// virtuales ni latencia. Lado chat: los procesos configurados (Discord); lado juego: el resto.
/// Respeta los niveles que el usuario haya puesto a mano en el mezclador: los toma como base y los multiplica.
/// </summary>
public sealed class ChatMixService : IDisposable
{
    /// <summary>Lo que se sabe de cada sesión de audio que se ha tocado.</summary>
    private sealed class Tracked(AudioSessionControl session, bool isChat, float baseVolume)
    {
        // Se actualiza en cada pasada: RefreshSessions de NAudio crea objetos nuevos y libera los anteriores
        public AudioSessionControl Session { get; set; } = session;
        public bool IsChat { get; } = isChat;
        public float BaseVolume { get; set; } = baseVolume; // nivel del usuario, sin ChatMix
        public float LastSet { get; set; } = -1;             // último volumen que puso esta app
    }

    private readonly object _gate = new();
    private readonly HashSet<string> _chatProcesses;
    private readonly List<(MMDevice Device, AudioSessionManager Manager)> _devices = [];
    private readonly Dictionary<string, Tracked> _sessions = [];
    private int _value;

    public ChatMixService(IEnumerable<string> chatProcesses, int initialValue)
    {
        _chatProcesses = new HashSet<string>(chatProcesses, StringComparer.OrdinalIgnoreCase);
        _value = ChatMixCurve.Clamp(initialValue);
    }

    public int Value
    {
        get { lock (_gate) return _value; }
    }

    /// <summary>Cambia el ChatMix y lo aplica a todas las sesiones. Devuelve el valor final (limitado a ±100).</summary>
    public int Set(int value)
    {
        lock (_gate)
        {
            _value = ChatMixCurve.Clamp(value);
            ApplyAll();
            return _value;
        }
    }

    /// <summary>
    /// Vuelve a enumerar las salidas activas y sus sesiones. Se llama al arrancar y cuando cambian
    /// los dispositivos (por ejemplo, al cambiar de audífono, las apps pasan a sonar por otro).
    /// </summary>
    public void Refresh()
    {
        lock (_gate)
        {
            DisposeDevices();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    var manager = device.AudioSessionManager;
                    // Una app que empieza a sonar crea una sesión nueva: se le aplica el ChatMix al momento
                    manager.OnSessionCreated += (_, _) => OnSessionCreated(manager);
                    _devices.Add((device, manager));
                }
            }
            catch (Exception ex)
            {
                Log.Error($"ChatMix: no se pudieron leer las salidas de audio: {ex.Message}");
            }
            ApplyAll();
        }
    }

    private void OnSessionCreated(AudioSessionManager manager)
    {
        try
        {
            lock (_gate)
            {
                manager.RefreshSessions();
                ApplyAll();
            }
        }
        catch (Exception ex)
        {
            // Llega en un hilo de COM: una excepción sin capturar cerraría la app
            Log.Error($"ChatMix: error al aplicar a una sesión nueva: {ex.Message}");
        }
    }

    private void ApplyAll()
    {
        var (game, chat) = ChatMixCurve.Factors(_value);
        var seen = new HashSet<string>();
        foreach (var (_, manager) in _devices)
        {
            var sessions = manager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                try
                {
                    var session = sessions[i];
                    if (session.IsSystemSoundsSession) continue;
                    var id = session.GetSessionInstanceIdentifier;
                    seen.Add(id);
                    if (!_sessions.TryGetValue(id, out var tracked))
                    {
                        var exe = ProcessInfo.ExeName(session.GetProcessID);
                        if (exe is null || exe.Equals("EqDual.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        tracked = new Tracked(session, _chatProcesses.Contains(exe), session.SimpleAudioVolume.Volume);
                        _sessions[id] = tracked;
                    }
                    tracked.Session = session;
                    Apply(tracked, tracked.IsChat ? chat : game);
                }
                catch (Exception ex)
                {
                    // Una sesión que se cierra justo ahora puede fallar: se ignora y se sigue con las demás
                    Log.Error($"ChatMix: no se pudo ajustar una sesión: {ex.Message}");
                }
            }
        }
        // Se olvidan las sesiones que ya no existen
        foreach (var id in _sessions.Keys.Where(k => !seen.Contains(k)).ToList()) _sessions.Remove(id);
    }

    private static void Apply(Tracked t, float factor)
    {
        var volume = t.Session.SimpleAudioVolume;
        // Si el volumen actual no es el que puso esta app, lo cambió el usuario en el mezclador:
        // ese pasa a ser su nivel base (deshaciendo el factor que tenía aplicado)
        if (t.LastSet >= 0 && Math.Abs(volume.Volume - t.LastSet) > 0.01f)
            t.BaseVolume = Math.Clamp(volume.Volume, 0f, 1f);
        var target = Math.Clamp(t.BaseVolume * factor, 0f, 1f);
        if (Math.Abs(volume.Volume - target) > 0.001f) volume.Volume = target;
        t.LastSet = target;
    }

    /// <summary>Devuelve todas las apps a su nivel base (sin ChatMix). Se llama al cerrar.</summary>
    public void Restore()
    {
        lock (_gate)
        {
            foreach (var t in _sessions.Values)
            {
                try
                {
                    t.Session.SimpleAudioVolume.Volume = t.BaseVolume;
                }
                catch (Exception)
                {
                    // La sesión ya no existe
                }
            }
        }
    }

    private void DisposeDevices()
    {
        _sessions.Clear();
        foreach (var (device, manager) in _devices)
        {
            manager.Dispose();
            device.Dispose();
        }
        _devices.Clear();
    }

    public void Dispose()
    {
        lock (_gate) DisposeDevices();
    }
}
