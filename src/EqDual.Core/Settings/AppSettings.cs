namespace EqDual.Core.Settings;

/// <summary>Un audífono configurado: cómo reconocerlo y qué corrección de EQ aplicarle.</summary>
/// <param name="Name">Nombre visible, por ejemplo "Truthear Gate".</param>
/// <param name="DevicePattern">Texto que contiene el nombre del dispositivo en Windows (sin distinguir mayúsculas).
/// Es el mismo criterio que usa la línea <c>Device:</c> de Equalizer APO.</param>
/// <param name="CorrectionPreset">Archivo de corrección dentro de <c>eqdual\correction\</c>.</param>
public sealed record HeadphoneProfile(string Name, string DevicePattern, string CorrectionPreset);

public sealed class AppSettings
{
    /// <summary>Orden de prioridad: si hay varios conectados, gana el primero.</summary>
    public List<HeadphoneProfile> Headphones { get; set; } =
    [
        new("Truthear Gate", "UGREEN", "TruthearGate.txt"),
        new("Arctis Nova 5", "Arctis Nova 5", "ArctisNova5.txt"),
    ];

    /// <summary>Dispositivos que se ignoran aunque coincidan con un patrón (por ejemplo el canal "Chat" de un dongle).</summary>
    public List<string> ExcludePatterns { get; set; } = ["Chat"];

    /// <summary>Si se cambian la salida y el micrófono predeterminados de Windows al detectar un audífono.</summary>
    public bool SwitchDefaultDevices { get; set; } = true;

    /// <summary>Reglas por app: ejecutable → preset de uso (por ejemplo <c>"cs2.exe": "Pasos"</c>).</summary>
    public Dictionary<string, string> AppRules { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nombre visible de las apps con regla (<c>"msedge.exe": "Microsoft Edge"</c>), solo para mostrar.</summary>
    public Dictionary<string, string> AppNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Preset para las apps sin regla.</summary>
    public string DefaultUsePreset { get; set; } = "Plano";

    /// <summary>Si las apps sin regla mantienen el preset anterior en lugar de volver al de defecto.</summary>
    public bool KeepLastWhenNoRule { get; set; }

    /// <summary>
    /// Procesos que no cambian el preset al pasar a primer plano: escritorio, barra de tareas,
    /// menú Inicio, búsqueda, la propia app... (así abrir la bandeja no cambia la EQ).
    /// </summary>
    public List<string> IgnoredProcesses { get; set; } =
    [
        "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
        "SearchApp.exe", "LockApp.exe", "ShellHost.exe", "EqDual.exe",
    ];

    /// <summary>Carpeta que gestiona la app dentro de la configuración de Equalizer APO.</summary>
    public string ApoEqDualDirectory { get; set; } = @"C:\Program Files\EqualizerAPO\config\eqdual";
}
