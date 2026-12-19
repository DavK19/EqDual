using EqDual.Core.Apo;
using EqDual.Core.Audio;
using EqDual.Core.Settings;
using EqDual.Core.Util;

namespace EqDual.Core;

/// <summary>
/// Orquesta los servicios: al cambiar los dispositivos, detecta qué audífono está conectado,
/// cambia la salida y el micrófono predeterminados y mantiene al día la config de Equalizer APO.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly object _gate = new();
    private readonly AppSettings _settings;
    private readonly DeviceService _devices = new();
    private string? _lastHeadphone;

    /// <summary>Audífono activo, o <c>null</c> si no hay ninguno conectado.</summary>
    public HeadphoneMatch? Current { get; private set; }

    /// <summary>Se lanza (en un hilo del sistema) cuando cambia <see cref="Current"/>.</summary>
    public event Action<HeadphoneMatch?>? CurrentChanged;

    public AppHost(AppSettings settings)
    {
        _settings = settings;
        _devices.DevicesChanged += Refresh;
    }

    public void Start()
    {
        WriteApoConfig();
        Refresh();
    }

    private void WriteApoConfig()
    {
        var path = Path.Combine(_settings.ApoEqDualDirectory, "active.txt");
        try
        {
            if (AtomicFile.WriteIfChanged(path, ApoConfigBuilder.Build(_settings.Headphones)))
                Log.Info($"Config de APO actualizada: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"No se pudo escribir la config de APO ({path}): {ex.Message}");
        }
    }

    private void Refresh()
    {
        lock (_gate)
        {
            HeadphoneMatch? match;
            try
            {
                match = HeadphoneSelector.Select(_devices.GetActiveDevices(), _settings.Headphones, _settings.ExcludePatterns);
            }
            catch (Exception ex)
            {
                Log.Error($"No se pudieron leer los dispositivos: {ex.Message}");
                return;
            }

            Current = match;

            // Solo se actúa cuando cambia el audífono: así no se pelea con un cambio manual de salida
            if (match?.Profile.Name == _lastHeadphone) return;
            _lastHeadphone = match?.Profile.Name;

            if (match is null)
            {
                Log.Info("Ningún audífono configurado conectado");
            }
            else
            {
                Log.Info($"Audífono detectado: {match.Profile.Name} ({match.Output.Name})");
                if (_settings.SwitchDefaultDevices)
                {
                    _devices.TrySetDefault(match.Output);
                    if (match.Microphone is not null) _devices.TrySetDefault(match.Microphone);
                }
            }
        }
        CurrentChanged?.Invoke(Current);
    }

    public void Dispose() => _devices.Dispose();
}
