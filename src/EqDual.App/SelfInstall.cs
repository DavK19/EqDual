using System.Diagnostics;
using System.IO;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// El exe del release se descarga y se abre desde donde quede (Descargas, el escritorio). El arranque con Windows
/// y el paso de administrador usan la ruta del exe: si después se borra, EqDual deja de arrancar sin avisar. Por eso
/// el asistente ofrece copiarlo a una carpeta fija del usuario (la misma que usa scripts/publish.ps1).
/// </summary>
internal static class SelfInstall
{
    public const string AfterInstallArg = "--after-install";

    public static string InstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "EqDual");

    private static string CurrentPath => Environment.ProcessPath ?? "";

    /// <summary>Si conviene ofrecer instalarlo: no corre desde la carpeta fija ni desde una compilación de desarrollo.</summary>
    public static bool ShouldOffer =>
        !string.Equals(Path.GetDirectoryName(CurrentPath), InstallDirectory, StringComparison.OrdinalIgnoreCase)
        && !CurrentPath.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    /// <summary>Copia el exe a la carpeta fija y lo abre desde ahí. Devuelve un error, o <c>null</c> si hay que cerrar esta copia.</summary>
    public static string? CopyAndStart()
    {
        var target = Path.Combine(InstallDirectory, "EqDual.exe");
        try
        {
            Directory.CreateDirectory(InstallDirectory);
            File.Copy(CurrentPath, target, overwrite: true);
            Autostart.MoveTo(target);
            Process.Start(new ProcessStartInfo(target, AfterInstallArg) { UseShellExecute = false });
            Log.Info($"EqDual copiado a {target}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Error($"No se pudo instalar en {target}: {ex.Message}");
            return $"No se pudo copiar: {ex.Message}";
        }
    }
}
