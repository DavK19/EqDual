namespace EqDual.Core.Presets;

public static class ProfileResolver
{
    /// <summary>
    /// Preset de uso para la app activa.
    /// </summary>
    /// <param name="exe">Ejecutable en primer plano (por ejemplo <c>cs2.exe</c>), o <c>null</c> si no se pudo saber.</param>
    /// <param name="rules">Reglas <c>.exe → preset</c> (sin distinguir mayúsculas).</param>
    /// <param name="defaultPreset">Preset para apps sin regla.</param>
    /// <param name="previous">Preset aplicado hasta ahora.</param>
    /// <param name="keepLastWhenNoRule">Si las apps sin regla mantienen el preset anterior en vez del de defecto.</param>
    public static string Resolve(
        string? exe, IReadOnlyDictionary<string, string> rules, string defaultPreset, string? previous, bool keepLastWhenNoRule)
    {
        if (exe is not null && rules.TryGetValue(exe, out var preset)) return preset;
        if ((exe is null || keepLastWhenNoRule) && previous is not null) return previous;
        return defaultPreset;
    }
}
