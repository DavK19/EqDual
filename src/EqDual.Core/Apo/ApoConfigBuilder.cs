using System.Globalization;
using System.Text;
using EqDual.Core.Presets;
using EqDual.Core.Settings;

namespace EqDual.Core.Apo;

/// <summary>Genera el contenido de <c>eqdual\active.txt</c>, que incluye el <c>config.txt</c> de Equalizer APO.</summary>
public static class ApoConfigBuilder
{
    /// <summary>
    /// Dos capas por audífono: su corrección (siempre) y el preset de uso activo, con su compensación de preamp.
    /// El resto de dispositivos (monitores, parlantes) queda sin EQ. El <c>Device: all</c> final restablece
    /// el filtro de dispositivo para que lo que se añada después (por ejemplo en <c>config.txt</c>) no herede
    /// el último bloque.
    /// Si el audífono está conectado se agrega el GUID de su salida (<paramref name="outputIds"/>): APO compara cada
    /// patrón con el nombre del dispositivo, el de la conexión y el GUID, pero no con el nombre completo que muestra
    /// Windows («Auriculares (UGREEN CM720 USB Audio)»), así que un audífono reconocido por ese nombre (o elegido a
    /// mano en la pantalla Audífonos) solo recibe la EQ por el GUID.
    /// Nota: <c>Device:</c> de APO coincide por subcadena y no admite exclusiones, a diferencia de
    /// <c>ExcludePatterns</c>. No importa en la práctica porque APO solo procesa los dispositivos en los
    /// que se instaló (las salidas de los audífonos); si se instalara en un canal excluido, también recibiría la EQ.
    /// </summary>
    /// <param name="outputIds">Id de Windows de la salida de cada audífono conectado, por nombre del audífono.</param>
    /// <param name="correctionIncludes">Archivo a incluir en lugar de la corrección de un audífono (vista previa del editor).</param>
    public static string Build(IEnumerable<HeadphoneProfile> headphones, UsePreset? use = null,
        IReadOnlyDictionary<string, string>? outputIds = null, IReadOnlyDictionary<string, string>? correctionIncludes = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Generado por EqDual - no editar a mano (se sobrescribe)");
        if (use is not null) sb.AppendLine($"# Preset de uso activo: {use.Name}");
        foreach (var h in headphones)
        {
            sb.AppendLine();
            sb.AppendLine($"# {h.Name}");
            var guid = outputIds?.GetValueOrDefault(h.Name) is { } id ? EndpointGuid(id) : null;
            sb.AppendLine(guid is null ? $"Device: {h.DevicePattern}" : $"Device: {h.DevicePattern}; {guid}");
            sb.AppendLine($"Include: {correctionIncludes?.GetValueOrDefault(h.Name) ?? $@"correction\{h.CorrectionPreset}"}");
            if (use is null) continue;
            if (use.PreampCompensationDb < 0)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Preamp: {use.PreampCompensationDb:0.0} dB"));
            sb.AppendLine($"Include: {use.Include}");
        }
        sb.AppendLine();
        sb.AppendLine("Device: all");
        return sb.ToString();
    }

    /// <summary>GUID de una salida a partir de su id de Windows ("{0.0.0.00000000}.{guid}").</summary>
    private static string? EndpointGuid(string deviceId)
    {
        var dot = deviceId.LastIndexOf('.');
        var guid = dot >= 0 ? deviceId[(dot + 1)..] : deviceId;
        return guid.StartsWith('{') && guid.EndsWith('}') ? guid : null;
    }
}
