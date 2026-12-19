using EqDual.Core.Apo;
using EqDual.Core.Audio;
using EqDual.Core.Foreground;
using EqDual.Core.Presets;
using EqDual.Core.Settings;
using EqDual.Core.Util;

namespace EqDual.Core;

/// <summary>Foto del estado de la app, para mostrarlo en la interfaz.</summary>
/// <param name="Headphone">Audífono conectado, o <c>null</c>.</param>
/// <param name="UsePreset">Preset de uso aplicado.</param>
/// <param name="App">Ejecutable que decidió el preset (<c>null</c> si no se sabe o si es manual).</param>
/// <param name="IsManual">Si el preset está fijado a mano.</param>
/// <param name="LastApp">Última app relevante en primer plano (no ignorada), para asignarle una regla.</param>
public sealed record AppState(HeadphoneMatch? Headphone, string UsePreset, string? App, bool IsManual, string? LastApp);

/// <summary>
/// Orquesta los servicios: audífono conectado → salida/micrófono predeterminados y corrección;
/// app en primer plano → preset de uso; todo se traduce en <c>eqdual\active.txt</c> para Equalizer APO.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly object _gate = new();
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly PresetLibrary _presets;
    private readonly DeviceService _devices = new();
    private readonly ForegroundWatcher _foreground;

    private string? _lastHeadphone;
    private string? _appliedOutputId;
    private string? _appliedMicId;
    private HeadphoneMatch? _headphone;
    private string _usePreset;
    private string? _presetApp;
    private string? _manualPreset;
    private string? _lastApp;
    private FileSystemWatcher? _presetWatcher;
    private Timer? _presetDebounce;

    /// <summary>Se lanza (en un hilo del sistema) cuando cambia algo visible del estado.</summary>
    public event Action<AppState>? StateChanged;

    /// <summary>Debe crearse en el hilo de la interfaz: el detector de primer plano necesita su bucle de mensajes.</summary>
    public AppHost(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;
        _presets = new PresetLibrary(Path.Combine(settings.ApoEqDualDirectory, "use"));
        _usePreset = settings.DefaultUsePreset;
        _devices.DevicesChanged += RefreshDevices;
        _foreground = new ForegroundWatcher();
        _foreground.ForegroundChanged += OnForegroundChanged;
    }

    public AppState State
    {
        get { lock (_gate) return Snapshot(); }
    }

    /// <summary>Presets de uso disponibles.</summary>
    public IReadOnlyList<string> UsePresets => _presets.Names();

    /// <summary>Carpeta de los presets de uso.</summary>
    public string UsePresetsDirectory => _presets.Directory;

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
        lock (_gate) WriteApoConfig();
        WatchPresetFiles();
        RefreshDevices();
        OnForegroundChanged(ForegroundWatcher.CurrentExe());
    }

    /// <summary>Fija un preset a mano (<c>null</c> vuelve al modo automático por app).</summary>
    public void SetManualPreset(string? preset)
    {
        lock (_gate)
        {
            _manualPreset = preset;
            Log.Info(preset is null ? "Preset automático por app" : $"Preset fijado a mano: {preset}");
            ApplyPreset(preset ?? ResolveFor(_lastApp));
        }
        RaiseStateChanged();
    }

    /// <summary>Asigna (o quita, con <c>null</c>) una regla de preset para un ejecutable y la guarda.</summary>
    public void AssignRule(string exe, string? preset)
    {
        lock (_gate)
        {
            if (preset is null) _settings.AppRules.Remove(exe);
            else _settings.AppRules[exe] = preset;
            Log.Info(preset is null ? $"Regla eliminada: {exe}" : $"Regla: {exe} → {preset}");
            try
            {
                _store.Save(_settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"No se pudo guardar settings.json: {ex.Message}");
            }
            if (_manualPreset is null) ApplyPreset(ResolveFor(_lastApp));
        }
        RaiseStateChanged();
    }

    private void OnForegroundChanged(string? exe)
    {
        lock (_gate)
        {
            // Escritorio, barra de tareas, la propia app...: no cambian nada
            if (exe is not null && _settings.IgnoredProcesses.Contains(exe, StringComparer.OrdinalIgnoreCase)) return;
            if (exe is not null) _lastApp = exe;
            if (_manualPreset is not null) return;
            if (!ApplyPreset(ResolveFor(exe), exe)) return;
        }
        RaiseStateChanged();
    }

    private string ResolveFor(string? exe)
    {
        var preset = ProfileResolver.Resolve(exe, _settings.AppRules, _settings.DefaultUsePreset, _usePreset, _settings.KeepLastWhenNoRule);
        if (_presets.Exists(preset)) return preset;
        Log.Error($"El preset '{preset}' no existe en {_presets.Directory}; se usa '{PresetLibrary.Flat}'");
        return PresetLibrary.Flat;
    }

    /// <summary>Aplica el preset si cambió (o si cambió la app que lo decidió). Devuelve si hubo cambios visibles.</summary>
    private bool ApplyPreset(string preset, string? app = null)
    {
        var changed = preset != _usePreset || app != _presetApp;
        if (preset != _usePreset) Log.Info($"Preset de uso: {preset}{(app is null ? "" : $" ({app})")}");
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
            var content = ApoConfigBuilder.Build(_settings.Headphones, _presets.Load(_usePreset));
            if (AtomicFile.WriteIfChanged(path, content)) Log.Info($"Config de APO actualizada ({_usePreset})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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
            _presetDebounce = new Timer(_ => { lock (_gate) WriteApoConfig(); });
            FileSystemEventHandler onChange = (_, _) => _presetDebounce.Change(TimeSpan.FromMilliseconds(400), Timeout.InfiniteTimeSpan);
            _presetWatcher.Changed += onChange;
            _presetWatcher.Created += onChange;
            _presetWatcher.Renamed += (s, e) => onChange(s, e);
            _presetWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo vigilar la carpeta de presets: {ex.Message}");
        }
    }

    private void RefreshDevices()
    {
        lock (_gate)
        {
            HeadphoneMatch? match;
            try
            {
                match = HeadphoneSelector.Select(_devices.GetActiveDevices(), _settings.Headphones, _settings.ExcludePatterns);
            }
            catch (Exception ex)
            {
                Log.Error($"No se pudieron leer los dispositivos: {ex.Message}");
                return;
            }

            _headphone = match;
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

            if (!headphoneChanged) return;
        }
        RaiseStateChanged();
    }

    private AppState Snapshot() => new(_headphone, _usePreset, _presetApp, _manualPreset is not null, _lastApp);

    private void RaiseStateChanged()
    {
        AppState state;
        lock (_gate) state = Snapshot();
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        _presetWatcher?.Dispose();
        _presetDebounce?.Dispose();
        _foreground.Dispose();
        _devices.Dispose();
    }
}
