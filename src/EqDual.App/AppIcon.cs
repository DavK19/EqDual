using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EqDual.App;

/// <summary>
/// Icono de EqDual («Ecualizador»: tres bandas unidas por la curva), dibujado en código para poder pintarlo en el
/// color de resalte. Sin audífono se atenúa y se tacha, así se distingue sea cual sea el color elegido.
/// </summary>
internal static class AppIcon
{
    private static readonly Color Fondo = Color.FromRgb(0x17, 0x1A, 0x20);
    private static readonly Color Pista = Color.FromRgb(0x39, 0x40, 0x4B);
    private static readonly Color Apagado = Color.FromRgb(0x6B, 0x72, 0x80);

    /// <summary>Dibujo en una caja de 64×64. En tamaños chicos (≤ 24 px) se simplifica: trazos más gruesos y sin curva.</summary>
    public static Drawing Create(Color accent, bool connected, bool small)
    {
        var knob = Brush(connected ? accent : Apagado);
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            dc.DrawRoundedRectangle(Brush(Fondo), null, new Rect(0, 0, 64, 64), 14, 14);

            var track = Pen(Pista, small ? 7 : 4);
            foreach (var x in new[] { 18.0, 32, 46 }) dc.DrawLine(track, new Point(x, 14), new Point(x, 50));

            if (!small)
            {
                var curve = Geometry.Parse("M18 38C24 38 26 22 32 22S40 32 46 32");
                dc.PushOpacity(0.6);
                dc.DrawGeometry(null, Pen(connected ? accent : Apagado, 3), curve);
                dc.Pop();
            }

            var r = small ? 9.0 : 6.0;
            dc.DrawEllipse(knob, null, new Point(18, 38), r, r);
            dc.DrawEllipse(knob, null, new Point(32, 22), r, r);
            dc.DrawEllipse(knob, null, new Point(46, 32), r, r);

            if (!connected)
            {
                // Tachado con borde oscuro para que se lea sobre las bandas
                dc.DrawLine(Pen(Fondo, small ? 14 : 10), new Point(14, 50), new Point(50, 14));
                dc.DrawLine(Pen(Color.FromRgb(0xC9, 0xCE, 0xD6), small ? 7 : 5), new Point(14, 50), new Point(50, 14));
            }
        }
        g.Freeze();
        return g;
    }

    /// <summary>PNG del icono a un tamaño en píxeles.</summary>
    public static byte[] RenderPng(Color accent, bool connected, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));
            dc.DrawDrawing(Create(accent, connected, small: size <= 24));
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Archivo .ico con una imagen PNG por tamaño (formato admitido desde Windows Vista). Se usa para la bandeja
    /// (que solo acepta iconos) y para generar el icono del ejecutable.
    /// </summary>
    public static byte[] RenderIco(Color accent, bool connected, params int[] sizes)
    {
        var images = sizes.Select(s => RenderPng(accent, connected, s)).ToArray();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Length);
        var offset = 6 + 16 * images.Length;
        for (var i = 0; i < images.Length; i++)
        {
            var s = sizes[i];
            w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>Imagen WPF a partir de un .ico (para el icono de una ventana).</summary>
    public static BitmapFrame ToImage(byte[] ico)
    {
        var decoder = new IconBitmapDecoder(new MemoryStream(ico), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        // La ventana elige sola el tamaño adecuado si recibe el marco más grande
        return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
    }

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen Pen(Color c, double width)
    {
        var p = new Pen(Brush(c), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }
}
