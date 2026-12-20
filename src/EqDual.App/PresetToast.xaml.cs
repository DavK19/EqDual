using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EqDual.Core;
using EqDual.Core.Notices;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// Aviso de preset al abrir una app: en una esquina del monitor activo, sin quitarle el foco al juego. Permite cambiar
/// el preset solo esta vez, guardarlo como regla o silenciar los avisos de esa app. Se cierra solo (la cuenta se
/// detiene con el mouse encima). Hay uno solo: un aviso nuevo reemplaza al anterior.
/// </summary>
public sealed partial class PresetToast : Window
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    private readonly AppHost _host;
    private readonly DispatcherTimer _timer;
    private PresetNotice? _notice;
    private TimeSpan _total;
    private TimeSpan _left;
    private bool _visible; // a la vista y sin desvanecerse

    private sealed record PresetItem(string Name, string Label)
    {
        public override string ToString() => Label;
    }

    internal PresetToast(AppHost host)
    {
        _host = host;
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = Tick };
        _timer.Tick += (_, _) => Countdown();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        };
    }

    internal void ShowNotice(PresetNotice notice, string corner, string accentHex, bool animate)
    {
        _notice = notice;
        var accent = AppIcon.Parse(accentHex);
        Resources["ToastAccent"] = new SolidColorBrush(accent);
        Resources["ToastOnAccent"] = new SolidColorBrush(UiTheme.OnAccent(accent));

        var isNew = notice.Kind == PresetNoticeKind.NewGame;
        AppName.Text = notice.App.DisplayName;
        NewBadge.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        Subtitle.Text = isNew ? $"Sin regla · suena con «{notice.Preset}»" : "Regla guardada · preset aplicado";
        SaveButton.Content = isNew ? "Guardar para este juego" : "Cambiar la regla";
        MuteButton.Content = isNew ? "No avisar para este juego" : "No avisar para esta app";

        var icon = ProcessInfo.ExePath(notice.App.ProcessId) is { } path ? AppRowModel.IconFor(path) : null;
        AppImage.Source = icon;
        AppInitial.Text = icon is null && notice.App.DisplayName.Length > 0 ? notice.App.DisplayName[..1].ToUpperInvariant() : "";

        var defaultPreset = _host.Options.DefaultUsePreset;
        var items = _host.UsePresets
            .Select(p => new PresetItem(p, p == defaultPreset ? $"{p} (por defecto)" : p))
            .ToList();
        PresetCombo.ItemsSource = items;
        PresetCombo.SelectedItem = items.FirstOrDefault(i => i.Name == notice.Preset) ?? items.FirstOrDefault();

        _total = _left = TimeSpan.FromSeconds(isNew ? 10 : 6);
        UpdateCountdown();

        if (!IsVisible) Show();
        Place(corner);
        BeginAnimation(OpacityProperty, null);
        Card.RenderTransform = null;
        if (!_visible && animate)
        {
            // Entrada corta: sube un poco y aparece (va sobre el juego, sin efectos largos)
            var slide = new TranslateTransform(0, 16);
            Card.RenderTransform = slide;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        else Opacity = 1;
        _visible = true;
        _timer.Start();
    }

    private void Countdown()
    {
        // Con el mouse encima o la lista abierta, la cuenta espera
        if (IsMouseOver || PresetCombo.IsDropDownOpen) return;
        _left -= Tick;
        if (_left <= TimeSpan.Zero) Dismiss();
        else UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        CountdownScale.ScaleX = _total.TotalMilliseconds > 0 ? _left.TotalMilliseconds / _total.TotalMilliseconds : 0;
        CountdownText.Text = $"Se cierra en {Math.Ceiling(_left.TotalSeconds)} s";
    }

    private void Dismiss()
    {
        _timer.Stop();
        if (!_visible) return;
        _visible = false;
        PresetCombo.IsDropDownOpen = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (!_visible) Hide();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private string? SelectedPreset => (PresetCombo.SelectedItem as PresetItem)?.Name;

    private void Once_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null && SelectedPreset is { } preset && preset != _notice.Preset)
            _host.ApplyPresetOnce(_notice.App, preset);
        Dismiss();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null && SelectedPreset is { } preset) _host.AssignRule(_notice.App, preset);
        Dismiss();
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null) _host.MuteNotices(_notice.App.Exe);
        Dismiss();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();

    /// <summary>Esquina inferior elegida del área de trabajo del monitor de la ventana activa (en píxeles reales).</summary>
    private void Place(string corner)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToPrimary);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        // Primero al monitor de destino: si tiene otra escala, Windows cambia el tamaño de la ventana al llegar
        // (y WPF lo aplica al momento); recién entonces se mide para colocarla en la esquina
        SetWindowPos(hwnd, HwndTopmost, info.Work.Left, info.Work.Top, 0, 0, SwpNoSize | SwpNoActivate);
        UpdateLayout();
        if (!GetWindowRect(hwnd, out var r)) return;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        var gap = (int)(4 * VisualTreeHelper.GetDpi(this).DpiScaleX); // la tarjeta ya tiene 12 px de margen para la sombra
        var area = info.Work;
        var x = corner == "BottomLeft" ? area.Left + gap : area.Right - w - gap;
        var y = area.Bottom - h - gap;
        SetWindowPos(hwnd, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000, WsExToolWindow = 0x80;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint SwpNoSize = 0x1, SwpNoActivate = 0x10;
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
