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
    private readonly Action<string> _configure;
    private HeadphoneNotice? _notice;

    /// <param name="configure">Abre la ventana en Audífonos con el audífono recién agregado (por nombre).</param>
    internal HeadphoneToast(AppHost host, Action<string> configure)
    {
        _host = host;
        _configure = configure;
        InitializeComponent();
    }

    internal void ShowNotice(HeadphoneNotice notice, string corner, string accentHex, bool animate)
    {
        _notice = notice;
        SetAccent(accentHex);
        DeviceName.Text = notice.Device.DisplayName;
        Subtitle.Text = $"{(notice.IsBluetooth ? "Bluetooth" : "USB")} · sin configurar";
        BluetoothNote.Visibility = notice.IsBluetooth ? Visibility.Visible : Visibility.Collapsed;
        KindIcon.Data = Geometry.Parse(notice.IsBluetooth ? BluetoothIcon : HeadphonesIcon);
        KindIcon.Stroke = notice.IsBluetooth ? new SolidColorBrush(Color.FromRgb(0x8D, 0xB8, 0xFF)) : (Brush)Resources["ToastAccent"];
        ShowToast(Card, corner, TimeSpan.FromSeconds(20), animate);
    }

    private void Configure_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        if (_notice is null) return;
        var profile = _host.AddHeadphone(_notice.Device);
        _configure(profile.Name);
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null) _host.DismissOutput(_notice.Device);
        Dismiss();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();
}
