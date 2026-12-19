namespace EqDual.Core.Audio;

public enum DeviceFlow { Playback, Recording }

/// <summary>Dispositivo de audio activo, tal como lo ve Windows.</summary>
public sealed record AudioDevice(string Id, string Name, DeviceFlow Flow);
