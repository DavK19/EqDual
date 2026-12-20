using System.Security.AccessControl;
using System.Security.Principal;
using EqDual.Core.Util;
using Microsoft.Win32;

namespace EqDual.Core.Apo;

public enum ApoStatus
{
    /// <summary>Equalizer APO no está instalado.</summary>
    NotInstalled,
    /// <summary>Instalado, pero falta la carpeta de EqDual, el permiso de escritura o la línea en <c>config.txt</c>.</summary>
    NotPrepared,
    /// <summary>Todo listo: EqDual puede escribir y APO lee lo que escribe.</summary>
    Ready,
}

/// <param name="ConfigDirectory">Carpeta <c>config</c> de Equalizer APO (o <c>null</c> si no está instalado).</param>
/// <param name="Problem">Qué falta, para mostrarlo (o <c>null</c> si está listo).</param>
public sealed record ApoCheck(ApoStatus Status, string? InstallDirectory, string? ConfigDirectory, string? Problem)
{
    /// <summary>Carpeta que gestiona EqDual dentro de la config de APO.</summary>
    public string? EqDualDirectory => ConfigDirectory is null ? null : Path.Combine(ConfigDirectory, "eqdual");

    /// <summary>Programa de APO para elegir en qué salidas se instala (<c>DeviceSelector.exe</c>, antes <c>Configurator.exe</c>).</summary>
    public string? DeviceSelectorPath
    {
        get
        {
            if (InstallDirectory is null) return null;
            foreach (var name in new[] { "DeviceSelector.exe", "Configurator.exe" })
            {
                var path = Path.Combine(InstallDirectory, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }
    }
}

/// <summary>
/// Detecta Equalizer APO y prepara su configuración para EqDual: carpeta <c>config\eqdual</c> con permiso de
/// escritura para el usuario y <c>config.txt</c> reducido a <c>Include: eqdual\active.txt</c>.
/// </summary>
public static class ApoInstallation
{
    public const string IncludeLine = @"Include: eqdual\active.txt";

    // CLSID con que Equalizer APO se registra en cada salida donde está instalado
    private const string ApoClsid = "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";
    private const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";

    private static readonly string ManagedConfig =
        "# Equalizer APO - gestionado por EqDual\r\n" +
        "# La configuracion real la genera la app en eqdual\\active.txt\r\n" +
        "# (la configuracion anterior quedo copiada como config.txt.antes-de-eqdual*)\r\n" +
        IncludeLine + "\r\n";

    /// <summary>Estado de Equalizer APO en este PC.</summary>
    public static ApoCheck Check()
    {
        string? install = null, config = null;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\EqualizerAPO");
            install = key?.GetValue("InstallPath") as string;
            config = key?.GetValue("ConfigPath") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo leer el registro de Equalizer APO: {ex.Message}");
        }
        if (string.IsNullOrWhiteSpace(install) || !File.Exists(Path.Combine(install, "EqualizerAPO.dll")))
            return new ApoCheck(ApoStatus.NotInstalled, null, null, "Equalizer APO no está instalado.");
        if (string.IsNullOrWhiteSpace(config)) config = Path.Combine(install, "config");

        var eqdual = Path.Combine(config, "eqdual");
        string? problem = null;
        if (!CanWrite(eqdual)) problem = "EqDual todavía no puede escribir en la configuración de Equalizer APO.";
        else if (!IncludesEqDual(ReadOrEmpty(Path.Combine(config, "config.txt"))))
            problem = "La configuración de Equalizer APO no carga la de EqDual.";
        return new ApoCheck(problem is null ? ApoStatus.Ready : ApoStatus.NotPrepared, install, config, problem);
    }

    /// <summary>Si <c>config.txt</c> tiene la línea que carga lo que escribe EqDual (activa, no comentada).</summary>
    public static bool IncludesEqDual(string configText) =>
        configText.Split('\n').Select(l => l.Trim().TrimStart('\uFEFF'))
            .Any(l => NormalizeSpaces(l).Equals(IncludeLine, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeSpaces(string line)
    {
        var colon = line.IndexOf(':');
        return colon < 0 ? line : $"{line[..colon].Trim()}: {line[(colon + 1)..].Trim().Replace('/', '\\')}";
    }

    /// <summary>
    /// Si Equalizer APO está instalado en una salida (por su id de Windows; uno sin GUID cuenta como instalado). Sin instalar en la salida,
    /// la corrección no se aplica aunque EqDual escriba bien la configuración.
    /// </summary>
    public static bool IsInstalledOnDevice(string deviceId) =>
        ApoConfigBuilder.EndpointGuid(deviceId) is not { } guid || IsInstalledOn(guid);

    private static bool IsInstalledOn(string endpointGuid)
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey($@"{RenderKey}\{endpointGuid}\FxProperties");
            if (key is null) return false;
            return key.GetValueNames().Any(name => key.GetValue(name) switch
            {
                string s => s.Contains(ApoClsid, StringComparison.OrdinalIgnoreCase),
                string[] list => list.Any(s => s.Contains(ApoClsid, StringComparison.OrdinalIgnoreCase)),
                _ => false,
            });
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return true; // sin poder leerlo no se avisa de algo que quizás está bien
        }
    }

    /// <summary>
    /// Prepara la configuración (necesita administrador): crea <c>eqdual</c>, da permiso de modificación al usuario
    /// y deja <c>config.txt</c> cargando solo lo de EqDual (el anterior se guarda una vez como copia).
    /// </summary>
    public static void Prepare(string configDirectory, SecurityIdentifier user)
    {
        var eqdual = new DirectoryInfo(Path.Combine(configDirectory, "eqdual"));
        eqdual.Create();
        var acl = eqdual.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        eqdual.SetAccessControl(acl);
        Log.Info($"Permiso de escritura en {eqdual.FullName} para {user.Value}");

        var config = Path.Combine(configDirectory, "config.txt");
        string? backup = null;
        if (File.Exists(config))
        {
            // Sin atrapar errores: si no se puede leer, no se sobrescribe (se perdería sin copia)
            var current = File.ReadAllText(config);
            if (IncludesEqDual(current)) return;
            backup = config + ".antes-de-eqdual";
            // Ya hay una copia de otra vez: si la actual es distinta, se guarda aparte (nunca se pisa una copia)
            if (File.Exists(backup) && File.ReadAllText(backup) != current) backup = $"{backup}-{DateTime.Now:yyyyMMdd-HHmmss}";
            if (!File.Exists(backup)) File.Copy(config, backup);
        }
        AtomicFile.WriteAllText(config, ManagedConfig);
        Log.Info($"config.txt de Equalizer APO apunta a EqDual (copia anterior: {backup ?? "no había"})");
    }

    private static string ReadOrEmpty(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>Si se puede crear un archivo en la carpeta (que debe existir).</summary>
    private static bool CanWrite(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        var probe = Path.Combine(directory, $".eqdual-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
