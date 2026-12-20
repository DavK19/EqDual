using EqDual.Core.Apo;
using EqDual.Core.Presets;

namespace EqDual.Core.Tests;

public class ApoConfigBuilderTests
{
    [Fact]
    public void Cada_audifono_recibe_su_correccion_y_el_preset_de_uso_con_su_compensacion()
    {
        var text = ApoConfigBuilder.Build(
        [
            new("Truthear Gate", "UGREEN", "TruthearGate.txt"),
            new("Arctis Nova 5", "Arctis Nova 5", "ArctisNova5.txt"),
        ], new UsePreset("Pasos", -3.5),
            // Conectado: también por el GUID de su salida (APO no compara con el nombre completo de Windows)
            new Dictionary<string, string> { ["Truthear Gate"] = "{0.0.0.00000000}.{9b9fca0c-1617-5d57-8a96-4803d3f2d139}" });

        // Solo las líneas que interpreta APO, en orden
        var directives = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToArray();

        Assert.Equal(
        [
            "Device: UGREEN; {9b9fca0c-1617-5d57-8a96-4803d3f2d139}",
            @"Include: correction\TruthearGate.txt",
            "Preamp: -3.5 dB",
            @"Include: use\Pasos.txt",
            "Device: Arctis Nova 5",
            @"Include: correction\ArctisNova5.txt",
            "Preamp: -3.5 dB",
            @"Include: use\Pasos.txt",
            "Device: all",
        ], directives);
    }

    [Theory]
    [InlineData("el que escribe EqDual (con BOM)", "\uFEFF# Equalizer APO - gestionado por EqDual\r\nInclude: eqdual\\active.txt\r\n", true)]
    [InlineData("escrito a mano, con otros espacios y barra normal", "Preamp: -6 dB\nInclude:eqdual/active.txt", true)]
    [InlineData("el de recién instalado APO", "Preamp: -6 dB\nInclude: example.txt\nFilter 1: ON PK Fc 50 Hz Gain -9 dB Q 2", false)]
    [InlineData("comentado", "# Include: eqdual\\active.txt", false)]
    [InlineData("vacío", "", false)]
    public void Detecta_si_config_txt_carga_lo_de_EqDual(string caso, string config, bool expected) =>
        Assert.True(expected == ApoInstallation.IncludesEqDual(config), caso);
}
