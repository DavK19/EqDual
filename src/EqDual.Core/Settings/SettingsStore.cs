using System.Text.Json;
using EqDual.Core.Util;

namespace EqDual.Core.Settings;

/// <summary>Lee y guarda la configuración en <c>%AppData%\EqDual\settings.json</c>.</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static SettingsStore Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EqDual", "settings.json"));

    public string FilePath { get; } = path;

    /// <summary>Carga la configuración; si no existe, crea el archivo con los valores por defecto.</summary>
    public AppSettings Load()
    {
        if (TryLoad(out var settings)) return settings;
        // Un archivo dañado o ilegible no debe impedir que la app arranque: se usan los valores
        // por defecto y se conserva el archivo original para poder revisarlo
        return new AppSettings();
    }

    /// <summary>
    /// Como <see cref="Load"/>, pero devuelve <c>false</c> si el archivo existe y no se puede leer:
    /// quien vaya a guardar después no debe sobrescribir un archivo que el usuario tiene a medio editar.
    /// </summary>
    public bool TryLoad(out AppSettings settings)
    {
        if (!File.Exists(FilePath))
        {
            settings = new AppSettings();
            Save(settings);
            return true;
        }
        try
        {
            settings = Normalize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo leer settings.json: {ex.Message}");
            settings = new AppSettings();
            return false;
        }
    }

    /// <summary>
    /// Relee el archivo, aplica solo el cambio indicado y lo guarda: así no se pisan ediciones manuales.
    /// Si el archivo tiene errores no se toca (para no sobrescribir lo que el usuario está editando).
    /// </summary>
    /// <returns>La configuración con el cambio (aunque no se haya podido escribir), o <c>null</c> si el archivo tiene errores.</returns>
    public AppSettings? TryUpdate(Action<AppSettings> change) => TryUpdate(change, out _);

    /// <inheritdoc cref="TryUpdate(Action{AppSettings})"/>
    /// <param name="written">Si el archivo quedó escrito (falso si no se pudo, aunque se devuelva el cambio).</param>
    public AppSettings? TryUpdate(Action<AppSettings> change, out bool written)
    {
        written = false;
        // Varias actualizaciones a la vez (ChatMix desde un timer, reglas desde el menú) se harían
        // leer-cambiar-escribir intercaladas y una pisaría a la otra
        lock (_updateLock)
        {
            if (!TryLoad(out var onDisk))
            {
                Log.Error("settings.json tiene errores: el cambio no se guarda para no sobrescribirlo");
                return null;
            }
            change(onDisk);
            try
            {
                Save(onDisk);
                written = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // El cambio sigue valiendo en memoria durante esta sesión
                Log.Error($"No se pudo guardar settings.json: {ex.Message}");
            }
            return onDisk;
        }
    }

    private readonly object _updateLock = new();

    /// <summary>
    /// Un JSON válido editado a mano puede traer listas en null o perfiles incompletos:
    /// se corrigen aquí para que el resto de la app no tenga que comprobarlo.
    /// </summary>
    private static AppSettings Normalize(AppSettings? s)
    {
        if (s is null) return new AppSettings();
        var defaults = new AppSettings();
        s.Headphones = (s.Headphones ?? [])
            .Where(h => h is not null
                && !string.IsNullOrWhiteSpace(h.DevicePattern)
                && !string.IsNullOrWhiteSpace(h.CorrectionPreset))
            .Select(h => string.IsNullOrWhiteSpace(h.Name) ? h with { Name = h.DevicePattern } : h)
            // El nombre identifica al audífono (preferido, active.txt): si se repite, queda el primero
            .DistinctBy(h => h.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList();
        s.ExcludePatterns = (s.ExcludePatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        s.IgnoredProcesses = (s.IgnoredProcesses ?? defaults.IgnoredProcesses).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        // Las reglas se comparan sin distinguir mayúsculas (CS2.exe == cs2.exe); el JSON no conserva el comparador
        s.AppRules = IgnoreCase(s.AppRules);
        s.AppNames = IgnoreCase(s.AppNames);
        s.ChatProcesses = (s.ChatProcesses ?? defaults.ChatProcesses).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        s.ChatMixValue = Math.Clamp(s.ChatMixValue, -100, 100);
        s.DismissedOutputs = (s.DismissedOutputs ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        s.MutedNotices = (s.MutedNotices ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (s.NoticeCorner is not ("BottomRight" or "BottomLeft")) s.NoticeCorner = defaults.NoticeCorner;
        s.MediaProcesses = (s.MediaProcesses ?? defaults.MediaProcesses).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        s.ChannelVolumes = new Dictionary<string, int>(
            (s.ChannelVolumes ?? []).Where(kv => Enum.TryParse<ChatMix.MixerChannel>(kv.Key, true, out _))
                .ToDictionary(kv => kv.Key, kv => Math.Clamp(kv.Value, 0, 100)), StringComparer.OrdinalIgnoreCase);
        var look = new Appearance(s.AccentColor, s.Theme, s.Animations).Normalized();
        (s.AccentColor, s.Theme, s.Animations) = (look.AccentColor, look.Theme, look.Animations);
        s.ChatMixStep = s.ChatMixStep is >= 1 and <= 50 ? s.ChatMixStep : defaults.ChatMixStep;
        var hotkeys = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (action, combos) in s.Hotkeys ?? defaults.Hotkeys)
            if (!string.IsNullOrWhiteSpace(action))
                hotkeys[action] = (combos ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        s.Hotkeys = hotkeys;
        if (string.IsNullOrWhiteSpace(s.DefaultUsePreset)) s.DefaultUsePreset = defaults.DefaultUsePreset;
        if (string.IsNullOrWhiteSpace(s.ApoEqDualDirectory)) s.ApoEqDualDirectory = defaults.ApoEqDualDirectory;
        return s;
    }

    /// <summary>Copia sin distinguir mayúsculas; si hay claves repetidas (cs2.exe y CS2.exe), gana la última.</summary>
    private static Dictionary<string, string> IgnoreCase(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source ?? [])
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value)) result[key] = value;
        return result;
    }

    public void Save(AppSettings settings) =>
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
}
