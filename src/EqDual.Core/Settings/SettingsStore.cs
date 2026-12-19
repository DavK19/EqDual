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
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings();
            }
            catch (JsonException ex)
            {
                // Un archivo dañado no debe impedir que la app arranque: se usan los valores por defecto
                // y se conserva el archivo original para poder revisarlo
                Log.Error($"settings.json inválido, se usan valores por defecto: {ex.Message}");
                return new AppSettings();
            }
        }

        var settings = new AppSettings();
        Save(settings);
        return settings;
    }

    public void Save(AppSettings settings) =>
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
}
