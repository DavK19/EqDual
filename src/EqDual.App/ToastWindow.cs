using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EqDual.App;

/// <summary>
/// Base de los avisos: ventana en una esquina inferior del monitor activo que nunca toma el foco (no saca a un juego
/// de primer plano, aunque sí recibe clics), con entrada corta y cierre automático que espera mientras el mouse está
/// encima. En juegos en pantalla completa exclusiva no se ve (Windows no dibuja otras ventanas encima).
/// </summary>
public abstract class ToastWindow : Window
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    private static readonly List<ToastWindow> Shown = []; // avisos a la vista: se apilan en vez de taparse

    private readonly DispatcherTimer _timer;
    private TimeSpan _total;
    private TimeSpan _left;
    private bool _visible; // a la vista y sin desvanecerse

    protected ToastWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 384;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xEA, 0xED));
        // Fuera de la pantalla hasta colocarlo (evita un parpadeo en la esquina al mostrarlo la primera vez)
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;

        _timer = new DispatcherTimer { Interval = Tick };
        _timer.Tick += (_, _) =>
        {
            if (IsMouseOver || KeepOpen) return; // con el mouse encima (o una lista abierta), la cuenta espera
            _left -= Tick;
            if (_left <= TimeSpan.Zero) Dismiss();
            else OnCountdown(_left, _total);
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        };
    }

    /// <summary>Si el aviso está a la vista (no oculto ni desvaneciéndose).</summary>
    protected bool IsShowingToast => _visible;

    /// <summary>Si la cuenta debe esperar además del mouse encima (p. ej. con una lista desplegada).</summary>
    protected virtual bool KeepOpen => false;

    /// <summary>Cada paso de la cuenta, para mostrar cuánto falta.</summary>
    protected virtual void OnCountdown(TimeSpan left, TimeSpan total) { }

    /// <summary>Pone el color de resalte en los botones y marcas del aviso.</summary>
    protected void SetAccent(string accentHex)
    {
        var accent = AppIcon.Parse(accentHex);
        Resources["ToastAccent"] = new SolidColorBrush(accent);
        Resources["ToastOnAccent"] = new SolidColorBrush(UiTheme.OnAccent(accent));
    }

    /// <summary>Muestra (o reemplaza) el aviso en la esquina y arranca la cuenta para cerrarse.</summary>
    protected void ShowToast(FrameworkElement card, string corner, TimeSpan duration, bool animate)
    {
        _total = _left = duration;
        OnCountdown(_left, _total);
        if (!IsVisible) Show();
        Place(corner);
        BeginAnimation(OpacityProperty, null);
        card.RenderTransform = null;
        if (!_visible && animate)
        {
            // Entrada corta: sube un poco y aparece (va sobre el juego, sin efectos largos)
            var slide = new TranslateTransform(0, 16);
            card.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        else Opacity = 1;
        _visible = true;
        if (!Shown.Contains(this)) Shown.Add(this);
        _timer.Start();
    }

    /// <summary>Cierra el aviso con un fundido breve (la ventana se reutiliza para el próximo).</summary>
    protected void Dismiss()
    {
        _timer.Stop();
        if (!_visible) return;
        _visible = false;
        Shown.Remove(this);
        OnDismissing();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (_visible) return;
            Hide();
            OnDismissed();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    protected virtual void OnDismissing() { }

    /// <summary>Ya oculto tras el fundido (p. ej. para mostrar el siguiente aviso de una cola).</summary>
    protected virtual void OnDismissed() { }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        Shown.Remove(this);
        base.OnClosed(e);
    }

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
        // Si otro aviso ocupa ese lugar, este sube encima de él (y se repite hasta no tapar a ninguno)
        var others = Shown.Where(t => t != this)
            .Select(t => GetWindowRect(new WindowInteropHelper(t).Handle, out var o) ? o : (Rect?)null)
            .OfType<Rect>().ToList();
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var o in others)
                if (x < o.Right && x + w > o.Left && y < o.Bottom && y + h > o.Top)
                {
                    y = o.Top - h;
                    moved = true;
                }
        }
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
