using System.Windows;
using System.Windows.Media;
using EqDual.Core;
using EqDual.Core.Notices;

namespace EqDual.App;

/// <summary>
/// Aviso al conectar unos audífonos que EqDual no conoce (USB o Bluetooth estéreo): configurarlos, dejarlo para
/// después o marcar la salida como «no es un audífono». Se cierra solo a los 20 s.
/// </summary>
public sealed partial class HeadphoneToast : ToastWindow
{
    private const string HeadphonesIcon = "M3 18v-6a9 9 0 0 1 18 0v6M21 19a2 2 0 0 1-2 2h-1v-6h3zM3 19a2 2 0 0 0 2 2h1v-6H3z";
    private const string BluetoothIcon = "M7 7l10 10-5 5V2l5 5L7 17";

    private readonly AppHost _host;
    private readonly Action<string, bool> _configure;
    private HeadphoneNotice? _notice;
    private readonly Queue<HeadphoneNotice> _pending = []; // varios aparatos a la vez: uno tras otro
    private (string Corner, string Accent, bool Animate) _look;

    /// <param name="configure">Abre la ventana en Audífonos con ese audífono (nombre y si se acaba de agregar).</param>
    internal HeadphoneToast(AppHost host, Action<string, bool> configure)
    {
        _host = host;
        _configure = configure;
        InitializeComponent();
    }

    internal void ShowNotice(HeadphoneNotice notice, string corner, string accentHex, bool animate)
    {
        _look = (corner, accentHex, animate);
        // Con un aviso a la vista, el nuevo espera su turno (así los botones nunca actúan sobre otro aparato)
        if (IsShowingToast)
        {
            if (!SameDevice(_notice, notice) && !_pending.Any(p => SameDevice(p, notice))) _pending.Enqueue(notice);
            return;
        }
        _notice = notice;
        SetAccent(accentHex);
        DeviceName.Text = notice.Device.DisplayName;
        Subtitle.Text = $"{(notice.IsBluetooth ? "Bluetooth" : "USB")} · sin configurar";
        BluetoothNote.Visibility = notice.IsBluetooth ? Visibility.Visible : Visibility.Collapsed;
        KindIcon.Data = Geometry.Parse(notice.IsBluetooth ? BluetoothIcon : HeadphonesIcon);
        KindIcon.Stroke = notice.IsBluetooth ? new SolidColorBrush(Color.FromRgb(0x8D, 0xB8, 0xFF)) : (Brush)Resources["ToastAccent"];
        ShowToast(Card, corner, TimeSpan.FromSeconds(20), animate);
    }

    private static bool SameDevice(HeadphoneNotice? a, HeadphoneNotice b) =>
        a is not null && (a.Device.Id == b.Device.Id
            || (!string.IsNullOrEmpty(a.Device.ContainerId) && a.Device.ContainerId == b.Device.ContainerId));

    protected override void OnDismissed()
    {
        // El siguiente de la cola, si sigue valiendo (pudo desconectarse o configurarse mientras tanto)
        while (_pending.TryDequeue(out var next))
        {
            if (!_host.IsUnconfiguredOutput(next)) continue;
            ShowNotice(next, _look.Corner, _look.Accent, _look.Animate);
            return;
        }
    }

    private void Configure_Click(object sender, RoutedEventArgs e)
    {
        var notice = _notice;
        Dismiss();
        if (notice is null) return;
        var (profile, added) = _host.AddHeadphone(notice);
        _configure(profile.Name, added);
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null) _host.DismissOutput(_notice);
        Dismiss();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();
}
