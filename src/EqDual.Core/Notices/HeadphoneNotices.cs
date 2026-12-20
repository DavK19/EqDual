using EqDual.Core.Audio;
using EqDual.Core.Settings;

namespace EqDual.Core.Notices;

/// <summary>Aviso de audífono nuevo: una salida que EqDual no conoce acaba de conectarse.</summary>
public sealed record HeadphoneNotice(AudioDevice Device)
{
    public bool IsBluetooth => Device.Enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Decide qué salidas recién conectadas merecen el aviso. Medido en equipos reales: los audífonos USB (CM720, dongle
/// Arctis) se informan como «audífonos» por USB, las pantallas como audio de pantalla por HDAUDIO y lo virtual
/// (Sonar, Steam) por ROOT. Se avisa por salidas externas (USB o Bluetooth estéreo) que no sean pantallas: así un DAC
/// USB que se informa como «parlantes» también avisa, y se ignora la salida de manos libres del Bluetooth (peor sonido).
/// </summary>
public static class NewHeadphoneDetector
{
    private static readonly string[] External = ["USB", "BTHENUM", "BTHLEDEVICE", "BTHLE"];

    public static IReadOnlyList<AudioDevice> Find(
        IReadOnlySet<string> previouslyActive, IReadOnlyList<AudioDevice> devices,
        IReadOnlyList<HeadphoneProfile> profiles, IReadOnlyList<string> excludePatterns, IReadOnlyList<string> dismissed) =>
        devices.Where(d =>
                d.Flow == DeviceFlow.Playback
                && !previouslyActive.Contains(d.Id)
                && External.Any(e => d.Enumerator.Equals(e, StringComparison.OrdinalIgnoreCase))
                && d.FormFactor != FormFactor.DigitalAudioDisplay
                && !dismissed.Contains(d.Id, StringComparer.OrdinalIgnoreCase)
                && !profiles.Any(p => Contains(d.Name, p.DevicePattern))
                && !excludePatterns.Any(x => Contains(d.Name, x)))
            // Un mismo aparato puede traer varias salidas (Altavoces y Auriculares del mismo DAC): un aviso por
            // aparato, con la salida de audífonos si la tiene
            .GroupBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(d => d.FormFactor is FormFactor.Headphones or FormFactor.Headset ? 0 : 1).First())
            .ToList();

    private static bool Contains(string text, string pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
}
