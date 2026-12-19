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
        ], new UsePreset("Pasos", -3.5));

        // Solo las líneas que interpreta APO, en orden
        var directives = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToArray();

        Assert.Equal(
        [
            "Device: UGREEN",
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
}
