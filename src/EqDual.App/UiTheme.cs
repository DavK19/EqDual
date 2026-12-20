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

    /// <summary>Paleta del diseño: fondo, barra lateral, tarjetas, bordes y textos.</summary>
    private static readonly Dictionary<string, (string Dark, string Light)> Surfaces = new()
    {
        ["EqBgBrush"] = ("#0F1115", "#F4F5F7"),
        ["EqSidebarBrush"] = ("#13161B", "#ECEEF1"),
        ["EqCardBrush"] = ("#171A20", "#FFFFFF"),
        ["EqBorderBrush"] = ("#2A2F38", "#D9DDE3"),
        ["EqDividerBrush"] = ("#22262E", "#E3E6EA"),
        ["EqHoverBrush"] = ("#1A1E25", "#E4E7EB"),
        ["EqSelectedBrush"] = ("#1F242C", "#DCE0E5"),
        ["EqTextBrush"] = ("#E8EAED", "#16181D"),
        ["EqTextDimBrush"] = ("#9AA3AE", "#5B6470"),
        ["EqTrackBrush"] = ("#2F3540", "#D3D8DF"),
    };

    /// <summary>Si el tema elegido resulta oscuro (con «System», según el modo de apps de Windows).</summary>
    public static bool IsDark(Appearance look) => look.Theme switch
    {
        "Light" => false,
        "System" => !WindowsUsesLightTheme(),
        _ => true,
    };

    public static void Apply(Window window, Appearance look)
    {
        var dark = IsDark(look);
        // El tema Fluent se aplica a toda la app (en la ventana sola no siempre toma efecto); el OSD y los
        // avisos dibujan sus propios colores
        var mode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (Application.Current.ThemeMode != mode) Application.Current.ThemeMode = mode;

        var accent = AppIcon.Parse(look.AccentColor);
        var onAccent = OnAccent(accent);
        ApplyToFluent(Application.Current.Resources, accent, onAccent);
        var r = window.Resources;
        foreach (var (key, (d, l)) in Surfaces) r[key] = Brush(AppIcon.Parse(dark ? d : l));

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

    /// <summary>
    /// Los estilos Fluent toman el acento de sus propios diccionarios al cargarse (un recurso en la ventana no
    /// los alcanza): se cambia ahí mismo. Si el pincel no está congelado se cambia su color, y los controles ya
    /// creados se actualizan al momento.
    /// </summary>
    private static void ApplyToFluent(ResourceDictionary dict, Color accent, Color onAccent)
    {
        foreach (var merged in dict.MergedDictionaries) ApplyToFluent(merged, accent, onAccent);
        foreach (var key in dict.Keys.OfType<string>().ToList())
        {
            if (!key.Contains("Accent") || key.Contains("Disabled")) continue;
            var value = dict[key];
            // Lo que va «sobre el acento» no toma el acento: el texto pasa a oscuro o blanco según el contraste,
            // y bordes y capas sobre el acento quedan como estaban
            var keep = key.StartsWith("ControlStrokeColorOnAccent") || key.StartsWith("LayerOnAccent");
            if (value is Color c)
            {
                dict[key] = key.StartsWith("TextOnAccent") ? onAccent : keep ? c : key.Contains("Dark") ? Shade(accent, 0.8) : accent;
                continue;
            }
            if (value is not SolidColorBrush brush) continue;
            var color = key.StartsWith("TextOnAccent") ? onAccent : keep ? brush.Color : accent;
            if (brush.IsFrozen) dict[key] = new SolidColorBrush(color) { Opacity = brush.Opacity };
            else brush.Color = color;
        }
    }

    /// <summary>Si se animan las transiciones: según la opción y, en modo «System», el ajuste de Windows.</summary>
    /// <summary>Color del texto sobre el acento: oscuro sobre acentos claros, blanco sobre oscuros.</summary>
    public static Color OnAccent(Color accent) => Luminance(accent) > 0.45 ? Color.FromRgb(0x0B, 0x0D, 0x10) : Colors.White;

    public static bool AnimationsOn(Appearance look) => look.Animations switch
    {
        "Always" => true,
        "Never" => false,
        _ => SystemParameters.ClientAreaAnimation,
    };

    /// <summary>Barra de título oscura o clara según el tema, con el color de la barra lateral.</summary>
    public static void ApplyTitleBar(Window window, Appearance look)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return; // aún sin crear: se aplica en SourceInitialized
        var dark = IsDark(look);
        var useDark = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        var c = AppIcon.Parse(dark ? "#13161B" : "#ECEEF1");
        var colorRef = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(hwnd, 35, ref colorRef, sizeof(int)); // DWMWA_CAPTION_COLOR (Windows 11)
    }

    private static bool WindowsUsesLightTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    private static Color Shade(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    private static SolidColorBrush Brush(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }
}
