using EqDual.Core.Presets;

namespace EqDual.Core.Tests;

public class PresetTests
{
    [Theory]
    [InlineData("un realce de +6 dB necesita -6 dB",
        "Filter: ON PK Fc 1000 Hz Gain 6.0 dB Q 1.0", -6.0)]
    [InlineData("dos realces en la misma frecuencia se suman",
        "Filter: ON PK Fc 1000 Hz Gain 3.0 dB Q 1.0\nFilter: ON PK Fc 1000 Hz Gain 3.0 dB Q 1.0", -6.0)]
    [InlineData("el preamp propio del preset cuenta",
        "Preamp: -2.0 dB\nFilter: ON PK Fc 1000 Hz Gain 6.0 dB Q 1.0", -4.0)]
    [InlineData("un shelf de graves de +3 dB llega a +3 dB",
        "Filter: ON LSC Fc 105 Hz Gain 3.0 dB Q 0.71", -3.0)]
    [InlineData("solo recortes: no hace falta compensar",
        "Filter: ON LSC Fc 120 Hz Gain -4.0 dB Q 0.71\nFilter: ON PK Fc 3000 Hz Gain -2.0 dB Q 1.0", 0.0)]
    [InlineData("preset vacío (Plano)", "# sin filtros", 0.0)]
    [InlineData("signo + explícito", "Preamp: +1.0 dB\nFilter: ON PK Fc 1000 Hz Gain +5.0 dB Q 1.0", -6.0)]
    [InlineData("shelf con pendiente al estilo APO (LS 12dB)", "Filter: ON LS 12dB Fc 100 Hz Gain 4.0 dB", -4.0)]
    [InlineData("una línea con error de tipeo se ignora sin romper nada",
        "Filter: ON PK Fc 2500 Hz Gain 3..0 dB Q 1\nFilter: ON PK Fc 1000 Hz Gain 2.0 dB Q 1.0", -2.0)]
    public void Compensacion_de_preamp(string caso, string preset, double expected)
    {
        var peak = ParametricPreset.Parse(preset).PeakGainDb();
        Assert.True(expected == PresetLibrary.PreampCompensation(peak), $"{caso}: pico {peak:0.000} dB");
    }

    [Fact]
    public void Lee_el_formato_de_AutoEq()
    {
        // Primeras líneas reales de TruthearGate.txt (con CRLF, como lo guarda Windows)
        var preset = ParametricPreset.Parse(
            "Preamp: -4.9 dB\r\n" +
            "Filter 1: ON LSC Fc 105 Hz Gain 0.1 dB Q 0.70\r\n" +
            "Filter 2: ON PK Fc 9538 Hz Gain 4.7 dB Q 0.99\r\n" +
            "Filter 6: ON HSC Fc 10000 Hz Gain -2.1 dB Q 0.70\r\n");

        Assert.Equal(-4.9, preset.PreampDb);
        Assert.Equal(
        [
            new ParametricFilter(FilterType.LowShelf, 105, 0.1, 0.70),
            new ParametricFilter(FilterType.Peak, 9538, 4.7, 0.99),
            new ParametricFilter(FilterType.HighShelf, 10000, -2.1, 0.70),
        ], preset.Filters);
    }

    [Fact]
    public void Guardar_desde_el_editor_conserva_todo_y_una_banda_apagada_no_suena()
    {
        var original = ParametricPreset.Parse(
            "# Juegos competitivos\n" +
            "Filter: ON LSC Fc 120 Hz Gain -4.0 dB Q 0.71\n" +
            "Filter: OFF PK Fc 2500 Hz Gain 6.0 dB Q 1.00\n");

        var reread = ParametricPreset.Parse(original.Format());

        Assert.Equal(original.Filters, reread.Filters);
        Assert.Equal(["Juegos competitivos"], reread.Comments);
        Assert.False(reread.Filters[1].Enabled);
        // El +6 dB apagado no cuenta: solo recortes, sin compensación
        Assert.Equal(0, PresetLibrary.PreampCompensation(reread.PeakGainDb()));
        // Lo que el editor no sabe escribir se detecta (y ese archivo no se edita, para no perderlo)
        Assert.Empty(reread.Other);
        Assert.Equal(["GraphicEQ: 20 -3.1; 40 -2.0"], ParametricPreset.Parse("# AutoEq\nGraphicEQ: 20 -3.1; 40 -2.0\n").Other);
    }
}
