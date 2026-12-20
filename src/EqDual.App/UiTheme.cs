using System.Windows;
using System.Windows.Media;
using EqDual.Core.Settings;

namespace EqDual.App;

/// <summary>
/// Aplica la apariencia a una ventana: tema (oscuro, claro o el de Windows) y color de resalte. El resalte
/// reemplaza el acento de Windows en los controles del tema Fluent (sliders, casillas, botones principales).
/// </summary>
internal static class UiTheme
{
    /// <summary>Colores que ofrece Opciones (cualquier <c>#RRGGBB</c> vale editando settings.json).</summary>
    public static readonly IReadOnlyList<(string Name, string Hex)> Palette =
    [
        ("Verde", "#3FBF7F"), ("Azul", "#5B9BFF"), ("Naranja", "#F2994A"), ("Morado", "#A78BFA"),
        ("Rosa", "#F472B6"), ("Rojo", "#F87171"), ("Turquesa", "#2DD4BF"),
    ];

    public static void Apply(Window window, Appearance look)
    {
        window.ThemeMode = look.Theme switch
        {
            "Light" => ThemeMode.Light,
            "System" => ThemeMode.System,
            _ => ThemeMode.Dark,
        };

        var accent = AppIcon.Parse(look.AccentColor);
        var onAccent = Luminance(accent) > 0.45 ? Color.FromRgb(0x0B, 0x0D, 0x10) : Colors.White;
        var r = window.Resources;

        // Colores base que usan los estilos Fluent, y los pinceles derivados por si se resolvieron antes
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
            r[key] = accent;
        foreach (var key in new[] { "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" })
            r[key] = Shade(accent, 0.8);
        r[SystemColors.AccentColorKey] = accent;
        r[SystemColors.AccentColorBrushKey] = Brush(accent);

        r["AccentFillColorDefaultBrush"] = Brush(accent);
        r["AccentFillColorSecondaryBrush"] = Brush(accent, 0.9);
        r["AccentFillColorTertiaryBrush"] = Brush(accent, 0.8);
        r["AccentFillColorSelectedTextBackgroundBrush"] = Brush(accent);
        r["AccentTextFillColorPrimaryBrush"] = Brush(accent);
        r["AccentTextFillColorSecondaryBrush"] = Brush(accent);
        r["AccentTextFillColorTertiaryBrush"] = Brush(accent, 0.8);
        r["AccentButtonBackground"] = Brush(accent);
        r["AccentButtonBackgroundPointerOver"] = Brush(accent, 0.9);
        r["AccentButtonBackgroundPressed"] = Brush(accent, 0.8);
        r["AccentButtonBorderBrush"] = Brush(accent);
        r["AccentButtonForeground"] = Brush(onAccent);
        r["AccentButtonForegroundPointerOver"] = Brush(onAccent);
        r["AccentButtonForegroundPressed"] = Brush(onAccent);
        r["TextOnAccentFillColorPrimaryBrush"] = Brush(onAccent);
        r["TextOnAccentFillColorSelectedTextBrush"] = Brush(onAccent);
        // Propio de EqDual: marcas de la barra lateral, tarjetas, etc.
        r["EqAccentBrush"] = Brush(accent);
        r["EqAccentSoftBrush"] = Brush(accent, 0.16);
        r["EqOnAccentBrush"] = Brush(onAccent);
    }

    /// <summary>Si se animan las transiciones: según la opción y, en modo «System», el ajuste de Windows.</summary>
    public static bool AnimationsOn(Appearance look) => look.Animations switch
    {
        "Always" => true,
        "Never" => false,
        _ => SystemParameters.ClientAreaAnimation,
    };

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    private static Color Shade(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    private static SolidColorBrush Brush(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }
}
