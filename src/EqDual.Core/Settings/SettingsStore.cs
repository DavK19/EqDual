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
            .ToList();
        s.ExcludePatterns = (s.ExcludePatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        s.IgnoredProcesses = (s.IgnoredProcesses ?? defaults.IgnoredProcesses).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        // Las reglas se comparan sin distinguir mayúsculas (CS2.exe == cs2.exe); el JSON no conserva el comparador
        s.AppRules = IgnoreCase(s.AppRules);
        s.AppNames = IgnoreCase(s.AppNames);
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
