using EqDual.Core.Audio;
using EqDual.Core.Settings;

namespace EqDual.Core.Notices;

/// <summary>Aparato nuevo: la salida a ofrecer y todas las salidas nuevas de ese aparato (para no volver a avisar).</summary>
public sealed record NewOutput(AudioDevice Device, IReadOnlyList<string> OutputIds);

/// <summary>Aviso de audífono nuevo: una salida que EqDual no conoce acaba de conectarse.</summary>
/// <param name="OutputIds">Todas las salidas nuevas de ese aparato («No es un audífono» las silencia a todas).</param>
public sealed record HeadphoneNotice(AudioDevice Device, IReadOnlyList<string> OutputIds)
{
    public bool IsBluetooth => Device.Enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lo que se guarda para no volver a avisar: el aparato entero si se conoce, y sus salidas.</summary>
    public IEnumerable<string> DismissKeys =>
        (string.IsNullOrEmpty(Device.ContainerId) ? [] : new[] { NewHeadphoneDetector.ContainerKey(Device.ContainerId) })
            .Concat(OutputIds).Append(Device.Id);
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

    /// <summary>Clave de un aparato entero en la lista de descartados (además de ids de salidas sueltas).</summary>
    public static string ContainerKey(string containerId) => $"container:{containerId}";

    /// <summary>Si la salida está descartada, por sí misma o por ser de un aparato descartado.</summary>
    public static bool IsDismissed(AudioDevice d, IReadOnlyList<string> dismissed) =>
        dismissed.Contains(d.Id, StringComparer.OrdinalIgnoreCase)
        || (!string.IsNullOrEmpty(d.ContainerId) && dismissed.Contains(ContainerKey(d.ContainerId), StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<NewOutput> Find(
        IReadOnlySet<string> previouslyActive, IReadOnlyList<AudioDevice> devices,
        IReadOnlyList<HeadphoneProfile> profiles, IReadOnlyList<string> excludePatterns, IReadOnlyList<string> dismissed) =>
        devices.Where(d =>
                d.Flow == DeviceFlow.Playback
                && !previouslyActive.Contains(d.Id)
                && External.Any(e => d.Enumerator.Equals(e, StringComparison.OrdinalIgnoreCase))
                && d.FormFactor != FormFactor.DigitalAudioDisplay
                && !IsDismissed(d, dismissed)
                && !profiles.Any(p => Contains(d.Name, p.DevicePattern))
                && !excludePatterns.Any(x => Contains(d.Name, x)))
            // Un mismo aparato puede traer varias salidas (Altavoces y Auriculares del mismo DAC): un aviso por
            // aparato físico (no por nombre: dos dongles «USB Audio Device» son dos avisos), con la de audífonos si la tiene
            .GroupBy(d => string.IsNullOrEmpty(d.ContainerId) ? d.Id : d.ContainerId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NewOutput(
                g.OrderBy(d => d.FormFactor is FormFactor.Headphones or FormFactor.Headset ? 0 : 1).First(),
                g.Select(d => d.Id).ToList()))
            .ToList();

    private static bool Contains(string text, string pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
}
