using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace EqDual.Core.Presets;

public enum FilterType { Peak, LowShelf, HighShelf }

/// <summary>Filtro paramétrico tal como lo escribe Equalizer APO/AutoEq.</summary>
public sealed record ParametricFilter(FilterType Type, double FrequencyHz, double GainDb, double Q);

/// <summary>
/// Preset en formato de Equalizer APO (<c>Preamp:</c> + líneas <c>Filter: ON PK Fc ... Hz Gain ... dB Q ...</c>).
/// Sirve para calcular su respuesta en frecuencia y así compensar el preamp.
/// </summary>
public sealed partial class ParametricPreset
{
    private const double SampleRate = 48000;

    public double PreampDb { get; }
    public IReadOnlyList<ParametricFilter> Filters { get; }

    /// <summary>
    /// Líneas <c>Preamp:</c>/<c>Filter:</c> activas que no se pudieron interpretar (errores de tipeo o filtros
    /// no soportados): no cuentan para la compensación, así que conviene avisar de ellas.
    /// </summary>
    public IReadOnlyList<string> Unparsed { get; }

    private ParametricPreset(double preampDb, IReadOnlyList<ParametricFilter> filters, IReadOnlyList<string> unparsed)
    {
        PreampDb = preampDb;
        Filters = filters;
        Unparsed = unparsed;
    }

    public static ParametricPreset Parse(string text)
    {
        double preamp = 0;
        var filters = new List<ParametricFilter>();
        var unparsed = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var p = PreampRegex().Match(line);
            if (p.Success && TryNum(p.Groups[1].Value, out var db))
            {
                preamp += db;
                continue;
            }
            var f = FilterRegex().Match(line);
            if (!f.Success
                || !TryNum(f.Groups[2].Value, out var freq)
                || !TryNum(f.Groups[3].Value, out var gain)
                || freq <= 0)
            {
                if (IsActiveDirective(line)) unparsed.Add(line);
                continue;
            }
            var type = f.Groups[1].Value.ToUpperInvariant() switch
            {
                "LSC" or "LS" => FilterType.LowShelf,
                "HSC" or "HS" => FilterType.HighShelf,
                _ => FilterType.Peak,
            };
            // Sin Q (LS/HS clásicos) se asume pendiente de 12 dB/oct, Q ≈ 0.71
            var q = f.Groups[4].Success && TryNum(f.Groups[4].Value, out var parsedQ) && parsedQ > 0 ? parsedQ : 0.71;
            filters.Add(new ParametricFilter(type, freq, gain, q));
        }
        return new ParametricPreset(preamp, filters, unparsed);
    }

    /// <summary>
    /// Ganancia máxima (dB) de la respuesta completa entre 20 Hz y 20 kHz, incluido el preamp propio del preset.
    /// Si es positiva, el preset puede saturar y hay que bajar el preamp esa cantidad.
    /// </summary>
    public double PeakGainDb()
    {
        if (Filters.Count == 0) return PreampDb;
        var peak = double.NegativeInfinity;
        const int points = 400;
        for (var i = 0; i <= points; i++)
        {
            var freq = 20 * Math.Pow(1000, (double)i / points); // 20 Hz → 20 kHz en escala logarítmica
            var db = PreampDb + Filters.Sum(f => ResponseDb(f, freq));
            peak = Math.Max(peak, db);
        }
        return peak;
    }

    /// <summary>Respuesta (dB) de un biquad según el "Audio EQ Cookbook" de R. Bristow-Johnson.</summary>
    private static double ResponseDb(ParametricFilter f, double freq)
    {
        var a = Math.Pow(10, f.GainDb / 40);
        var w0 = 2 * Math.PI * f.FrequencyHz / SampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * f.Q);
        var sqrtA2Alpha = 2 * Math.Sqrt(a) * alpha;

        double b0, b1, b2, a0, a1, a2;
        switch (f.Type)
        {
            case FilterType.LowShelf:
                b0 = a * ((a + 1) - (a - 1) * cos + sqrtA2Alpha);
                b1 = 2 * a * ((a - 1) - (a + 1) * cos);
                b2 = a * ((a + 1) - (a - 1) * cos - sqrtA2Alpha);
                a0 = (a + 1) + (a - 1) * cos + sqrtA2Alpha;
                a1 = -2 * ((a - 1) + (a + 1) * cos);
                a2 = (a + 1) + (a - 1) * cos - sqrtA2Alpha;
                break;
            case FilterType.HighShelf:
                b0 = a * ((a + 1) + (a - 1) * cos + sqrtA2Alpha);
                b1 = -2 * a * ((a - 1) + (a + 1) * cos);
                b2 = a * ((a + 1) + (a - 1) * cos - sqrtA2Alpha);
                a0 = (a + 1) - (a - 1) * cos + sqrtA2Alpha;
                a1 = 2 * ((a - 1) - (a + 1) * cos);
                a2 = (a + 1) - (a - 1) * cos - sqrtA2Alpha;
                break;
            default:
                b0 = 1 + alpha * a;
                b1 = -2 * cos;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cos;
                a2 = 1 - alpha / a;
                break;
        }

        var w = 2 * Math.PI * freq / SampleRate;
        var z1 = Complex.FromPolarCoordinates(1, -w);
        var z2 = z1 * z1;
        var h = (b0 + b1 * z1 + b2 * z2) / (a0 + a1 * z1 + a2 * z2);
        return 20 * Math.Log10(h.Magnitude);
    }

    private static bool TryNum(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static bool IsActiveDirective(string line) =>
        line.StartsWith("Preamp", StringComparison.OrdinalIgnoreCase)
        || (line.StartsWith("Filter", StringComparison.OrdinalIgnoreCase)
            && line.Contains(" ON ", StringComparison.OrdinalIgnoreCase));

    // Signo opcional (+6 o -6) y valores como "1.2.3" se capturan aquí y se validan con TryNum
    [GeneratedRegex(@"^Preamp:\s*([+-]?[\d.]+)\s*dB", RegexOptions.IgnoreCase)]
    private static partial Regex PreampRegex();

    // La pendiente opcional cubre los shelves de APO escritos como "LS 12dB" o "LSC 6 dB"
    [GeneratedRegex(@"^Filter\s*\d*:\s*ON\s+(PK|PEQ|LSC|HSC|LS|HS)(?:\s+[\d.]+\s*dB)?\s+Fc\s+([\d.]+)\s*Hz\s+Gain\s+([+-]?[\d.]+)\s*dB(?:\s+Q\s+([\d.]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex FilterRegex();
}
