using EqDual.Core.Apo;
using EqDual.Core.Settings;

namespace EqDual.Core.Tests;

public class ApoConfigBuilderTests
{
    [Fact]
    public void Cada_audifono_recibe_su_correccion_solo_en_su_dispositivo()
    {
        var text = ApoConfigBuilder.Build(
        [
            new("Truthear Gate", "UGREEN", "TruthearGate.txt"),
            new("Arctis Nova 5", "Arctis Nova 5", "ArctisNova5.txt"),
        ]);

        // Solo las líneas que interpreta APO, en orden
        var directives = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToArray();

        Assert.Equal(
        [
            "Device: UGREEN",
            @"Include: correction\TruthearGate.txt",
            "Device: Arctis Nova 5",
            @"Include: correction\ArctisNova5.txt",
            "Device: all",
        ], directives);
    }
}
