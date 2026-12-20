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
    private const double HalfWidth = 150; // mitad de la barra (300 px)

    private readonly TextBlock _value;
    private readonly TextBlock _chatPct;
    private readonly TextBlock _gamePct;
    private readonly Border _gameBar;
    private readonly Border _chatBar;
    private readonly DispatcherTimer _hideTimer;
    private bool _shown; // visible y sin desvanecerse (la opacidad animada no sirve para saberlo)

    private static readonly Brush GameBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0x99, 0x4A)));
    private static readonly Brush ChatBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x5B, 0x9B, 0xFF)));
    private static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush Text = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xEA, 0xED)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAE)));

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
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        // Fuera de la pantalla hasta colocarlo (evita un parpadeo en la esquina al mostrarlo la primera vez)
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;

        // Cabecera: "ChatMix" y el valor
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _value = new TextBlock { Foreground = Text, FontSize = 15, FontWeight = FontWeights.Bold };
        DockPanel.SetDock(_value, Dock.Right);
        header.Children.Add(_value);
        header.Children.Add(new TextBlock { Text = "ChatMix", Foreground = Dim, FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });

        // Barra de dos lados con marca central: se llena hacia el chat (azul) o hacia el juego (naranja)
        _chatBar = new Border { Background = ChatBrush, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(4, 0, 0, 4) };
        _gameBar = new Border { Background = GameBrush, Height = 8, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(0, 4, 4, 0) };
        var bar = new Grid { Width = HalfWidth * 2, Height = 14 };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        var track = new Border { Background = Track, Height = 8, CornerRadius = new CornerRadius(4) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(_chatBar);
        Grid.SetColumn(_gameBar, 1);
        bar.Children.Add(_gameBar);
        var center = new Border { Background = Text, Width = 2, Height = 14, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumnSpan(center, 2);
        bar.Children.Add(center);

        // Volumen de cada lado
        var labels = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        _chatPct = new TextBlock { Foreground = Freeze(new SolidColorBrush(Color.FromRgb(0x8D, 0xB8, 0xFF))), FontSize = 12 };
        _gamePct = new TextBlock { Foreground = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xB5, 0x7A))), FontSize = 12 };
        DockPanel.SetDock(_chatPct, Dock.Left);
        DockPanel.SetDock(_gamePct, Dock.Right);
        labels.Children.Add(_chatPct);
        labels.Children.Add(_gamePct);
        labels.Children.Add(new FrameworkElement());

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(bar);
        panel.Children.Add(labels);
        Content = new Border
        {
            Background = Freeze(new SolidColorBrush(Color.FromArgb(0xEB, 0x10, 0x12, 0x16))),
            BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20, 16, 20, 14),
            Child = panel,
        };

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            _shown = false;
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

    public void ShowValue(int value)
    {
        _value.Text = value switch
        {
            0 => "Centrado",
            > 0 => $"Juego +{value}",
            _ => $"Chat +{-value}",
        };
        var (game, chat) = EqDual.Core.ChatMix.ChatMixCurve.Factors(value);
        _chatPct.Text = $"Chat {Math.Round(chat * 100)} %";
        _gamePct.Text = $"Juego {Math.Round(game * 100)} %";
        _chatBar.Width = value < 0 ? HalfWidth * -value / 100.0 : 0;
        _gameBar.Width = value > 0 ? HalfWidth * value / 100.0 : 0;

        if (!IsVisible) Show();
        PlaceOnActiveMonitor();
        // Solo un fundido breve al aparecer (está sobre el juego). Si ya estaba a la vista, o desvaneciéndose,
        // sigue desde la opacidad actual: girar la perilla rápido no lo hace parpadear
        if (!_shown) BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        _shown = true;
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

    private static T Freeze<T>(T b) where T : Freezable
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
