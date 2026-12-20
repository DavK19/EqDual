using EqDual.Core.Apo;
using EqDual.Core.Audio;
using EqDual.Core.ChatMix;
using EqDual.Core.Foreground;
using EqDual.Core.Notices;
using EqDual.Core.Presets;
using EqDual.Core.Settings;
using EqDual.Core.Util;

namespace EqDual.Core;

/// <summary>Foto del estado de la app, para mostrarlo en la interfaz.</summary>
/// <param name="Headphone">Audífono conectado, o <c>null</c>.</param>
/// <param name="UsePreset">Preset de uso aplicado.</param>
/// <param name="App">App que decidió el preset (<c>null</c> si no se sabe).</param>
/// <param name="IsManual">Si el preset está fijado a mano.</param>
/// <param name="LastApp">Última app relevante en primer plano (no ignorada), para asignarle una regla.</param>
/// <param name="ChatMix">Valor del ChatMix (-100 todo chat … +100 todo juego).</param>
/// <summary>Regla de preset por app, para mostrarla.</summary>
public sealed record AppRule(string Exe, string DisplayName, string Preset);

/// <summary>Opciones editables desde la ventana principal.</summary>
public sealed record AppOptions(
    string DefaultUsePreset,
    bool KeepLastWhenNoRule,
    bool SwitchDefaultDevices,
    IReadOnlyList<string> ChatProcesses,
    int ChatMixStep,
    bool ShowChatMixOsd,
    bool PresetNotices,
    string NoticeCorner,
    bool HeadphoneNotices);

public sealed record AppState(HeadphoneMatch? Headphone, string UsePreset, ForegroundApp? App, bool IsManual, ForegroundApp? LastApp, int ChatMix)
{
    /// <summary>Todos los audífonos configurados conectados (para elegir el activo si hay más de uno).</summary>
    public IReadOnlyList<HeadphoneMatch> Connected { get; init; } = [];
}

/// <summary>
/// Orquesta los servicios: audífono conectado → salida/micrófono predeterminados y corrección;
/// app en primer plano → preset de uso; todo se traduce en <c>eqdual\active.txt</c> para Equalizer APO.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly object _gate = new();
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private PresetLibrary _presets; // se reemplaza si Equalizer APO queda preparado en otra carpeta
    private readonly DeviceService _devices = new();
    private readonly ForegroundWatcher _foreground;
    private readonly ChatMixService _chatMix;
    private readonly Timer _chatMixSave;
    private readonly PresetNoticeTracker _noticed = new(ForegroundWatcher.IsAlive);
    private readonly DateTime _startedUtc = DateTime.UtcNow; // los procesos ya abiertos al iniciar EqDual no avisan
    private readonly Timer _noticeCheck;
    private ForegroundApp? _noticeCandidate; // app sin regla que puede pasar a pantalla completa (juego cargando)
    private int _noticeChecks;
    private (string Exe, uint Pid, string Preset)? _tempPreset; // «Solo esta vez» del aviso: vale para ese proceso

    private string? _lastHeadphone;
    private string? _appliedOutputId;
    private string? _appliedMicId;
    private HeadphoneMatch? _headphone;
    private IReadOnlyList<HeadphoneMatch> _connected = [];
    private readonly HashSet<string> _notifiedOutputs = new(StringComparer.OrdinalIgnoreCase); // avisadas en esta sesión
    private readonly HashSet<string> _sessionDismissed = new(StringComparer.OrdinalIgnoreCase); // aparatos configurados en esta sesión
    private HashSet<string>? _activeOutputs; // salidas activas en la última lectura (null hasta la primera: al iniciar no se avisa)
    private string _usePreset;
    private ForegroundApp? _presetApp;
    private string? _manualPreset;
    private ForegroundApp? _lastApp;
    private readonly List<ForegroundApp> _recentApps = []; // más reciente primero
    private FileSystemWatcher? _presetWatcher;
    private Timer? _presetDebounce;

    /// <summary>Se lanza (en un hilo del sistema) cuando cambia algo visible del estado.</summary>
    public event Action<AppState>? StateChanged;

    /// <summary>Apareció una app sonando: el mezclador puede refrescarse.</summary>
    public event Action? MixerChanged;

    /// <summary>Cambió la apariencia (color de resalte, tema o animaciones).</summary>
    public event Action<Appearance>? AppearanceChanged;

    /// <summary>Al conectar unos audífonos que EqDual no conoce (USB o Bluetooth estéreo).</summary>
    public event Action<HeadphoneNotice>? HeadphoneNoticeRaised;

    /// <summary>Al abrir una app con regla o un juego nuevo: aviso de preset (una vez por inicio del proceso).</summary>
    public event Action<PresetNotice>? PresetNoticeRaised;

    /// <summary>Debe crearse en el hilo de la interfaz: el detector de primer plano necesita su bucle de mensajes.</summary>
    public AppHost(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;
        _presets = new PresetLibrary(Path.Combine(settings.ApoEqDualDirectory, "use"));
        _usePreset = settings.DefaultUsePreset;
        _devices.DevicesChanged += OnDevicesChanged;
        _foreground = new ForegroundWatcher();
        _foreground.ForegroundChanged += OnForegroundChanged;
        _chatMix = new ChatMixService(settings.ChatProcesses, settings.ChatMixValue,
            mediaProcesses: settings.MediaProcesses, channelVolumes: ChannelVolumesOf(settings));
        _chatMix.SessionsChanged += () => MixerChanged?.Invoke();
        // El valor se guarda un rato después del último cambio (girar la perilla genera muchos pasos seguidos)
        _chatMixSave = new Timer(_ => SaveChatMix());
        _noticeCheck = new Timer(_ => RecheckNotice());
    }

    public AppState State
    {
        get { lock (_gate) return Snapshot(); }
    }

    /// <summary>Presets de uso disponibles.</summary>
    public IReadOnlyList<string> UsePresets => _presets.Names();

    /// <summary>Carpeta de los presets de uso.</summary>
    public string UsePresetsDirectory => _presets.Directory;

    /// <summary>Reglas guardadas, ordenadas por nombre visible.</summary>
    public IReadOnlyList<AppRule> Rules
    {
        get
        {
            List<(string Exe, string? Name, string Preset)> rules;
            lock (_gate)
                rules = _settings.AppRules
                    .Select(r => (r.Key, _settings.AppNames.GetValueOrDefault(r.Key)
                        ?? _recentApps.FirstOrDefault(a => a.Exe.Equals(r.Key, StringComparison.OrdinalIgnoreCase))?.DisplayName, r.Value))
                    .ToList();
            // Reglas sin nombre guardado (creadas con versiones anteriores): se busca en el proceso si está abierto
            return rules
                .Select(r => new AppRule(r.Exe, r.Name ?? RunningDisplayName(r.Exe) ?? r.Exe, r.Preset))
                .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    private static string? RunningDisplayName(string exe)
    {
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
                if (ProcessInfo.ExePath((uint)process.Id) is { } path) return ForegroundWatcher.DisplayNameFor(path, (uint)process.Id);
        }
        return null;
    }

    /// <summary>Últimas apps usadas en primer plano (sin las ignoradas), la más reciente primero.</summary>
    public IReadOnlyList<ForegroundApp> RecentApps
    {
        get { lock (_gate) return _recentApps.ToList(); }
    }

    /// <summary>Atajos configurados (solo lectura: se editan en settings.json).</summary>
    public IReadOnlyDictionary<string, List<string>> Hotkeys => _settings.Hotkeys;

    public AppOptions Options
    {
        get
        {
            lock (_gate)
                return new AppOptions(_settings.DefaultUsePreset, _settings.KeepLastWhenNoRule, _settings.SwitchDefaultDevices,
                    _settings.ChatProcesses.ToList(), _settings.ChatMixStep, _settings.ShowChatMixOsd,
                    _settings.PresetNotices, _settings.NoticeCorner, _settings.HeadphoneNotices);
        }
    }

    /// <summary>Guarda las opciones y las aplica al momento.</summary>
    /// <returns>Si quedaron guardadas en settings.json (si tiene errores, valen solo hasta cerrar EqDual).</returns>
    public bool SaveOptions(AppOptions o)
    {
        bool saved, switchTurnedOn;
        var chat = o.ChatProcesses.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var step = Math.Clamp(o.ChatMixStep, 1, 50);
        var defaultPreset = _presets.Exists(o.DefaultUsePreset) ? o.DefaultUsePreset : PresetLibrary.Flat;
        var corner = o.NoticeCorner == "BottomLeft" ? "BottomLeft" : "BottomRight";
        lock (_gate)
        {
            _store.TryUpdate(s =>
            {
                s.DefaultUsePreset = defaultPreset;
                s.KeepLastWhenNoRule = o.KeepLastWhenNoRule;
                s.SwitchDefaultDevices = o.SwitchDefaultDevices;
                s.ChatProcesses = chat;
                s.ChatMixStep = step;
                s.ShowChatMixOsd = o.ShowChatMixOsd;
                s.PresetNotices = o.PresetNotices;
                s.NoticeCorner = corner;
                s.HeadphoneNotices = o.HeadphoneNotices;
            }, out saved);
            switchTurnedOn = o.SwitchDefaultDevices && !_settings.SwitchDefaultDevices;
            if (switchTurnedOn)
            {
                // Se olvida lo aplicado antes: mientras estuvo apagado, el usuario pudo elegir otra salida
                _appliedOutputId = null;
                _appliedMicId = null;
            }
            // Aunque no se pudiera escribir el archivo, valen durante esta sesión
            var chatChanged = !chat.SequenceEqual(_settings.ChatProcesses, StringComparer.OrdinalIgnoreCase);
            _settings.DefaultUsePreset = defaultPreset;
            _settings.KeepLastWhenNoRule = o.KeepLastWhenNoRule;
            _settings.SwitchDefaultDevices = o.SwitchDefaultDevices;
            _settings.ChatProcesses = chat;
            _settings.ChatMixStep = step;
            _settings.ShowChatMixOsd = o.ShowChatMixOsd;
            _settings.PresetNotices = o.PresetNotices;
            _settings.NoticeCorner = corner;
            _settings.HeadphoneNotices = o.HeadphoneNotices;
            if (chatChanged) _chatMix.SetChatProcesses(chat);
            if (_manualPreset is null) ApplyPreset(ResolveFor(_lastApp?.Exe), _lastApp);
            Log.Info(saved ? "Opciones guardadas" : "Opciones aplicadas sin guardar en settings.json");
        }
        // Recién activado: los audífonos ya conectados pasan a ser los predeterminados sin esperar a reconectarlos
        if (switchTurnedOn) RefreshDevices();
        RaiseStateChanged();
        return saved;
    }

    public Appearance Appearance
    {
        get { lock (_gate) return new Appearance(_settings.AccentColor, _settings.Theme, _settings.Animations); }
    }

    /// <summary>Guarda la apariencia y avisa para aplicarla al momento.</summary>
    /// <returns>Si quedó guardada en settings.json (si no, vale hasta cerrar EqDual).</returns>
    public bool SaveAppearance(Appearance appearance)
    {
        var a = appearance.Normalized();
        bool saved;
        lock (_gate)
        {
            _store.TryUpdate(s => (s.AccentColor, s.Theme, s.Animations) = (a.AccentColor, a.Theme, a.Animations), out saved);
            (_settings.AccentColor, _settings.Theme, _settings.Animations) = (a.AccentColor, a.Theme, a.Animations);
        }
        AppearanceChanged?.Invoke(a);
        return saved;
    }

    /// <summary>Preset asignado a un ejecutable, o <c>null</c> si no tiene regla.</summary>
    public string? RuleFor(string exe)
    {
        lock (_gate) return _settings.AppRules.GetValueOrDefault(exe);
    }

    public void Start()
    {
        try
        {
            _presets.EnsureDefaults();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudieron crear los presets de uso: {ex.Message}");
        }
        // Se escribe la config ya con el preset por defecto: si la ventana activa es una app ignorada
        // (el escritorio, típico tras reiniciar), OnForegroundChanged no escribiría nada
        lock (_gate)
        {
            if (!_presets.Exists(_usePreset)) _usePreset = PresetLibrary.Flat; // por si el de defecto está mal escrito
            WriteApoConfig();
        }
        WatchPresetFiles();
        RefreshDevices();
        _chatMix.Refresh();
        OnForegroundChanged(ForegroundWatcher.CurrentApp());
    }

    /// <summary>Fija el ChatMix (-100 … +100).</summary>
    public void SetChatMix(int value)
    {
        _chatMix.Set(value);
        _chatMixSave.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        RaiseStateChanged();
    }

    /// <summary>Apps que están sonando, con su nivel propio y su canal.</summary>
    public Task<IReadOnlyList<MixerApp>> GetMixerAppsAsync() => _chatMix.GetAppsAsync();

    /// <summary>Nivel propio de una app (0–100).</summary>
    public void SetAppVolume(string exe, int volume) => _chatMix.SetAppVolume(exe, Math.Clamp(volume, 0, 100) / 100f);

    /// <summary>Volumen de cada canal (0–100).</summary>
    public IReadOnlyDictionary<MixerChannel, int> ChannelVolumes
    {
        get { lock (_gate) return ChannelVolumesOf(_settings); }
    }

    /// <summary>Fija el volumen de un canal (0–100); se guarda poco después, como el ChatMix.</summary>
    public void SetChannelVolume(MixerChannel channel, int volume)
    {
        volume = Math.Clamp(volume, 0, 100);
        lock (_gate) _settings.ChannelVolumes[channel.ToString()] = volume;
        _chatMix.SetChannelVolume(channel, volume);
        _chatMixSave.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Mueve una app a otro canal (cambia las listas de chat y media) y vuelve a aplicar.</summary>
    public void MoveAppToChannel(string exe, MixerChannel channel)
    {
        List<string> chat, media;
        lock (_gate)
        {
            chat = _settings.ChatProcesses.Where(p => !p.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
            media = _settings.MediaProcesses.Where(p => !p.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (channel == MixerChannel.Chat) chat.Add(exe);
            if (channel == MixerChannel.Media) media.Add(exe);
            _store.TryUpdate(s => (s.ChatProcesses, s.MediaProcesses) = (chat, media));
            (_settings.ChatProcesses, _settings.MediaProcesses) = (chat, media);
        }
        _chatMix.SetChatProcesses(chat);
        _chatMix.SetMediaProcesses(media);
        Log.Info($"{exe} pasa al canal {channel}");
    }

    private static Dictionary<MixerChannel, int> ChannelVolumesOf(AppSettings s) =>
        Enum.GetValues<MixerChannel>().ToDictionary(c => c, c => s.ChannelVolumes.TryGetValue(c.ToString(), out var v) ? v : 100);

    /// <summary>Mueve el ChatMix un paso: positivo hacia el juego, negativo hacia el chat.</summary>
    public void NudgeChatMix(int steps) => SetChatMix(_chatMix.Value + steps * _settings.ChatMixStep);

    private void SaveChatMix()
    {
        try
        {
            var value = _chatMix.Value;
            Dictionary<string, int> channels;
            lock (_gate) channels = new(_settings.ChannelVolumes, StringComparer.OrdinalIgnoreCase);
            if (_store.TryUpdate(s => (s.ChatMixValue, s.ChannelVolumes) = (value, channels)) is not null) _settings.ChatMixValue = value;
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo guardar el ChatMix: {ex.Message}");
        }
    }

    /// <summary>Fija un preset a mano (<c>null</c> vuelve al modo automático por app).</summary>
    public void SetManualPreset(string? preset)
    {
        lock (_gate)
        {
            if (preset is not null && !_presets.Exists(preset))
            {
                Log.Error($"El preset '{preset}' no existe; se ignora");
                return;
            }
            _manualPreset = preset;
            Log.Info(preset is null ? "Preset automático por app" : $"Preset fijado a mano: {preset}");
            ApplyPreset(preset ?? ResolveFor(_lastApp?.Exe));
        }
        RaiseStateChanged();
    }

    /// <summary>Asigna (o quita, con <c>null</c>) una regla de preset para una app y la guarda.</summary>
    public void AssignRule(ForegroundApp app, string? preset)
    {
        lock (_gate)
        {
            var exe = app.Exe;
            var saved = _store.TryUpdate(onDisk =>
            {
                if (preset is null)
                {
                    onDisk.AppRules.Remove(exe);
                    onDisk.AppNames.Remove(exe);
                }
                else
                {
                    onDisk.AppRules[exe] = preset;
                    onDisk.AppNames[exe] = app.DisplayName; // para mostrar la regla aunque la app no esté abierta
                }
            });
            if (saved is null) return;
            Log.Info(preset is null ? $"Regla eliminada: {exe}" : $"Regla: {exe} → {preset}");
            if (_tempPreset is { } t && t.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) _tempPreset = null;
            _settings.AppRules = saved.AppRules;
            _settings.AppNames = saved.AppNames;
            if (_manualPreset is null) ApplyPreset(ResolveFor(_lastApp?.Exe), _lastApp);
        }
        RaiseStateChanged();
    }

    private void OnForegroundChanged(ForegroundApp? app)
    {
        var exe = app?.Exe;
        bool changed;
        PresetNotice? notice;
        lock (_gate)
        {
            // Escritorio, barra de tareas, la propia app...: no cambian nada
            if (exe is not null && _settings.IgnoredProcesses.Contains(exe, StringComparer.OrdinalIgnoreCase)) return;
            if (app is not null)
            {
                _lastApp = app;
                _recentApps.RemoveAll(a => a.Exe.Equals(app.Exe, StringComparison.OrdinalIgnoreCase));
                _recentApps.Insert(0, app);
                if (_recentApps.Count > 15) _recentApps.RemoveAt(_recentApps.Count - 1);

                // Regla sin nombre guardado (versiones anteriores) o con otro: se guarda el actual
                if (_settings.AppRules.ContainsKey(app.Exe) && _settings.AppNames.GetValueOrDefault(app.Exe) != app.DisplayName)
                {
                    _settings.AppNames[app.Exe] = app.DisplayName;
                    var (exeName, displayName) = (app.Exe, app.DisplayName);
                    // Fuera del hilo de la interfaz y solo si la regla sigue existiendo en el archivo
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            _store.TryUpdate(s =>
                            {
                                if (s.AppRules.ContainsKey(exeName)) s.AppNames[exeName] = displayName;
                            });
                        }
                        catch (Exception ex)
                        {
                            // En un hilo del pool, una excepción sin capturar cerraría la app
                            Log.Error($"No se pudo guardar el nombre de {exeName}: {ex.Message}");
                        }
                    });
                }
            }
            if (_manualPreset is not null) return;
            changed = ApplyPreset(ResolveFor(exe), app);
            notice = NoticeFor(app);
        }
        if (changed) RaiseStateChanged();
        if (notice is not null) PresetNoticeRaised?.Invoke(notice);
    }

    /// <summary>
    /// Aviso que corresponde a la app recién llegada a primer plano, o <c>null</c>. Una app sin regla que todavía
    /// no ocupa toda la pantalla (un juego cargando) se vuelve a mirar unos segundos. Se llama con el candado tomado.
    /// </summary>
    private PresetNotice? NoticeFor(ForegroundApp? app)
    {
        _noticeCandidate = null;
        if (app is null || app.ProcessId == 0 || _noticed.WasNotified(app.Exe, app.ProcessId)) return null;
        // El aviso es «al abrir»: una app que ya estaba abierta cuando arrancó EqDual (reinicio, actualización) no
        // avisa. Si no se puede leer su inicio (sin acceso), se avisa
        if (ForegroundWatcher.StartTime(app.ProcessId) is { } started && started < _startedUtc)
        {
            _noticed.MarkNotified(app.Exe, app.ProcessId);
            return null;
        }
        var hasRule = _settings.AppRules.ContainsKey(app.Exe);
        var notGames = _settings.ChatProcesses.Concat(_settings.MediaProcesses).Concat(_settings.IgnoredProcesses).ToList();
        var kind = PresetNoticePolicy.Decide(app.Exe, hasRule, ForegroundWatcher.IsForegroundFullscreen(app.ProcessId),
            _settings.PresetNotices, _settings.MutedNotices, notGames);
        if (kind != PresetNoticeKind.None)
        {
            _noticed.MarkNotified(app.Exe, app.ProcessId);
            return new PresetNotice(app, _usePreset, kind);
        }
        // ¿Podría serlo al pasar a pantalla completa? (habilitado, sin regla, no silenciada ni de chat/media)
        if (PresetNoticePolicy.Decide(app.Exe, hasRule, true, _settings.PresetNotices, _settings.MutedNotices, notGames)
            == PresetNoticeKind.NewGame)
        {
            _noticeCandidate = app;
            _noticeChecks = 0;
            _noticeCheck.Change(NoticeRecheck, NoticeRecheck);
        }
        return null;
    }

    private static readonly TimeSpan NoticeRecheck = TimeSpan.FromSeconds(3);
    // Hasta ~90 s: los juegos que se abren desde un launcher (p. ej. Zenless Zone Zero desde HoYoPlay) pasan bastante
    // tiempo en una ventana de carga antes de ocupar la pantalla; 15 s no alcanzaba
    private const int NoticeMaxChecks = 30;

    private void RecheckNotice()
    {
        PresetNotice? notice = null;
        try
        {
            lock (_gate)
            {
                if (_noticeCandidate is not { } app || _manualPreset is not null || _lastApp != app || ++_noticeChecks > NoticeMaxChecks)
                {
                    _noticeCandidate = null;
                    _noticeCheck.Change(Timeout.Infinite, Timeout.Infinite);
                    return;
                }
                var checks = _noticeChecks;
                notice = NoticeFor(app);
                if (_noticeCandidate is null) _noticeCheck.Change(Timeout.Infinite, Timeout.Infinite);
                else _noticeChecks = checks; // NoticeFor reinicia la cuenta: se conserva
            }
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo revisar el aviso de preset: {ex.Message}");
        }
        if (notice is not null) PresetNoticeRaised?.Invoke(notice);
    }

    /// <summary>«Solo esta vez»: usa ese preset para este proceso de la app (no guarda regla).</summary>
    public void ApplyPresetOnce(ForegroundApp app, string preset)
    {
        lock (_gate)
        {
            if (!_presets.Exists(preset)) return;
            _tempPreset = (app.Exe, app.ProcessId, preset);
            Log.Info($"Preset solo esta vez: {app.Exe} → {preset}");
            if (_manualPreset is null) ApplyPreset(ResolveFor(_lastApp?.Exe), _lastApp);
        }
        RaiseStateChanged();
    }

    /// <summary>Apps silenciadas con «No avisar para este juego».</summary>
    public int MutedNoticeCount
    {
        get { lock (_gate) return _settings.MutedNotices.Count; }
    }

    /// <summary>«No avisar para este juego», o con <paramref name="exe"/> nulo, volver a avisar en todas.</summary>
    public void MuteNotices(string? exe)
    {
        lock (_gate)
        {
            var list = exe is null ? [] : _settings.MutedNotices.Append(exe).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _settings.MutedNotices = list;
            _store.TryUpdate(s => s.MutedNotices = list);
            Log.Info(exe is null ? "Avisos de preset: se vuelve a avisar en todas las apps" : $"Sin avisos de preset para {exe}");
        }
    }

    private string ResolveFor(string? exe)
    {
        if (_tempPreset is { } t && exe is not null && t.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)
            && _lastApp?.ProcessId == t.Pid && _presets.Exists(t.Preset))
            return t.Preset;
        var preset = ProfileResolver.Resolve(exe, _settings.AppRules, _settings.DefaultUsePreset, _usePreset, _settings.KeepLastWhenNoRule);
        if (_presets.Exists(preset)) return preset;
        Log.Error($"El preset '{preset}' no existe en {_presets.Directory}; se usa '{PresetLibrary.Flat}'");
        return PresetLibrary.Flat;
    }

    /// <summary>Aplica el preset si cambió (o si cambió la app que lo decidió). Devuelve si hubo cambios visibles.</summary>
    private bool ApplyPreset(string preset, ForegroundApp? app = null)
    {
        var changed = preset != _usePreset || app != _presetApp;
        if (preset != _usePreset) Log.Info($"Preset de uso: {preset}{(app is null ? "" : $" ({app.DisplayName}, {app.Exe})")}");
        _usePreset = preset;
        _presetApp = app;
        WriteApoConfig();
        return changed;
    }

    private void WriteApoConfig()
    {
        var path = Path.Combine(_settings.ApoEqDualDirectory, "active.txt");
        try
        {
            var outputIds = new Dictionary<string, string>();
            foreach (var m in _connected) outputIds.TryAdd(m.Profile.Name, m.Output.Id);
            // Vista previa del editor: un archivo aparte en lugar del preset o la corrección real (se oye al momento
            // sin tocar el archivo guardado; al guardar o descartar se vuelve al real)
            var use = _presets.Load(_usePreset);
            if (_previewUse is { } preview)
            {
                AtomicFile.WriteIfChanged(Path.Combine(_settings.ApoEqDualDirectory, PreviewUseFile), preview.Format());
                use = new UsePreset("vista previa", PresetLibrary.PreampCompensation(preview.PeakGainDb()), PreviewUseFile);
            }
            Dictionary<string, string>? corrections = null;
            if (_previewCorrection is { } pc)
            {
                AtomicFile.WriteIfChanged(Path.Combine(_settings.ApoEqDualDirectory, PreviewCorrectionFile), pc.Preset.Format());
                corrections = new() { [pc.Headphone] = PreviewCorrectionFile };
            }
            var content = ApoConfigBuilder.Build(_settings.Headphones, use, outputIds, corrections);
            if (AtomicFile.WriteIfChanged(path, content)) Log.Info($"Config de APO actualizada ({use.Name})");
        }
        catch (Exception ex)
        {
            // Se llama desde temporizadores del sistema: una excepción sin capturar cerraría la app
            Log.Error($"No se pudo escribir la config de APO ({path}): {ex.Message}");
        }
    }

    /// <summary>
    /// Al editar un preset de uso, APO aplica los filtros nuevos al momento, pero la compensación de preamp
    /// está en active.txt: se recalcula aquí para que un realce nuevo no sature.
    /// </summary>
    private void WatchPresetFiles()
    {
        try
        {
            _presetWatcher = new FileSystemWatcher(_presets.Directory, "*.txt")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            // Los editores guardan en varios pasos: se espera a que terminen
            _presetDebounce = new Timer(_ =>
            {
                try
                {
                    OnPresetFilesChanged();
                }
                catch (Exception ex)
                {
                    Log.Error($"Error al procesar el cambio de presets: {ex}");
                }
            });
            FileSystemEventHandler onChange = (_, _) => _presetDebounce.Change(TimeSpan.FromMilliseconds(400), Timeout.InfiniteTimeSpan);
            _presetWatcher.Changed += onChange;
            _presetWatcher.Created += onChange;
            _presetWatcher.Deleted += onChange;
            _presetWatcher.Renamed += (s, e) => onChange(s, e);
            _presetWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo vigilar la carpeta de presets: {ex.Message}");
        }
    }

    private void OnPresetFilesChanged()
    {
        lock (_gate)
        {
            if (_presets.Exists(_usePreset))
            {
                WriteApoConfig(); // se editó: recalcular la compensación
                return;
            }
            // Se borró o renombró el preset activo: se vuelve a resolver (y un preset manual que ya no existe se suelta)
            Log.Info($"El preset activo '{_usePreset}' ya no existe");
            _manualPreset = null;
            ApplyPreset(ResolveFor(_lastApp?.Exe), _lastApp);
        }
        RaiseStateChanged();
    }

    private void OnDevicesChanged()
    {
        RefreshDevices();
        _chatMix.Refresh(); // las apps pueden haber pasado a sonar por otra salida
    }

    private void RefreshDevices()
    {
        IReadOnlyList<NewOutput> newHeadphones = [];
        try
        {
            RefreshDevicesCore(ref newHeadphones);
        }
        finally
        {
            foreach (var output in newHeadphones)
            {
                var device = output.Device;
                Log.Info($"Salida nueva sin configurar: {device.Name} ({device.Enumerator}, {device.FormFactor})");
                HeadphoneNoticeRaised?.Invoke(new HeadphoneNotice(device, output.OutputIds));
            }
        }
    }

    private void RefreshDevicesCore(ref IReadOnlyList<NewOutput> newHeadphones)
    {
        lock (_gate)
        {
            HeadphoneMatch? match;
            IReadOnlyList<HeadphoneMatch> connected;
            try
            {
                var devices = _devices.GetActiveDevices();
                // Salidas nuevas desde la última lectura que podrían ser audífonos sin configurar
                if (_activeOutputs is not null && _settings.HeadphoneNotices)
                {
                    // Cada salida avisa una vez por sesión: una reconexión (suspensión, Bluetooth que se reconecta)
                    // no vuelve a avisar si ya se la ignoró o se pulsó «Ahora no»
                    newHeadphones = NewHeadphoneDetector.Find(_activeOutputs.Concat(_notifiedOutputs).ToHashSet(StringComparer.OrdinalIgnoreCase),
                        devices, _settings.Headphones, _settings.ExcludePatterns, DismissedNow());
                    _notifiedOutputs.UnionWith(newHeadphones.SelectMany(o => o.OutputIds));
                }
                _activeOutputs = devices.Where(d => d.Flow == DeviceFlow.Playback).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                connected = HeadphoneSelector.SelectAll(devices, _settings.Headphones, _settings.ExcludePatterns);
                // La elección a mano dura mientras ese audífono siga conectado: al desconectarlo vuelve la prioridad
                if (_settings.PreferredHeadphone is { } preferred && connected.All(m => m.Profile.Name != preferred))
                {
                    _settings.PreferredHeadphone = null;
                    _store.TryUpdate(s => s.PreferredHeadphone = null);
                }
                match = connected.FirstOrDefault(m => m.Profile.Name == _settings.PreferredHeadphone) ?? connected.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Log.Error($"No se pudieron leer los dispositivos: {ex.Message}");
                return;
            }

            _headphone = match;
            var connectedChanged = !connected.Select(m => m.Profile.Name).SequenceEqual(_connected.Select(m => m.Profile.Name));
            var outputsChanged = !connected.Select(m => m.Output.Id).SequenceEqual(_connected.Select(m => m.Output.Id));
            _connected = connected;
            // active.txt lleva el GUID de la salida de cada audífono conectado: se reescribe si cambian
            if (outputsChanged) WriteApoConfig();
            var headphoneChanged = match?.Profile.Name != _lastHeadphone;
            _lastHeadphone = match?.Profile.Name;

            if (headphoneChanged)
                Log.Info(match is null
                    ? "Ningún audífono configurado conectado"
                    : $"Audífono detectado: {match.Profile.Name} ({match.Output.Name})");

            if (match is null)
            {
                _appliedOutputId = _appliedMicId = null;
            }
            else if (_settings.SwitchDefaultDevices)
            {
                // Cada dispositivo se aplica una sola vez y solo se marca si salió bien: así no se pelea
                // con un cambio manual, pero sí se aplica un micrófono que aparece después que la salida
                // o se reintenta un cambio que falló
                if (match.Output.Id != _appliedOutputId && _devices.TrySetDefault(match.Output))
                    _appliedOutputId = match.Output.Id;
                if (match.Microphone is { } mic && mic.Id != _appliedMicId && _devices.TrySetDefault(mic))
                    _appliedMicId = mic.Id;
            }

            if (!headphoneChanged && !connectedChanged) return;
        }
        RaiseStateChanged();
    }

    /// <summary>
    /// Si el aviso de esa salida sigue valiendo: conectada, sin configurar, no descartada y con los avisos activos
    /// (un aviso en cola puede quedar viejo mientras se muestra el anterior).
    /// </summary>
    public bool IsUnconfiguredOutput(HeadphoneNotice notice)
    {
        var device = notice.Device;
        lock (_gate)
            return _settings.HeadphoneNotices
                && notice.OutputIds.Append(device.Id).Any(id => _activeOutputs?.Contains(id) == true) // queda alguna salida del aparato
                && !NewHeadphoneDetector.IsDismissed(device, DismissedNow())
                && !_settings.Headphones.Any(h => !string.IsNullOrWhiteSpace(h.DevicePattern)
                    && device.Name.Contains(h.DevicePattern, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>«No es un audífono»: las salidas de ese aparato no vuelven a avisar.</summary>
    public void DismissOutput(HeadphoneNotice notice)
    {
        lock (_gate)
        {
            DismissDevice(notice);
            Log.Info($"No es un audífono: {notice.Device.Name}");
        }
    }

    /// <summary>Descartados para siempre («No es un audífono») y en esta sesión (aparatos recién configurados).</summary>
    private List<string> DismissedNow() => _settings.DismissedOutputs.Concat(_sessionDismissed).ToList();

    /// <summary>Guarda el aparato (y sus salidas) para no volver a avisar. Se llama con el candado tomado.</summary>
    private void DismissDevice(HeadphoneNotice notice)
    {
        var list = _settings.DismissedOutputs.Concat(notice.DismissKeys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _settings.DismissedOutputs = list;
        _store.TryUpdate(s => s.DismissedOutputs = list);
    }

    /// <summary>Salidas y micrófonos activos ahora (para elegirlos en la pantalla Audífonos).</summary>
    public IReadOnlyList<AudioDevice> GetAudioDevices()
    {
        try
        {
            return _devices.GetActiveDevices();
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudieron leer los dispositivos: {ex.Message}");
            return [];
        }
    }

    /// <summary>Audífonos conectados ahora, con su salida y micrófono reconocidos.</summary>
    public IReadOnlyList<HeadphoneMatch> ConnectedHeadphones
    {
        get { lock (_gate) return _connected; }
    }

    /// <summary>
    /// Cambia un audífono: nombre propio, salida que lo reconoce y micrófono (<c>null</c> = el del mismo aparato).
    /// </summary>
    /// <returns>Un error para mostrar, o <c>null</c> si se guardó.</returns>
    public string? UpdateHeadphone(string currentName, string name, string devicePattern, string? microphonePattern)
    {
        name = name.Trim();
        devicePattern = devicePattern.Trim();
        if (name.Length == 0) return "El nombre no puede quedar vacío.";
        if (devicePattern.Length == 0) return "Elige la salida del audífono.";
        lock (_gate)
        {
            var index = _settings.Headphones.FindIndex(h => h.Name == currentName);
            if (index < 0) return "Ese audífono ya no existe.";
            if (_settings.Headphones.Any(h => h.Name != currentName && h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return $"Ya hay un audífono llamado «{name}».";
            // Dos audífonos en la misma salida sumarían sus correcciones
            if (_connected.FirstOrDefault(m => m.Profile.Name != currentName
                    && m.Output.Name.Contains(devicePattern, StringComparison.OrdinalIgnoreCase)) is { } taken)
                return $"Esa salida ya es de «{taken.Profile.Name}».";
            var headphones = _settings.Headphones.ToList();
            headphones[index] = headphones[index] with { Name = name, DevicePattern = devicePattern, MicrophonePattern = microphonePattern };
            var preferred = _settings.PreferredHeadphone == currentName ? name : _settings.PreferredHeadphone;
            _settings.Headphones = headphones;
            _settings.PreferredHeadphone = preferred;
            _store.TryUpdate(s => (s.Headphones, s.PreferredHeadphone) = (headphones, preferred));
            if (_lastHeadphone == currentName) _lastHeadphone = name; // un cambio de nombre no es otro audífono
            Log.Info($"Audífono actualizado: {currentName} → {name} («{devicePattern}», micrófono {microphonePattern ?? "automático"})");
            _connected = []; // fuerza a releer los audífonos conectados con los nuevos datos
            WriteApoConfig(); // y active.txt con el patrón nuevo, aunque no haya ninguno conectado
        }
        RefreshDevices();
        RaiseStateChanged();
        return null;
    }

    /// <summary>Quita un audífono (su archivo de corrección se conserva).</summary>
    public void RemoveHeadphone(string name)
    {
        lock (_gate)
        {
            var headphones = _settings.Headphones.Where(h => h.Name != name).ToList();
            if (headphones.Count == _settings.Headphones.Count) return;
            var preferred = _settings.PreferredHeadphone == name ? null : _settings.PreferredHeadphone;
            _settings.Headphones = headphones;
            _settings.PreferredHeadphone = preferred;
            _store.TryUpdate(s => (s.Headphones, s.PreferredHeadphone) = (headphones, preferred));
            Log.Info($"Audífono quitado: {name}");
            WriteApoConfig();
        }
        RefreshDevices();
        RaiseStateChanged();
    }

    /// <summary>Agrega a mano una salida conectada como audífono («+ Agregar audífono»).</summary>
    public (HeadphoneProfile Profile, bool Added) AddHeadphone(AudioDevice output) =>
        AddHeadphone(new HeadphoneNotice(output, [output.Id]));

    /// <summary>Audífonos configurados, en orden de prioridad.</summary>
    public IReadOnlyList<HeadphoneProfile> Headphones
    {
        get { lock (_gate) return _settings.Headphones.ToList(); }
    }

    /// <summary>
    /// «Configurar» desde el aviso: registra el audífono con una corrección vacía (no cambia el sonido; se edita en
    /// la pantalla de Audífonos) para que EqDual lo reconozca, lo use como salida predeterminada y le aplique el preset
    /// de uso. Pasa a ser el audífono activo.
    /// </summary>
    /// <returns>El audífono registrado y si se agregó (falso si ya había uno que reconoce esa salida).</returns>
    public (HeadphoneProfile Profile, bool Added) AddHeadphone(HeadphoneNotice notice)
    {
        var device = notice.Device;
        HeadphoneProfile profile;
        lock (_gate)
        {
            // Las otras salidas del aparato (Altavoces junto a Auriculares) no avisan como si fuera otro. Solo en esta
            // sesión: si luego se borra el audífono, el aparato debe poder avisar de nuevo
            _sessionDismissed.UnionWith(notice.DismissKeys);
            // Ya reconocido (p. ej. se configuró desde otro aviso de la cola): no se duplica
            if (_settings.Headphones.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.DevicePattern)
                    && device.Name.Contains(h.DevicePattern, StringComparison.OrdinalIgnoreCase)) is { } known)
                return (known, false);
            // Nombre único: si ya hay otro audífono con ese nombre (que no reconoce esta salida), se numera
            var baseName = device.DisplayName.Trim();
            var name = baseName;
            for (var n = 2; _settings.Headphones.Any(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
                name = $"{baseName} ({n})";
            var pattern = HeadphoneSelector.PatternFor(device);
            var file = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".txt";
            var correction = Path.Combine(_settings.ApoEqDualDirectory, "correction", file);
            try
            {
                if (!File.Exists(correction))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(correction)!);
                    AtomicFile.WriteAllText(correction, $"# Corrección de {name}: vacía por ahora (no cambia el sonido)\r\nPreamp: 0 dB\r\n");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"No se pudo crear la corrección de {name}: {ex.Message}");
            }
            profile = new HeadphoneProfile(name, pattern, file);
            var headphones = _settings.Headphones.Append(profile).ToList();
            // Se acaba de conectar y configurar: pasa a ser el activo aunque haya otro audífono conectado
            _settings.Headphones = headphones;
            _settings.PreferredHeadphone = name;
            _store.TryUpdate(s => (s.Headphones, s.PreferredHeadphone) = (headphones, name));
            Log.Info($"Audífono agregado: {name} (coincide con «{pattern}»)");
            WriteApoConfig();
        }
        RefreshDevices();
        return (profile, true);
    }

    private const string PreviewUseFile = "preview-use.txt";
    private const string PreviewCorrectionFile = "preview-correction.txt";
    private ParametricPreset? _previewUse;
    private (string Headphone, ParametricPreset Preset)? _previewCorrection;

    /// <summary>Lee un preset de uso para editarlo.</summary>
    public ParametricPreset ReadUsePreset(string name)
    {
        try
        {
            return _presets.Read(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo leer el preset {name}: {ex.Message}");
            return new ParametricPreset(0, []);
        }
    }

    /// <summary>Error si el nombre no sirve para un preset nuevo, o <c>null</c>.</summary>
    public string? ValidateNewPresetName(string name) => _presets.ValidateNewName(name);

    /// <summary>
    /// Oye un preset de uso mientras se edita, en lugar del activo (<c>null</c> termina la vista previa). Con la
    /// compensación de preamp calculada al momento.
    /// </summary>
    public void PreviewUsePreset(ParametricPreset? preset)
    {
        lock (_gate)
        {
            _previewUse = preset;
            WriteApoConfig();
        }
    }

    /// <summary>Guarda un preset de uso (nuevo o existente) y termina la vista previa.</summary>
    /// <returns>Un error para mostrar, o <c>null</c>.</returns>
    public string? SaveUsePreset(string name, ParametricPreset preset)
    {
        try
        {
            lock (_gate)
            {
                _presets.Save(name.Trim(), preset);
                _previewUse = null;
                WriteApoConfig();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo guardar el preset {name}: {ex.Message}");
            return $"No se pudo guardar: {ex.Message}";
        }
        RaiseStateChanged();
        return null;
    }

    /// <summary>Borra un preset de uso propio; las reglas que lo usaban pasan al de por defecto.</summary>
    public string? DeleteUsePreset(string name)
    {
        if (PresetLibrary.IsBuiltIn(name)) return "Los presets incluidos no se borran (puedes editarlos).";
        try
        {
            lock (_gate)
            {
                _presets.Delete(name);
                // Las reglas que lo usaban se quitan (esas apps pasan al preset por defecto)
                var saved = _store.TryUpdate(s =>
                {
                    foreach (var exe in s.AppRules.Where(r => r.Value == name).Select(r => r.Key).ToList())
                    {
                        s.AppRules.Remove(exe);
                        s.AppNames.Remove(exe);
                    }
                    if (s.DefaultUsePreset == name) s.DefaultUsePreset = PresetLibrary.Flat;
                });
                if (saved is not null)
                {
                    _settings.AppRules = saved.AppRules;
                    _settings.AppNames = saved.AppNames;
                    _settings.DefaultUsePreset = saved.DefaultUsePreset;
                }
                if (_tempPreset?.Preset == name) _tempPreset = null;
                if (_manualPreset == name) _manualPreset = null;
                if (_usePreset == name) ApplyPreset(ResolveFor(_lastApp?.Exe), _lastApp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"No se pudo borrar: {ex.Message}";
        }
        RaiseStateChanged();
        return null;
    }

    /// <summary>Reglas que usan un preset (para avisar antes de borrarlo).</summary>
    public int RulesUsing(string preset)
    {
        lock (_gate) return _settings.AppRules.Count(r => r.Value == preset) + (_settings.DefaultUsePreset == preset ? 1 : 0);
    }

    private string CorrectionPath(HeadphoneProfile h) => Path.Combine(_settings.ApoEqDualDirectory, "correction", h.CorrectionPreset);

    /// <summary>Lee la corrección de un audífono para editarla.</summary>
    public ParametricPreset ReadCorrection(string headphone)
    {
        lock (_gate)
        {
            var h = _settings.Headphones.FirstOrDefault(p => p.Name == headphone);
            var path = h is null ? null : CorrectionPath(h);
            try
            {
                return path is not null && File.Exists(path) ? ParametricPreset.Parse(File.ReadAllText(path)) : new ParametricPreset(0, []);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"No se pudo leer la corrección de {headphone}: {ex.Message}");
                return new ParametricPreset(0, []);
            }
        }
    }

    /// <summary>Oye una corrección mientras se edita (<c>null</c> termina la vista previa).</summary>
    public void PreviewCorrection(string headphone, ParametricPreset? preset)
    {
        lock (_gate)
        {
            _previewCorrection = preset is null ? null : (headphone, preset);
            WriteApoConfig();
        }
    }

    /// <summary>Guarda la corrección de un audífono y termina su vista previa.</summary>
    public string? SaveCorrection(string headphone, ParametricPreset preset)
    {
        try
        {
            lock (_gate)
            {
                var h = _settings.Headphones.FirstOrDefault(p => p.Name == headphone);
                if (h is null) return "Ese audífono ya no existe.";
                var path = CorrectionPath(h);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, preset.Format());
                Log.Info($"Corrección guardada: {headphone}");
                _previewCorrection = null;
                WriteApoConfig();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo guardar la corrección de {headphone}: {ex.Message}");
            return $"No se pudo guardar: {ex.Message}";
        }
        return null;
    }

    // ---- Variantes de la corrección ----

    /// <summary>Reemplaza un audífono en la configuración (en memoria y en disco). Llamar dentro de <c>_gate</c>.</summary>
    private void ReplaceHeadphone(int index, HeadphoneProfile profile)
    {
        var headphones = _settings.Headphones.ToList();
        headphones[index] = profile;
        _settings.Headphones = headphones;
        _store.TryUpdate(s => s.Headphones = headphones);
    }

    /// <summary>Elige la variante de corrección de un audífono; se oye al momento si está conectado.</summary>
    public string? SetActiveVariant(string headphone, string variant)
    {
        lock (_gate)
        {
            var index = _settings.Headphones.FindIndex(h => h.Name == headphone);
            if (index < 0) return "Ese audífono ya no existe.";
            var profile = _settings.Headphones[index];
            var variants = profile.AllVariants();
            if (variants.FirstOrDefault(v => v.Name == variant) is not { } chosen) return "Esa variante ya no existe.";
            ReplaceHeadphone(index, profile with { CorrectionPreset = chosen.File, Variants = variants });
            Log.Info($"Corrección de {headphone}: variante «{variant}»");
            _connected = []; // los conectados guardan el perfil: se releen con la variante nueva
            WriteApoConfig();
        }
        RefreshDevices();
        RaiseStateChanged();
        return null;
    }

    /// <summary>Error si el nombre no sirve para una variante nueva de ese audífono, o <c>null</c>.</summary>
    public string? ValidateVariantName(string headphone, string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Escribe un nombre.";
        if (name.Length > 40) return "El nombre es demasiado largo (máximo 40 letras).";
        lock (_gate)
        {
            var profile = _settings.Headphones.FirstOrDefault(h => h.Name == headphone);
            if (profile is null) return "Ese audífono ya no existe.";
            return profile.AllVariants().Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ? $"Ya hay una variante llamada «{name}»." : null;
        }
    }

    /// <summary>Crea una variante con esa curva y la deja activa.</summary>
    public string? AddVariant(string headphone, string name, ParametricPreset content)
    {
        name = name.Trim();
        if (ValidateVariantName(headphone, name) is { } invalid) return invalid;
        try
        {
            lock (_gate)
            {
                var index = _settings.Headphones.FindIndex(h => h.Name == headphone);
                if (index < 0) return "Ese audífono ya no existe.";
                var profile = _settings.Headphones[index];
                // En una subcarpeta propia: así no choca con el archivo de corrección de un audífono nuevo
                var correction = Path.Combine(_settings.ApoEqDualDirectory, "correction");
                Directory.CreateDirectory(Path.Combine(correction, VariantsFolder));
                var stem = SafeFileName($"{headphone} - {name}");
                var file = $@"{VariantsFolder}\{stem}.txt";
                for (var n = 2; File.Exists(Path.Combine(correction, file)); n++) file = $@"{VariantsFolder}\{stem} ({n}).txt";
                AtomicFile.WriteAllText(Path.Combine(correction, file), content.Format());
                var variants = profile.AllVariants().Append(new CorrectionVariant(name, file)).ToList();
                ReplaceHeadphone(index, profile with { CorrectionPreset = file, Variants = variants });
                Log.Info($"Variante nueva de {headphone}: «{name}» ({file})");
                _connected = [];
                WriteApoConfig();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo crear la variante {name} de {headphone}: {ex.Message}");
            return $"No se pudo guardar: {ex.Message}";
        }
        RefreshDevices();
        RaiseStateChanged();
        return null;
    }

    /// <summary>Quita una variante (su archivo se conserva). La última no se quita; si era la activa, pasa la primera.</summary>
    public string? RemoveVariant(string headphone, string name)
    {
        lock (_gate)
        {
            var index = _settings.Headphones.FindIndex(h => h.Name == headphone);
            if (index < 0) return "Ese audífono ya no existe.";
            var profile = _settings.Headphones[index];
            var variants = profile.AllVariants().ToList();
            if (variants.Count <= 1) return "El audífono necesita al menos una variante.";
            if (variants.RemoveAll(v => v.Name == name) == 0) return null;
            var active = variants.Any(v => v.File.Equals(profile.CorrectionPreset, StringComparison.OrdinalIgnoreCase))
                ? profile.CorrectionPreset : variants[0].File;
            ReplaceHeadphone(index, profile with { CorrectionPreset = active, Variants = variants });
            Log.Info($"Variante quitada de {headphone}: «{name}»");
            _connected = [];
            WriteApoConfig();
        }
        RefreshDevices();
        RaiseStateChanged();
        return null;
    }

    private const string VariantsFolder = "variantes";

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "correccion" : clean;
    }

    // ---- Primer arranque ----

    /// <summary>Si ya se terminó el asistente de primer arranque.</summary>
    public bool SetupDone
    {
        get { lock (_gate) return _settings.SetupDone; }
    }

    public void CompleteSetup()
    {
        lock (_gate)
        {
            _settings.SetupDone = true;
            _store.TryUpdate(s => s.SetupDone = true);
        }
    }

    /// <summary>
    /// Equalizer APO acaba de quedar preparado (carpeta y permiso nuevos): se crean los presets, se escribe
    /// <c>active.txt</c> y se empiezan a vigilar los presets, que al arrancar no se pudo.
    /// </summary>
    /// <param name="eqDualDirectory">Carpeta de EqDual dentro de la config de APO (puede no ser la de siempre).</param>
    public void ApoPrepared(string eqDualDirectory)
    {
        lock (_gate)
        {
            if (!string.Equals(eqDualDirectory, _settings.ApoEqDualDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _settings.ApoEqDualDirectory = eqDualDirectory;
                _store.TryUpdate(s => s.ApoEqDualDirectory = eqDualDirectory);
                _presets = new PresetLibrary(Path.Combine(eqDualDirectory, "use"));
                _presetWatcher?.Dispose();
                _presetWatcher = null;
                _presetDebounce?.Dispose();
                Log.Info($"Carpeta de EqDual en Equalizer APO: {eqDualDirectory}");
            }
            try
            {
                _presets.EnsureDefaults();
                // Audífonos marcados antes de preparar: su corrección vacía no se pudo crear entonces
                foreach (var h in _settings.Headphones.Where(h => !File.Exists(CorrectionPath(h))))
                    AtomicFile.WriteAllText(CorrectionPath(h), $"# Corrección de {h.Name}: vacía por ahora (no cambia el sonido)\r\nPreamp: 0 dB\r\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"No se pudieron crear los presets o correcciones: {ex.Message}");
            }
            WriteApoConfig();
        }
        if (_presetWatcher is null) WatchPresetFiles();
        RaiseStateChanged();
    }

    // ---- AutoEq ----

    private static readonly HttpClient Http = CreateHttp();
    private IReadOnlyList<AutoEqEntry>? _autoEq;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EqDual");
        return http;
    }

    /// <summary>Suelta la lista de AutoEq en memoria (al cerrar la búsqueda; queda guardada en disco).</summary>
    public void ReleaseAutoEqIndex() => _autoEq = null;

    private string AutoEqCachePath => Path.Combine(Path.GetDirectoryName(_store.FilePath) ?? ".", "autoeq-index.md");

    /// <summary>
    /// Busca en el índice de AutoEq. El índice (~1 MB) se descarga la primera vez y se guarda una semana; sin conexión
    /// se usa el guardado aunque sea viejo.
    /// </summary>
    public async Task<(IReadOnlyList<AutoEqEntry> Results, string? Error)> SearchAutoEqAsync(string query, CancellationToken ct = default)
    {
        if (_autoEq is null)
        {
            var cache = AutoEqCachePath;
            string? text = null;
            if (File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < TimeSpan.FromDays(7))
                text = await ReadCacheAsync(cache);
            if (text is null)
            {
                try
                {
                    text = await Http.GetStringAsync(AutoEqIndex.IndexUrl, ct);
                    Log.Info("Índice de AutoEq descargado");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    Log.Error($"No se pudo descargar el índice de AutoEq: {ex.Message}");
                    text = await ReadCacheAsync(cache); // sin conexión sirve aunque sea viejo
                    if (text is null) return ([], "No se pudo descargar la lista de AutoEq. Revisa la conexión a internet.");
                }
                // Guardarla es opcional: si falla, la búsqueda sigue con lo descargado
                try
                {
                    AtomicFile.WriteAllText(cache, text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error($"No se pudo guardar el índice de AutoEq en {cache}: {ex.Message}");
                }
            }
            var entries = AutoEqIndex.Parse(text);
            if (entries.Count == 0) return ([], "La lista de AutoEq llegó vacía o en un formato desconocido.");
            _autoEq = entries;
        }
        return (AutoEqIndex.Search(_autoEq, query), null);
    }

    private static async Task<string?> ReadCacheAsync(string path)
    {
        try
        {
            return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo leer el índice de AutoEq guardado ({path}): {ex.Message}");
            return null;
        }
    }

    /// <summary>Descarga la corrección de AutoEq de una medición y la agrega como variante activa del audífono.</summary>
    public async Task<string?> AddAutoEqVariantAsync(string headphone, AutoEqEntry entry, string variantName, CancellationToken ct = default)
    {
        string text;
        try
        {
            text = await Http.GetStringAsync(AutoEqIndex.ParametricUrl(entry), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            Log.Error($"No se pudo descargar la corrección de AutoEq de {entry.Name}: {ex.Message}");
            return "No se pudo descargar esa corrección. Revisa la conexión a internet.";
        }
        var parsed = ParametricPreset.Parse(text);
        if (parsed.Filters.Count == 0) return "Esa medición no tiene una corrección paramétrica que EqDual entienda.";
        var preset = new ParametricPreset(parsed.PreampDb, parsed.Filters,
            comments: [$"AutoEq: {entry.Name} ({entry.SourceLabel})", "https://github.com/jaakkopasanen/AutoEq"]);
        return AddVariant(headphone, variantName, preset);
    }

    /// <summary>Si la barra lateral de la ventana está minimizada.</summary>
    public bool SidebarCollapsed
    {
        get { lock (_gate) return _settings.SidebarCollapsed; }
        set
        {
            lock (_gate)
            {
                if (_settings.SidebarCollapsed == value) return;
                _settings.SidebarCollapsed = value;
                _store.TryUpdate(s => s.SidebarCollapsed = value);
            }
        }
    }

    /// <summary>
    /// Elige el audífono activo cuando hay varios conectados: pasa a ser la salida y el micrófono predeterminados
    /// (si esa opción está activa) y su corrección se aplica. La elección se recuerda.
    /// </summary>
    public void SetActiveHeadphone(string profileName)
    {
        lock (_gate)
        {
            if (_settings.PreferredHeadphone == profileName) return;
            _settings.PreferredHeadphone = profileName;
            _store.TryUpdate(s => s.PreferredHeadphone = profileName);
            Log.Info($"Audífono elegido: {profileName}");
        }
        RefreshDevices();
        _chatMix.Refresh(); // las apps pasan a sonar por la nueva salida predeterminada
    }

    private AppState Snapshot() => new(_headphone, _usePreset, _presetApp, _manualPreset is not null, _lastApp, _chatMix.Value)
    {
        Connected = _connected,
    };

    private void RaiseStateChanged()
    {
        AppState state;
        lock (_gate) state = Snapshot();
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        // Primero se cortan los eventos de dispositivos: un refresco tardío del ChatMix volvería a atenuar
        _devices.DevicesChanged -= OnDevicesChanged;
        try
        {
            _devices.Dispose();
            _presetWatcher?.Dispose();
            _presetDebounce?.Dispose();
            _noticeCheck.Dispose();
            _foreground.Dispose();
        }
        finally
        {
            // Pase lo que pase arriba: se guarda el último valor y las apps vuelven a su volumen normal
            _chatMixSave.Dispose();
            SaveChatMix();
            _chatMix.Dispose();
        }
    }
}
