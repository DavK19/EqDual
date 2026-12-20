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
                // De qué tipo es y por dónde se conecta: el aviso de audífono nuevo y el descarte de manos libres lo usan
                result.Add(WithContainer(WithDetails(new AudioDevice(device.ID, device.FriendlyName, flow), device), device));
            }
        }
        return result;
    }

    private static AudioDevice WithDetails(AudioDevice audio, MMDevice device)
    {
        try
        {
            var props = device.Properties;
            string? Text(PropertyKey key) => props.Contains(key) ? props[key].Value as string : null;
            var form = props.Contains(PropertyKeys.PKEY_AudioEndpoint_FormFactor)
                ? Convert.ToInt32(props[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value)
                : (int)FormFactor.Unknown;
            return audio with
            {
                InterfaceName = Text(PropertyKeys.PKEY_DeviceInterface_FriendlyName) ?? "",
                Enumerator = Text(EnumeratorName) ?? "",
                FormFactor = Enum.IsDefined(typeof(FormFactor), form) ? (FormFactor)form : FormFactor.Unknown,
            };
        }
        catch (Exception)
        {
            return audio; // sin detalles: no se avisa por esta salida, pero sigue funcionando lo demás
        }
    }

    /// <summary>Aparato físico, aparte: si falla (tipo de valor raro), el resto de los detalles se conserva.</summary>
    private static AudioDevice WithContainer(AudioDevice audio, MMDevice device)
    {
        try
        {
            var props = device.Properties;
            var id = props.Contains(ContainerIdKey) ? props[ContainerIdKey].Value?.ToString() ?? "" : "";
            // Windows da este id a todo lo que no tiene aparato propio (virtuales): no agrupa nada
            return id.Equals(NoContainer, StringComparison.OrdinalIgnoreCase) ? audio : audio with { ContainerId = id };
        }
        catch (Exception)
        {
            return audio; // sin aparato: cada salida avisa por separado
        }
    }

    private const string NoContainer = "00000000-0000-0000-ffff-ffffffffffff";

    /// <summary>PKEY_Device_ContainerId: el mismo para todas las salidas y micrófonos de un aparato.</summary>
    private static readonly PropertyKey ContainerIdKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    /// <summary>PKEY_Device_EnumeratorName: USB, BTHENUM, HDAUDIO, ROOT...</summary>
    private static readonly PropertyKey EnumeratorName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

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
