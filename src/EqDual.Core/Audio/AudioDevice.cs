namespace EqDual.Core.Audio;

public enum DeviceFlow { Playback, Recording }

/// <summary>Dispositivo de audio activo, tal como lo ve Windows.</summary>
public sealed record AudioDevice(string Id, string Name, DeviceFlow Flow)
{
    /// <summary>Nombre del aparato sin el tipo de salida ("UGREEN CM720 USB Audio" en "Auriculares (UGREEN CM720 USB Audio)").</summary>
    public string InterfaceName { get; init; } = "";

    /// <summary>Por dónde está conectado según Windows: USB, BTHENUM (Bluetooth estéreo), BTHHFENUM (manos libres), HDAUDIO, ROOT (virtual)...</summary>
    public string Enumerator { get; init; } = "";

    /// <summary>Aparato físico al que pertenece (sus salidas y micrófonos comparten este id); vacío si no se sabe.</summary>
    public string ContainerId { get; init; } = "";

    /// <summary>Tipo que informa el dispositivo (audífonos, parlantes, pantalla...).</summary>
    public FormFactor FormFactor { get; init; } = FormFactor.Unknown;

    /// <summary>Nombre para mostrar: el del aparato si se conoce; si no, el de Windows.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(InterfaceName) ? Name : InterfaceName;
}

/// <summary>Tipo de salida (PKEY_AudioEndpoint_FormFactor).</summary>
public enum FormFactor
{
    RemoteNetwork = 0, Speakers = 1, LineLevel = 2, Headphones = 3, Microphone = 4, Headset = 5, Handset = 6,
    UnknownDigital = 7, Spdif = 8, DigitalAudioDisplay = 9, Unknown = 10,
}
