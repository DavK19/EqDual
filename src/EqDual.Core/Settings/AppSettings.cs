namespace EqDual.Core.Settings;

/// <summary>Un audífono configurado: cómo reconocerlo y qué corrección de EQ aplicarle.</summary>
/// <param name="Name">Nombre visible, por ejemplo "Truthear Gate".</param>
/// <param name="DevicePattern">Texto que contiene el nombre del dispositivo en Windows (sin distinguir mayúsculas).
/// Es el mismo criterio que usa la línea <c>Device:</c> de Equalizer APO.</param>
/// <param name="CorrectionPreset">Archivo de corrección dentro de <c>eqdual\correction\</c>.</param>
/// <summary>Audífono configurado.</summary>
/// <param name="Name">Nombre propio que se muestra (p. ej. «Truthear Gate»).</param>
/// <param name="DevicePattern">Texto que reconoce su salida en el nombre de Windows (p. ej. «UGREEN»).</param>
/// <param name="CorrectionPreset">Archivo de su EQ de corrección en <c>correction\</c>.</param>
/// <param name="MicrophonePattern">Micrófono elegido a mano (su id de Windows, o un texto de su nombre); <c>null</c> = el del mismo aparato.</param>
public sealed record HeadphoneProfile(string Name, string DevicePattern, string CorrectionPreset, string? MicrophonePattern = null);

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

    /// <summary>Procesos del lado "chat" del ChatMix; todo lo demás es el lado "juego".</summary>
    public List<string> ChatProcesses { get; set; } = ["Discord.exe"];

    /// <summary>Avisar del preset al abrir una app con regla o un juego nuevo.</summary>
    public bool PresetNotices { get; set; } = true;

    /// <summary>Esquina de los avisos: <c>BottomRight</c> o <c>BottomLeft</c>.</summary>
    public string NoticeCorner { get; set; } = "BottomRight";

    /// <summary>Apps de las que no se avisa («No avisar para este juego»).</summary>
    public List<string> MutedNotices { get; set; } = [];

    /// <summary>Avisar al conectar unos audífonos que EqDual no conoce.</summary>
    public bool HeadphoneNotices { get; set; } = true;

    /// <summary>Salidas marcadas con «No es un audífono» (id de Windows): no vuelven a avisar.</summary>
    public List<string> DismissedOutputs { get; set; } = [];

    /// <summary>Barra lateral de la ventana minimizada (solo iconos).</summary>
    public bool SidebarCollapsed { get; set; }

    /// <summary>Audífono elegido a mano cuando hay varios conectados. Se olvida al desconectarlo (vuelve la prioridad).</summary>
    public string? PreferredHeadphone { get; set; }

    /// <summary>Procesos del canal Media del mezclador (música, navegadores, video); el resto que no es chat es Juego.</summary>
    public List<string> MediaProcesses { get; set; } =
        ["Spotify.exe", "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vlc.exe", "Music.UI.exe"];

    /// <summary>Volumen de cada canal del mezclador (0–100): <c>Game</c>, <c>Chat</c> y <c>Media</c>.</summary>
    public Dictionary<string, int> ChannelVolumes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Valor del ChatMix (-100 = todo chat, 0 = equilibrado, +100 = todo juego); se recuerda entre reinicios.</summary>
    public int ChatMixValue { get; set; }

    /// <summary>Mostrar un indicador en pantalla al cambiar el ChatMix con atajos, la perilla o la rueda sobre el icono.</summary>
    public bool ShowChatMixOsd { get; set; } = true;

    /// <summary>Cuánto se mueve el ChatMix con cada paso de la rueda, la perilla o un atajo.</summary>
    public int ChatMixStep { get; set; } = 10;

    /// <summary>
    /// Atajos globales por acción. Formato: modificadores (Ctrl, Alt, Shift, Win) + tecla, por ejemplo
    /// <c>Ctrl+Alt+PageUp</c>. Con <c>Ctrl+VolumeUp</c> la perilla de volumen del teclado, con Ctrl pulsado,
    /// controla el ChatMix (sin Ctrl sigue siendo el volumen normal).
    /// </summary>
    public Dictionary<string, List<string>> Hotkeys { get; set; } = DefaultHotkeys();

    public static Dictionary<string, List<string>> DefaultHotkeys() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["ChatMixGame"] = ["Ctrl+Alt+PageUp", "Ctrl+VolumeUp"],
        ["ChatMixChat"] = ["Ctrl+Alt+PageDown", "Ctrl+VolumeDown"],
        ["ChatMixCenter"] = ["Ctrl+Alt+Home", "Ctrl+VolumeMute"],
    };

    /// <summary>Color de resalte de la interfaz y del icono, en formato <c>#RRGGBB</c>.</summary>
    public string AccentColor { get; set; } = Appearance.DefaultAccent;

    /// <summary>Tema de la ventana: <c>Dark</c>, <c>Light</c> o <c>System</c> (según Windows).</summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>Animaciones de la interfaz: <c>System</c> (según «efectos de animación» de Windows), <c>Always</c> o <c>Never</c>.</summary>
    public string Animations { get; set; } = "System";

    /// <summary>Carpeta que gestiona la app dentro de la configuración de Equalizer APO.</summary>
    public string ApoEqDualDirectory { get; set; } = @"C:\Program Files\EqualizerAPO\config\eqdual";
}
