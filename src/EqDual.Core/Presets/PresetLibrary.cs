using EqDual.Core.Util;

namespace EqDual.Core.Presets;

/// <summary>Preset de uso listo para aplicar, con la compensación de preamp ya calculada.</summary>
/// <param name="IncludePath">Archivo a incluir (relativo a <c>eqdual\</c>); por defecto <c>use\{Name}.txt</c>.</param>
public sealed record UsePreset(string Name, double PreampCompensationDb, string? IncludePath = null)
{
    public string Include => IncludePath ?? $@"use\{Name}.txt";
}

/// <summary>Presets de uso (<c>eqdual\use\*.txt</c>): Plano, Pasos, Música, etc.</summary>
public sealed class PresetLibrary(string useDirectory)
{
    public const string Flat = "Plano";

    // Curvas de partida, suaves a propósito: se aplican ENCIMA de la corrección del audífono.
    // El usuario puede editarlas; solo se escriben si el archivo no existe.
    private static readonly Dictionary<string, string> Defaults = new()
    {
        [Flat] = "# Sin cambios sobre la corrección del audífono\n",
        ["Pasos"] = """
            # Juegos competitivos: menos graves (explosiones, música) y más presencia (pasos, recargas)
            Filter: ON LSC Fc 120 Hz Gain -4.0 dB Q 0.71
            Filter: ON PK Fc 2500 Hz Gain 3.0 dB Q 1.00
            Filter: ON PK Fc 5000 Hz Gain 2.5 dB Q 1.40

            """,
        ["Música"] = """
            # Música: un poco más de graves y de brillo
            Filter: ON LSC Fc 105 Hz Gain 3.0 dB Q 0.71
            Filter: ON HSC Fc 10000 Hz Gain 1.5 dB Q 0.71

            """,
        ["Voces"] = """
            # Podcasts, YouTube, streams: voces más claras y menos retumbe
            Filter: ON LSC Fc 120 Hz Gain -3.0 dB Q 0.71
            Filter: ON PK Fc 1500 Hz Gain 2.0 dB Q 1.00
            Filter: ON PK Fc 3000 Hz Gain 2.0 dB Q 1.20

            """,
        ["Películas"] = """
            # Películas y series: graves con cuerpo y diálogos presentes
            Filter: ON LSC Fc 80 Hz Gain 3.0 dB Q 0.71
            Filter: ON PK Fc 2000 Hz Gain 1.5 dB Q 1.00

            """,
    };

    private readonly HashSet<string> _reported = [];

    public string Directory { get; } = useDirectory;

    /// <summary>Crea los presets por defecto que falten (nunca sobrescribe los existentes).</summary>
    public void EnsureDefaults()
    {
        foreach (var (name, content) in Defaults)
        {
            var path = PathOf(name);
            if (File.Exists(path)) continue;
            AtomicFile.WriteAllText(path, content.Replace("\r\n", "\n"));
            Log.Info($"Preset de uso creado: {path}");
        }
    }

    /// <summary>Nombres disponibles, con "Plano" primero.</summary>
    public IReadOnlyList<string> Names()
    {
        if (!System.IO.Directory.Exists(Directory)) return [Flat];
        return System.IO.Directory.EnumerateFiles(Directory, "*.txt")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .OrderBy(n => n == Flat ? 0 : 1)
            .ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool Exists(string name) => File.Exists(PathOf(name));

    /// <summary>Lee el preset y calcula cuánto bajar el preamp para que no sature (0 si no hace falta).</summary>
    public UsePreset Load(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return new UsePreset(name, 0);
        var preset = ParametricPreset.Parse(File.ReadAllText(path));
        // Se relee en cada cambio de app: cada línea problemática se registra una sola vez
        foreach (var line in preset.Unparsed.Where(l => _reported.Add($"{name}|{l}")))
            Log.Error($"Preset '{name}': línea no reconocida, no cuenta para la compensación de preamp: {line}");
        return new UsePreset(name, PreampCompensation(preset.PeakGainDb()));
    }

    /// <summary>Lee un preset para editarlo (vacío si no existe).</summary>
    public ParametricPreset Read(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? ParametricPreset.Parse(File.ReadAllText(path)) : new ParametricPreset(0, []);
    }

    /// <summary>Guarda un preset (crea o reemplaza, de forma atómica).</summary>
    public void Save(string name, ParametricPreset preset)
    {
        System.IO.Directory.CreateDirectory(Directory);
        AtomicFile.WriteAllText(PathOf(name), preset.Format());
        Log.Info($"Preset de uso guardado: {name}");
    }

    /// <summary>Preset que trae EqDual: se vuelve a crear al iniciar si falta, así que no se ofrece borrarlo.</summary>
    public static bool IsBuiltIn(string name) => Defaults.ContainsKey(name);

    /// <summary>Borra un preset propio (los incluidos no se borran).</summary>
    public void Delete(string name)
    {
        if (IsBuiltIn(name)) return;
        File.Delete(PathOf(name));
        Log.Info($"Preset de uso borrado: {name}");
    }

    /// <summary>Error para mostrar si el nombre no sirve como preset nuevo, o <c>null</c> si vale.</summary>
    public string? ValidateNewName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Escribe un nombre.";
        if (name.Length > 40) return "El nombre es demasiado largo (máximo 40 letras).";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith('.'))
            return "El nombre no puede tener \\ / : * ? \" < > |.";
        if (Names().Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) return $"Ya hay un preset llamado «{name}».";
        return null;
    }

    /// <summary>Compensación para un pico dado: negativa y redondeada hacia abajo a 0.1 dB, o 0.</summary>
    public static double PreampCompensation(double peakDb) =>
        // El margen de 1e-6 evita que un 6.0000000001 de coma flotante se convierta en -6.1
        peakDb <= 0.05 ? 0 : -Math.Ceiling(peakDb * 10 - 1e-6) / 10;

    private string PathOf(string name) => Path.Combine(Directory, name + ".txt");
}
