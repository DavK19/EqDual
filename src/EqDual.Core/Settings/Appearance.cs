using System.Text.RegularExpressions;

namespace EqDual.Core.Settings;

/// <summary>Apariencia de la interfaz: color de resalte, tema y animaciones.</summary>
public sealed partial record Appearance(string AccentColor, string Theme, string Animations)
{
    public const string DefaultAccent = "#3FBF7F";
    public static readonly IReadOnlyList<string> Themes = ["Dark", "Light", "System"];
    public static readonly IReadOnlyList<string> AnimationModes = ["System", "Always", "Never"];

    /// <summary>Corrige valores inválidos (editados a mano en settings.json) a los de defecto.</summary>
    public Appearance Normalized() => new(
        HexColor().IsMatch(AccentColor ?? "") ? AccentColor!.ToUpperInvariant() : DefaultAccent,
        Pick(Themes, Theme, "Dark"),
        Pick(AnimationModes, Animations, "System"));

    private static string Pick(IReadOnlyList<string> allowed, string? value, string fallback) =>
        allowed.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();
}
