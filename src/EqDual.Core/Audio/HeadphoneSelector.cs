using EqDual.Core.Settings;

namespace EqDual.Core.Audio;

/// <summary>Audífono detectado y los dispositivos de Windows que le corresponden.</summary>
public sealed record HeadphoneMatch(HeadphoneProfile Profile, AudioDevice Output, AudioDevice? Microphone);

public static class HeadphoneSelector
{
    /// <summary>
    /// Devuelve el primer audífono configurado (en orden de prioridad) que tenga una salida conectada,
    /// o <c>null</c> si no hay ninguno.
    /// </summary>
    public static HeadphoneMatch? Select(
        IReadOnlyList<AudioDevice> devices, IReadOnlyList<HeadphoneProfile> profiles, IReadOnlyList<string> excludePatterns)
    {
        foreach (var profile in profiles)
        {
            var output = Find(devices, DeviceFlow.Playback, profile.DevicePattern, excludePatterns);
            if (output is null) continue;
            var mic = Find(devices, DeviceFlow.Recording, profile.DevicePattern, excludePatterns);
            return new HeadphoneMatch(profile, output, mic);
        }
        return null;
    }

    private static AudioDevice? Find(
        IReadOnlyList<AudioDevice> devices, DeviceFlow flow, string pattern, IReadOnlyList<string> excludePatterns) =>
        devices.FirstOrDefault(d =>
            d.Flow == flow
            && Contains(d.Name, pattern)
            && !excludePatterns.Any(x => Contains(d.Name, x)));

    private static bool Contains(string text, string pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
}
