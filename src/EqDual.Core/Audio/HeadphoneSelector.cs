using EqDual.Core.Settings;

namespace EqDual.Core.Audio;

/// <summary>Audífono detectado y los dispositivos de Windows que le corresponden.</summary>
public sealed record HeadphoneMatch(HeadphoneProfile Profile, AudioDevice Output, AudioDevice? Microphone);

public static class HeadphoneSelector
{
    /// <summary>
    /// Devuelve el audífono activo: el elegido por el usuario si está conectado; si no, el primero configurado
    /// (en orden de prioridad) que tenga una salida conectada, o <c>null</c> si no hay ninguno.
    /// </summary>
    /// <param name="preferred">Nombre del audífono elegido a mano, o <c>null</c> para usar la prioridad.</param>
    public static HeadphoneMatch? Select(
        IReadOnlyList<AudioDevice> devices, IReadOnlyList<HeadphoneProfile> profiles, IReadOnlyList<string> excludePatterns,
        string? preferred = null)
    {
        var connected = SelectAll(devices, profiles, excludePatterns);
        return connected.FirstOrDefault(m => m.Profile.Name == preferred) ?? connected.FirstOrDefault();
    }

    /// <summary>Todos los audífonos configurados que tienen una salida conectada, en orden de prioridad.</summary>
    public static IReadOnlyList<HeadphoneMatch> SelectAll(
        IReadOnlyList<AudioDevice> devices, IReadOnlyList<HeadphoneProfile> profiles, IReadOnlyList<string> excludePatterns)
    {
        var result = new List<HeadphoneMatch>();
        foreach (var profile in profiles)
        {
            var output = Find(devices, DeviceFlow.Playback, profile.DevicePattern, excludePatterns);
            if (output is null) continue;
            var mic = Find(devices, DeviceFlow.Recording, profile.DevicePattern, excludePatterns);
            result.Add(new HeadphoneMatch(profile, output, mic));
        }
        return result;
    }

    /// <summary>
    /// Primera salida o micrófono que coincide. Lo de manos libres de un Bluetooth (BTHHFENUM) empeora el sonido: esa
    /// salida solo se usa si no hay otra, y ese micrófono nunca se pone como predeterminado (al abrirlo, Windows pasa
    /// el audífono a calidad de llamada).
    /// </summary>
    private static AudioDevice? Find(
        IReadOnlyList<AudioDevice> devices, DeviceFlow flow, string pattern, IReadOnlyList<string> excludePatterns) =>
        devices.Where(d =>
                d.Flow == flow
                && Contains(d.Name, pattern)
                && !excludePatterns.Any(x => Contains(d.Name, x))
                && !(flow == DeviceFlow.Recording && IsHandsFree(d)))
            .OrderBy(d => IsHandsFree(d) ? 1 : 0)
            .FirstOrDefault();

    private static bool IsHandsFree(AudioDevice d) => d.Enumerator.Equals("BTHHFENUM", StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string text, string pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
}
