using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EqDual.Core.Presets;

namespace EqDual.App;

/// <summary>
/// Curva de respuesta del editor de EQ: cuadrícula logarítmica (20 Hz–20 kHz), la suma de las bandas activas y un
/// punto numerado por banda. Los puntos se arrastran (frecuencia y ganancia), la rueda sobre uno cambia su Q y un
/// doble clic en el fondo agrega una banda. Solo dibuja: los cambios se informan con eventos.
/// </summary>
public sealed class EqCurveView : FrameworkElement
{
    private const double MinFreq = 20, MaxFreq = 20000;
    private const double HandleRadius = 11;
    private static readonly double[] FreqLines = [50, 100, 200, 500, 1000, 2000, 5000, 10000];
    private static readonly Typeface Font = new("Segoe UI");

    private IReadOnlyList<ParametricFilter> _filters = [];
    private double _range = 12; // ±dB visibles (crece si hace falta)
    private int _dragging = -1;
    private Point _pressedAt;
    private bool _moved; // el arrastre empieza tras unos píxeles: un clic solo selecciona, sin cambiar valores

    /// <summary>Se eligió una banda (clic en su punto).</summary>
    public event Action<int>? BandSelected;

    /// <summary>Se movió o se cambió la Q de una banda.</summary>
    public event Action<int, ParametricFilter>? BandEdited;

    /// <summary>Doble clic en el fondo: agregar una banda ahí (frecuencia y ganancia).</summary>
    public event Action<double, double>? AddRequested;

    public int SelectedIndex { get; set; } = -1;

    /// <summary>Con «Comparar con Plano»: la curva se atenúa y se marca la línea plana.</summary>
    public bool ComparingFlat { get; set; }

    /// <summary>Solo lectura (Plano): sin puntos ni edición.</summary>
    public bool ReadOnly { get; set; }

    public Brush Accent { get; set; } = Brushes.MediumSeaGreen;
    public Brush GridBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x23, 0x28, 0x30));
    public Brush ZeroBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x39, 0x40, 0x4B));
    public Brush LabelBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAE));
    public Brush HandleFill { get; set; } = new SolidColorBrush(Color.FromRgb(0x0F, 0x11, 0x15));
    public Brush TextBrush { get; set; } = Brushes.White;

    public EqCurveView()
    {
        ClipToBounds = true;
        Focusable = false;
    }

    /// <summary>Bandas a dibujar (se redibuja al momento).</summary>
    public void SetFilters(IReadOnlyList<ParametricFilter> filters)
    {
        _filters = filters;
        var maxGain = filters.Where(f => f.Enabled).Select(f => Math.Abs(f.GainDb)).DefaultIfEmpty(0).Max();
        _range = maxGain > 12 ? Math.Ceiling(maxGain / 6) * 6 : 12;
        InvalidateVisual();
    }

    // Márgenes para las etiquetas de frecuencia (abajo) y de dB (izquierda)
    private const double Left = 34, Bottom = 20, Top = 8, Right = 8;

    private double X(double freq) => Left + (ActualWidth - Left - Right) * Math.Log(freq / MinFreq) / Math.Log(MaxFreq / MinFreq);
    private double Y(double db) => Top + (ActualHeight - Top - Bottom) * (0.5 - db / (2 * _range));
    private double FreqAt(double x) => MinFreq * Math.Pow(MaxFreq / MinFreq, Math.Clamp((x - Left) / (ActualWidth - Left - Right), 0, 1));
    private double DbAt(double y) => Math.Clamp((0.5 - (y - Top) / (ActualHeight - Top - Bottom)) * 2 * _range, -_range, _range);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 80 || ActualHeight < 60) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // recibe clics en todo el fondo
        var grid = new Pen(GridBrush, 1);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Cuadrícula y etiquetas
        foreach (var f in FreqLines)
        {
            var x = X(f);
            dc.DrawLine(grid, new Point(x, Top), new Point(x, ActualHeight - Bottom));
            Label(dc, f >= 1000 ? $"{f / 1000:0}k" : $"{f:0}", new Point(x, ActualHeight - Bottom + 3), dpi, center: true);
        }
        for (var db = -_range; db <= _range + 0.01; db += 6)
        {
            var y = Y(db);
            dc.DrawLine(db == 0 ? new Pen(ZeroBrush, 1) : grid, new Point(Left, y), new Point(ActualWidth - Right, y));
            Label(dc, db > 0 ? $"+{db:0}" : db < 0 ? $"−{-db:0}" : "0", new Point(4, y - 8), dpi, center: false);
        }

        // Curva: suma de las bandas activas (sin el preamp: se ve la forma)
        var preset = new ParametricPreset(0, _filters);
        var points = new List<Point>();
        var steps = (int)Math.Max(120, ActualWidth / 3);
        for (var i = 0; i <= steps; i++)
        {
            var freq = MinFreq * Math.Pow(MaxFreq / MinFreq, (double)i / steps);
            points.Add(new Point(X(freq), Y(Math.Clamp(preset.ResponseAt(freq), -_range * 1.2, _range * 1.2))));
        }
        var opacity = ComparingFlat ? 0.35 : 1;
        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            ctx.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        line.Freeze();
        var fill = new StreamGeometry();
        using (var ctx = fill.Open())
        {
            var zero = Y(0);
            ctx.BeginFigure(new Point(points[0].X, zero), true, true);
            ctx.PolyLineTo(points.Append(new Point(points[^1].X, zero)).ToList(), false, true);
        }
        fill.Freeze();
        dc.PushOpacity(opacity);
        dc.PushOpacity(0.1);
        dc.DrawGeometry(Accent, null, fill);
        dc.Pop();
        dc.DrawGeometry(null, new Pen(Accent, 2.5) { LineJoin = PenLineJoin.Round }, line);
        dc.Pop();
        if (ComparingFlat)
            dc.DrawLine(new Pen(TextBrush, 2) { DashStyle = DashStyles.Dash }, new Point(Left, Y(0)), new Point(ActualWidth - Right, Y(0)));

        if (ReadOnly) return;
        // Puntos de las bandas
        for (var i = 0; i < _filters.Count; i++)
        {
            var f = _filters[i];
            var center = HandleCenter(f);
            var selected = i == SelectedIndex;
            var ring = new Pen(selected ? Accent : LabelBrush, selected ? 2.5 : 1.5);
            if (!f.Enabled) ring.DashStyle = DashStyles.Dot;
            dc.PushOpacity(f.Enabled ? 1 : 0.5);
            dc.DrawEllipse(HandleFill, ring, center, HandleRadius, HandleRadius);
            var text = new FormattedText($"{i + 1}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11, TextBrush, dpi)
            {
                TextAlignment = TextAlignment.Center,
            };
            dc.DrawText(text, new Point(center.X, center.Y - text.Height / 2));
            dc.Pop();
        }
    }

    private Point HandleCenter(ParametricFilter f) =>
        new(X(Math.Clamp(f.FrequencyHz, MinFreq, MaxFreq)), Y(Math.Clamp(f.GainDb, -_range, _range)));

    private void Label(DrawingContext dc, string text, Point at, double dpi, bool center)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11, LabelBrush, dpi);
        dc.DrawText(ft, center ? new Point(at.X - ft.Width / 2, at.Y) : at);
    }

    private int HitBand(Point p)
    {
        // El de arriba (el último dibujado) gana si se superponen
        for (var i = _filters.Count - 1; i >= 0; i--)
            if ((HandleCenter(_filters[i]) - p).Length <= HandleRadius + 3) return i;
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (ReadOnly) return;
        var p = e.GetPosition(this);
        var hit = HitBand(p);
        if (hit >= 0)
        {
            _dragging = hit;
            _pressedAt = p;
            _moved = false;
            BandSelected?.Invoke(hit);
            CaptureMouse();
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            AddRequested?.Invoke(FreqAt(p.X), DbAt(p.Y));
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragging < 0 || _dragging >= _filters.Count)
        {
            Cursor = !ReadOnly && HitBand(p) >= 0 ? Cursors.Hand : null;
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }
        if (!_moved && (p - _pressedAt).Length < 4) return;
        _moved = true;
        var f = _filters[_dragging];
        var edited = f with { FrequencyHz = RoundFreq(FreqAt(p.X)), GainDb = Math.Round(DbAt(p.Y), 1) };
        if (edited != f) BandEdited?.Invoke(_dragging, edited);
    }

    // Si otra ventana se lleva el mouse (Alt+Tab, un aviso), el arrastre termina
    protected override void OnLostMouseCapture(MouseEventArgs e) => _dragging = -1;

    private void EndDrag()
    {
        _dragging = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging >= 0) EndDrag();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (ReadOnly) return;
        var hit = HitBand(e.GetPosition(this));
        if (hit < 0) return;
        var f = _filters[hit];
        var q = Math.Clamp(f.Q * Math.Pow(1.1, e.Delta / 120.0), 0.1, 10);
        BandSelected?.Invoke(hit);
        BandEdited?.Invoke(hit, f with { Q = Math.Round(q, 2) });
        e.Handled = true;
    }

    /// <summary>Frecuencias "limpias" al arrastrar: 3 cifras significativas.</summary>
    private static double RoundFreq(double f)
    {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(f)) - 2);
        return Math.Round(f / magnitude) * magnitude;
    }
}
