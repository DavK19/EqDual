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
    private string? _appliedOutputId;
    private string? _appliedMicId;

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
            var headphoneChanged = match?.Profile.Name != _lastHeadphone;
            _lastHeadphone = match?.Profile.Name;

            if (headphoneChanged)
                Log.Info(match is null
                    ? "Ningún audífono configurado conectado"
                    : $"Audífono detectado: {match.Profile.Name} ({match.Output.Name})");

            if (match is null)
            {
                _appliedOutputId = _appliedMicId = null;
            }
            else if (_settings.SwitchDefaultDevices)
            {
                // Cada dispositivo se aplica una sola vez y solo se marca si salió bien: así no se pelea
                // con un cambio manual, pero sí se aplica un micrófono que aparece después que la salida
                // o se reintenta un cambio que falló
                if (match.Output.Id != _appliedOutputId && _devices.TrySetDefault(match.Output))
                    _appliedOutputId = match.Output.Id;
                if (match.Microphone is { } mic && mic.Id != _appliedMicId && _devices.TrySetDefault(mic))
                    _appliedMicId = mic.Id;
            }

            if (!headphoneChanged) return;
        }
        CurrentChanged?.Invoke(Current);
    }

    public void Dispose() => _devices.Dispose();
}
