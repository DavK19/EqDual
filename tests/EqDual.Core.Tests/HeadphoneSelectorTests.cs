using EqDual.Core.Audio;
using EqDual.Core.Settings;

namespace EqDual.Core.Tests;

public class HeadphoneSelectorTests
{
    private static readonly HeadphoneProfile[] Profiles =
    [
        new("Truthear Gate", "UGREEN", "TruthearGate.txt"),
        new("Arctis Nova 5", "Arctis Nova 5", "ArctisNova5.txt"),
        new("WH-1000XM5", "WH-1000XM5", "WH-1000XM5.txt"),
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
    [InlineData("Bluetooth: salida estéreo antes que manos libres, y sin el micrófono de manos libres",
        new[] { "H:Auriculares con micrófono (WH-1000XM5 Hands-Free)", "P:Auriculares (WH-1000XM5)", "M:Micrófono (WH-1000XM5 Hands-Free)" }, null,
        "WH-1000XM5", "Auriculares (WH-1000XM5)", null)]
    [InlineData("un micrófono solo no cuenta como audífono", new[] { "R:Micrófono (UGREEN CM720 USB Audio)", "P:2 - XG27AQDMGR" }, null,
        null, null, null)]
    public void Select(string caso, string[] devices, string? preferred, string? expectedProfile, string? expectedOutput, string? expectedMic)
    {
        // "H:" y "M:" son la salida y el micrófono de manos libres de un Bluetooth (BTHHFENUM)
        var list = devices.Select((d, i) => new AudioDevice(
            $"id{i}", d[2..], d[0] is 'P' or 'H' ? DeviceFlow.Playback : DeviceFlow.Recording)
        {
            Enumerator = d[0] is 'H' or 'M' ? "BTHHFENUM" : "",
        }).ToList();

        var match = HeadphoneSelector.Select(list, Profiles, ["Chat"], preferred);

        Assert.True(expectedProfile == match?.Profile.Name, caso);
        Assert.Equal(expectedOutput, match?.Output.Name);
        Assert.Equal(expectedMic, match?.Microphone?.Name);
    }

    [Theory]
    [InlineData("nombre genérico: el micrófono del mismo aparato", null, "Micrófono (USB Audio Device)")]
    [InlineData("elegido a mano: ese, aunque sea de otro aparato", "y", "Micrófono (Yeti)")]
    public void Microfono(string caso, string? micPattern, string expectedMic)
    {
        // Salida reconocida por su nombre completo (genérico): ningún micrófono contiene ese texto
        AudioDevice Device(string id, string name, DeviceFlow flow, string container) => new(id, name, flow) { ContainerId = container };
        var devices = new[]
        {
            Device("o", "Auriculares (USB Audio Device)", DeviceFlow.Playback, "dongle"),
            Device("w", "Micrófono (USB Audio Device)", DeviceFlow.Recording, "webcam"),
            Device("m", "Micrófono (USB Audio Device)", DeviceFlow.Recording, "dongle"),
            Device("y", "Micrófono (Yeti)", DeviceFlow.Recording, "yeti"),
        };
        var profile = new HeadphoneProfile("Dongle", "Auriculares (USB Audio Device)", "Dongle.txt", micPattern);

        var match = HeadphoneSelector.Select(devices, [profile], []);

        Assert.True(expectedMic == match?.Microphone?.Name, caso);
        if (micPattern is null) Assert.Equal("m", match!.Microphone!.Id); // el del dongle, no el de la webcam (mismo nombre)
    }
}
