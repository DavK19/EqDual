using EqDual.Core.Audio;
using EqDual.Core.Notices;
using EqDual.Core.Settings;

namespace EqDual.Core.Tests;

public class NewHeadphoneTests
{
    private static readonly HeadphoneProfile[] Profiles = [new("Truthear Gate", "UGREEN", "TruthearGate.txt")];

    // Tipos y conexiones medidos en este PC; el Bluetooth según lo que informa Windows (estéreo y manos libres)
    [Theory]
    [InlineData("DAC USB nuevo que se informa como parlantes", "Altavoces (Moondrop Dawn Pro)", "USB", FormFactor.Speakers, false, true)]
    [InlineData("Bluetooth estéreo", "Auriculares (WH-1000XM5)", "BTHENUM", FormFactor.Headphones, false, true)]
    [InlineData("Bluetooth manos libres: se ignora", "Auriculares con micrófono (WH-1000XM5 Hands-Free)", "BTHHFENUM", FormFactor.Headset, false, false)]
    [InlineData("pantalla por USB-C: no es un audífono", "LG ULTRAGEAR", "USB", FormFactor.DigitalAudioDisplay, false, false)]
    [InlineData("virtual (Sonar): no", "SteelSeries Sonar - Gaming", "ROOT", FormFactor.Headphones, false, false)]
    [InlineData("ya configurado", "Auriculares (UGREEN CM720 USB Audio)", "USB", FormFactor.Headphones, false, false)]
    [InlineData("ya estaba conectado", "Auriculares (Moondrop Dawn Pro)", "USB", FormFactor.Headphones, true, false)]
    [InlineData("canal excluido (Chat)", "Arctis Nova 5 Chat", "USB", FormFactor.Headphones, false, false)]
    public void Find(string caso, string name, string enumerator, FormFactor form, bool wasActive, bool expected)
    {
        var device = new AudioDevice("id", name, DeviceFlow.Playback) { Enumerator = enumerator, FormFactor = form };
        var previous = wasActive ? new HashSet<string> { "id" } : [];

        var found = NewHeadphoneDetector.Find(previous, [device], Profiles, ["Chat"], []);

        Assert.True(expected == (found.Count == 1), caso);
    }
}
