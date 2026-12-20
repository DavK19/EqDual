using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EqDual.App;

/// <summary>
/// Indicador en pantalla del ChatMix: aparece abajo al centro del monitor de la ventana activa y se
/// desvanece solo. Nunca toma el foco ni recibe clics (no saca a un juego de primer plano).
/// En juegos en pantalla completa exclusiva no se ve (Windows no dibuja otras ventanas encima);
/// en "sin bordes" o en ventana, sí.
/// </summary>
internal sealed class ChatMixOsd : Window
{
    private readonly TextBlock _text;
    private readonly Border _gameBar;
    private readonly Border _chatBar;
    private readonly DispatcherTimer _hideTimer;

    public ChatMixOsd()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        // Fuera de la pantalla hasta colocarlo (evita un parpadeo en la esquina al mostrarlo la primera vez)
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;

        _text = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8),
        };
        // Barra de dos lados: la mitad izquierda se llena hacia el chat y la derecha hacia el juego
        _chatBar = new Border { Background = Accent, HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(3, 0, 0, 3) };
        _gameBar = new Border { Background = Accent, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(0, 3, 3, 0) };
        var bar = new Grid { Width = 220, Height = 6 };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.Children.Add(new Border { Background = Track, CornerRadius = new CornerRadius(3), Margin = new Thickness(0) });
        Grid.SetColumnSpan(bar.Children[0], 3);
        bar.Children.Add(_chatBar);
        var center = new Border { Background = Brushes.White };
        Grid.SetColumn(center, 1);
        bar.Children.Add(center);
        Grid.SetColumn(_gameBar, 2);
        bar.Children.Add(_gameBar);

        var labels = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var chat = new TextBlock { Text = "Chat", Foreground = Dim, FontSize = 11 };
        var game = new TextBlock { Text = "Juego", Foreground = Dim, FontSize = 11 };
        DockPanel.SetDock(chat, Dock.Left);
        DockPanel.SetDock(game, Dock.Right);
        labels.Children.Add(chat);
        labels.Children.Add(game);
        labels.Children.Add(new FrameworkElement());

        var panel = new StackPanel();
        panel.Children.Add(_text);
        panel.Children.Add(bar);
        panel.Children.Add(labels);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(20, 14, 20, 12),
            Child = panel,
        };

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
            fade.Completed += (_, _) =>
            {
                if (!_hideTimer.IsEnabled) Hide();
            };
            BeginAnimation(OpacityProperty, fade);
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExTransparent | WsExToolWindow);
        };
    }

    private static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)));
    private static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));

    public void ShowValue(int value)
    {
        _text.Text = $"ChatMix: {TrayIcon.ChatMixText(value)}";
        _chatBar.Width = value < 0 ? 109 * -value / 100.0 : 0;
        _gameBar.Width = value > 0 ? 109 * value / 100.0 : 0;

        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible) Show();
        PlaceOnActiveMonitor();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    /// <summary>Abajo al centro del área de trabajo del monitor de la ventana activa (en píxeles reales).</summary>
    private void PlaceOnActiveMonitor()
    {
        UpdateLayout();
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToPrimary);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(hwnd, out var r)) return;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        var area = info.Work;
        var x = area.Left + (area.Right - area.Left - w) / 2;
        var y = area.Bottom - h - (area.Bottom - area.Top) / 10;
        SetWindowPos(hwnd, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000, WsExTransparent = 0x20, WsExToolWindow = 0x80;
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
