using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using EqDual.Core.Apo;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// Preparar Equalizer APO para EqDual. La carpeta <c>config</c> de APO está en Archivos de programa: hace falta
/// administrador una sola vez. Se relanza el propio exe elevado con <c>--prepare-apo</c>, que hace solo eso.
/// </summary>
internal static class ApoSetup
{
    private const int ErrorCancelled = 1223; // el usuario dijo «No» al aviso de Windows

    /// <summary>Pide permiso y prepara. Devuelve un error para mostrar, o <c>null</c> si quedó listo.</summary>
    public static async Task<string?> PrepareAsync(ApoCheck check)
    {
        if (check.ConfigDirectory is null) return "Equalizer APO no está instalado.";
        // El SID del usuario actual: la copia elevada puede correr con otra cuenta de administrador
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null) return "No se pudo identificar al usuario de Windows.";
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = $"--prepare-apo \"{check.ConfigDirectory.TrimEnd('\\')}\" {sid}",
        };
        try
        {
            using var process = Process.Start(info);
            if (process is null) return "No se pudo abrir el paso con permiso de administrador.";
            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? null : "No se pudo preparar la carpeta. El detalle quedó en el registro de EqDual.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return "Hace falta aceptar el aviso de Windows para continuar.";
        }
        catch (Win32Exception ex)
        {
            Log.Error($"No se pudo lanzar la preparación de Equalizer APO: {ex.Message}");
            return $"No se pudo abrir el paso con permiso de administrador: {ex.Message}";
        }
    }

    /// <summary>Lo que hace la copia elevada. Devuelve el código de salida (0 = bien).</summary>
    public static int RunElevatedPart(string configDirectory, string sid)
    {
        try
        {
            ApoInstallation.Prepare(configDirectory, new SecurityIdentifier(sid));
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo preparar Equalizer APO en {configDirectory}: {ex}");
            return 1;
        }
    }
}
