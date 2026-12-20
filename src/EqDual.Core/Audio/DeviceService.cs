using EqDual.Core.Util;
using NAudio.CoreAudioApi;

namespace EqDual.Core.Audio;

/// <summary>
/// Lista los dispositivos de audio activos y avisa cuando se conecta o desconecta alguno.
/// Todo por eventos de Windows: no hay sondeo periódico.
/// </summary>
public sealed class DeviceService : IDisposable
{
    // Al enchufar un dongle llegan varios eventos seguidos (salida, micrófono, estados):
    // se agrupan y se avisa una sola vez cuando se calman
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notifications;
    private readonly Timer _debounceTimer;

    /// <summary>Se lanza (en un hilo del sistema) cuando cambia el conjunto de dispositivos activos.</summary>
    public event Action? DevicesChanged;

    public DeviceService()
    {
        _debounceTimer = new Timer(_ =>
        {
            // Callback de temporizador del sistema: una excepción sin capturar cerraría la app
            try
            {
                DevicesChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error($"Error al procesar el cambio de dispositivos: {ex}");
            }
        });
        // false: los eventos llegan en el hilo de COM; se reenvían por el temporizador
        _notifications = _enumerator.CreateNotificationClient(false);
        _notifications.DeviceAdded += (_, _) => Schedule();
        _notifications.DeviceRemoved += (_, _) => Schedule();
        _notifications.DeviceStateChanged += (_, _) => Schedule();
    }

    private void Schedule() => _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);

    /// <summary>Dispositivos activos (salidas y micrófonos) en este momento.</summary>
    public IReadOnlyList<AudioDevice> GetActiveDevices()
    {
        // Un enumerador nuevo por consulta: evita compartir objetos COM entre hilos
        using var enumerator = new MMDeviceEnumerator();
        using var collection = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
        var result = new List<AudioDevice>(collection.Count);
        foreach (var device in collection)
        {
            using (device)
            {
                var flow = device.DataFlow == DataFlow.Render ? DeviceFlow.Playback : DeviceFlow.Recording;
                result.Add(new AudioDevice(device.ID, device.FriendlyName, flow));
            }
        }
        return result;
    }

    /// <summary>Pone el dispositivo como predeterminado (normal y comunicaciones). No lanza excepciones.</summary>
    public bool TrySetDefault(AudioDevice device)
    {
        try
        {
            PolicyConfig.SetDefaultDevice(device.Id);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo poner '{device.Name}' como predeterminado: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _debounceTimer.Dispose();
        _notifications.Dispose();
        _enumerator.Dispose();
    }
}
