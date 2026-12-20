using EqDual.Core.Presets;

namespace EqDual.Core.Tests;

public class AutoEqTests
{
    // Líneas reales de results/INDEX.md (una con paréntesis en la ruta y otra sin banco de medición)
    private const string Index = """
        # Index
        This is a list of all equalization profiles.

        - [1MORE Aero (ANC Off)](./HypetheSonics/GRAS%20RA0045%20in-ear/1MORE%20Aero%20(ANC%20Off)) by HypetheSonics on GRAS RA0045
        - [SteelSeries Arctis Nova 5](./Rtings/Bruel%20&%20Kjaer%205128%20over-ear/SteelSeries%20Arctis%20Nova%205) by Rtings on Bruel & Kjaer 5128
        - [Truthear Gate](./Super%20Review/in-ear/Truthear%20Gate) by Super Review
        - [Truthear Gate](./oratory1990/in-ear/Truthear%20Gate) by oratory1990
        - [Truthear Gate 2](./crinacle/711%20in-ear/Truthear%20Gate%202) by crinacle on 711
        """;

    [Fact]
    public void Lee_el_indice_y_arma_la_url_del_parametrico()
    {
        var entries = AutoEqIndex.Parse(Index);

        Assert.Equal(5, entries.Count);
        Assert.Equal(new AutoEqEntry("1MORE Aero (ANC Off)", "HypetheSonics", "GRAS RA0045",
            "HypetheSonics/GRAS RA0045 in-ear/1MORE Aero (ANC Off)"), entries[0]);
        Assert.Null(entries[2].Rig);
        Assert.Equal("crinacle · 711", entries[4].SourceLabel);
        Assert.Equal(
            "https://raw.githubusercontent.com/jaakkopasanen/AutoEq/master/results/oratory1990/in-ear/Truthear%20Gate/Truthear%20Gate%20ParametricEQ.txt",
            AutoEqIndex.ParametricUrl(entries[3]));
    }

    [Theory]
    [InlineData("truthear gate", "Truthear Gate/oratory1990, Truthear Gate/Super Review, Truthear Gate 2/crinacle")]
    [InlineData("  GATE   truthear ", "Truthear Gate/oratory1990, Truthear Gate/Super Review, Truthear Gate 2/crinacle")]
    [InlineData("árctis nova", "SteelSeries Arctis Nova 5/Rtings")]
    [InlineData("anc off", "1MORE Aero (ANC Off)/HypetheSonics")]
    [InlineData("sennheiser", "")]
    public void Busca_por_palabras_y_ordena_por_coincidencia_y_fuente(string query, string expected)
    {
        var found = AutoEqIndex.Search(AutoEqIndex.Parse(Index), query);
        Assert.Equal(expected, string.Join(", ", found.Select(e => $"{e.Name}/{e.Source}")));
    }
}
