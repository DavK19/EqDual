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
    /// Nota: <c>Device:</c> de APO coincide por subcadena y no admite exclusiones, a diferencia de
    /// <c>ExcludePatterns</c>. No importa en la práctica porque APO solo procesa los dispositivos en los
    /// que se instaló (las salidas de los audífonos); si se instalara en un canal excluido, también recibiría la EQ.
    /// </summary>
    public static string Build(IEnumerable<HeadphoneProfile> headphones, UsePreset? use = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Generado por EqDual - no editar a mano (se sobrescribe)");
        if (use is not null) sb.AppendLine($"# Preset de uso activo: {use.Name}");
        foreach (var h in headphones)
        {
            sb.AppendLine();
            sb.AppendLine($"# {h.Name}");
            sb.AppendLine($"Device: {h.DevicePattern}");
            sb.AppendLine($@"Include: correction\{h.CorrectionPreset}");
            if (use is null) continue;
            if (use.PreampCompensationDb < 0)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Preamp: {use.PreampCompensationDb:0.0} dB"));
            sb.AppendLine($@"Include: use\{use.Name}.txt");
        }
        sb.AppendLine();
        sb.AppendLine("Device: all");
        return sb.ToString();
    }
}
