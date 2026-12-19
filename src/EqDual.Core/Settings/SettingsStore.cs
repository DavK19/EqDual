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
        if (File.Exists(FilePath))
        {
            try
            {
                return Normalize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Un archivo dañado o ilegible no debe impedir que la app arranque: se usan los valores
                // por defecto y se conserva el archivo original para poder revisarlo
                Log.Error($"No se pudo leer settings.json, se usan valores por defecto: {ex.Message}");
                return new AppSettings();
            }
        }

        var settings = new AppSettings();
        Save(settings);
        return settings;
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
        if (string.IsNullOrWhiteSpace(s.ApoEqDualDirectory)) s.ApoEqDualDirectory = defaults.ApoEqDualDirectory;
        return s;
    }

    public void Save(AppSettings settings) =>
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
}
