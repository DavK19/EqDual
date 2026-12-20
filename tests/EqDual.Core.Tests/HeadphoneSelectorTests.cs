using EqDual.Core.Audio;
using EqDual.Core.Settings;

namespace EqDual.Core.Tests;

public class HeadphoneSelectorTests
{
    private static readonly HeadphoneProfile[] Profiles =
    [
        new("Truthear Gate", "UGREEN", "TruthearGate.txt"),
        new("Arctis Nova 5", "Arctis Nova 5", "ArctisNova5.txt"),
    ];

    // Dispositivos: "P:" salida, "R:" micrófono. Nombres reales de este PC.
    [Theory]
    [InlineData("solo IEMs", new[] { "P:Auriculares (UGREEN CM720 USB Audio)", "R:Micrófono (UGREEN CM720 USB Audio)" }, null,
        "Truthear Gate", "Auriculares (UGREEN CM720 USB Audio)", "Micrófono (UGREEN CM720 USB Audio)")]
    [InlineData("ambos conectados: gana el primero de la lista", new[] { "P:Headphones (SteelSeries Arctis Nova 5)", "P:Auriculares (UGREEN CM720 USB Audio)" }, null,
        "Truthear Gate", "Auriculares (UGREEN CM720 USB Audio)", null)]
    [InlineData("ambos conectados: gana el elegido a mano", new[] { "P:Headphones (SteelSeries Arctis Nova 5)", "P:Auriculares (UGREEN CM720 USB Audio)" }, "Arctis Nova 5",
        "Arctis Nova 5", "Headphones (SteelSeries Arctis Nova 5)", null)]
    [InlineData("el elegido no está conectado: vuelve la prioridad", new[] { "P:Auriculares (UGREEN CM720 USB Audio)" }, "Arctis Nova 5",
        "Truthear Gate", "Auriculares (UGREEN CM720 USB Audio)", null)]
    [InlineData("se ignora el canal Chat y sin mayúsculas", new[] { "P:Arctis Nova 5 Chat", "P:headphones (steelseries arctis nova 5)" }, null,
        "Arctis Nova 5", "headphones (steelseries arctis nova 5)", null)]
    [InlineData("un micrófono solo no cuenta como audífono", new[] { "R:Micrófono (UGREEN CM720 USB Audio)", "P:2 - XG27AQDMGR" }, null,
        null, null, null)]
    public void Select(string caso, string[] devices, string? preferred, string? expectedProfile, string? expectedOutput, string? expectedMic)
    {
        var list = devices.Select((d, i) => new AudioDevice(
            $"id{i}", d[2..], d.StartsWith("P:") ? DeviceFlow.Playback : DeviceFlow.Recording)).ToList();

        var match = HeadphoneSelector.Select(list, Profiles, ["Chat"], preferred);

        Assert.True(expectedProfile == match?.Profile.Name, caso);
        Assert.Equal(expectedOutput, match?.Output.Name);
        Assert.Equal(expectedMic, match?.Microphone?.Name);
    }
}
