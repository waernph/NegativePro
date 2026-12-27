using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NegativePro.Core.Imaging;

namespace NegativePro.App.Controls;

/// <summary>
/// Vectorscope: chroma (Cb right, Cr up) of the displayed image, each point drawn in its own hue.
/// Graticule with targets for the six primary/secondary colours (75 %) and the skin-tone line.
/// </summary>
public class VectorscopeView : Control
{
    public static readonly StyledProperty<int[]?> DataProperty =
        AvaloniaProperty.Register<VectorscopeView, int[]?>(nameof(Data));

    /// <summary>Magnification of the chroma plane; film images are rarely very saturated.</summary>
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<VectorscopeView, double>(nameof(Zoom), 1.0);

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)), 1);
    private static readonly IPen SkinPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 0xF0, 0xB0, 0x80)), 1.2, new DashStyle([4, 3], 0));
    private static readonly IBrush SkinBrush = new SolidColorBrush(Color.FromArgb(220, 0xF0, 0xB0, 0x80));

    private static readonly (string Label, double R, double G, double B)[] Targets =
    [
        ("R", 1, 0, 0), ("Gu", 1, 1, 0), ("G", 0, 1, 0), ("Cy", 0, 1, 1), ("B", 0, 0, 1), ("Mg", 1, 0, 1),
    ];

    private WriteableBitmap? _bitmap;

    static VectorscopeView()
    {
        AffectsRender<VectorscopeView>(DataProperty, ZoomProperty);
    }

    public int[]? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public VectorscopeView()
    {
        ToolTip.SetTip(this, "Vektorscope: färgton (vinkel) och mättnad (avstånd från mitten). Streckad linje = hudton. Klicka för att förstora 2× / 4×.");
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Zoom = Zoom >= 4 ? 1 : Zoom * 2;
        e.Handled = true;
    }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty) _bitmap = Build(Data, _bitmap);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);

        double radius = Math.Min(bounds.Width, bounds.Height) / 2 - 4;
        var center = bounds.Center;
        double zoom = Math.Max(1, Zoom);
        // Full chroma plane (±0.5) mapped to ±radius, then magnified around the centre.
        double scale = radius * 2 * zoom;

        using (context.PushGeometryClip(new EllipseGeometry(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2))))
        {
            if (_bitmap is not null)
            {
                var dest = new Rect(center.X - scale / 2, center.Y - scale / 2, scale, scale);
                using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
                    context.DrawImage(_bitmap, new Rect(_bitmap.Size), dest);
            }
        }

        // Graticule.
        context.DrawEllipse(null, GridPen, center, radius, radius);
        context.DrawLine(GridPen, new Point(center.X - radius, center.Y), new Point(center.X + radius, center.Y));
        context.DrawLine(GridPen, new Point(center.X, center.Y - radius), new Point(center.X, center.Y + radius));

        foreach (var (label, r, g, b) in Targets)
        {
            var (cb, cr) = Scopes.Chroma(r * 0.75, g * 0.75, b * 0.75);
            var p = new Point(center.X + cb * scale, center.Y - cr * scale);
            if (Point.Distance(p, center) > radius) continue;   // zoomed past the edge
            var color = Color.FromArgb(150, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
            context.DrawRectangle(null, new Pen(new SolidColorBrush(color), 1), new Rect(p.X - 4, p.Y - 4, 8, 8));
            var text = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface.Default, 9, new SolidColorBrush(color));
            var dir = new Vector(p.X - center.X, p.Y - center.Y);
            var offset = dir.Length > 0 ? dir / dir.Length * 11 : default;
            context.DrawText(text, new Point(p.X + offset.X - text.Width / 2, p.Y + offset.Y - text.Height / 2));
        }

        // Skin-tone line: all skin, whatever its darkness or ethnicity, sits close to this hue.
        double a = Scopes.SkinToneAngle * Math.PI / 180;
        var end = new Point(center.X + Math.Cos(a) * radius, center.Y - Math.Sin(a) * radius);
        context.DrawLine(SkinPen, center, end);
        var skin = new FormattedText("Hud", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 9, SkinBrush);
        context.DrawText(skin, new Point(end.X - skin.Width - 2, end.Y - 2));

        if (zoom > 1)
        {
            var z = new FormattedText($"{zoom:0}×", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 9, Brushes.Gray);
            context.DrawText(z, new Point(bounds.Right - z.Width - 4, bounds.Bottom - z.Height - 2));
        }
    }

    /// <summary>Each bin in the hue it represents, brightness from a log of its count.</summary>
    private static WriteableBitmap? Build(int[]? data, WriteableBitmap? reuse)
    {
        const int n = Scopes.VectorscopeSize;
        if (data is null || data.Length != n * n) return null;
        int max = 1;
        foreach (var c in data) max = Math.Max(max, c);
        double norm = 1 / Math.Log(1 + max * 0.2);

        var pixels = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int count = data[y * n + x];
            if (count == 0) continue;
            double cb = (x + 0.5) / n - 0.5, cr = 0.5 - (y + 0.5) / n;
            // Hue of the bin, kept bright and whitened towards the centre so neutrals read as white.
            var (r, g, b) = Scopes.FromChroma(0.6, cb, cr);
            double m = Math.Max(1, Math.Max(r, Math.Max(g, b)));
            double k = Math.Min(1, 0.35 + 0.65 * Math.Log(1 + count) * norm);
            int o = (y * n + x) * 4;
            pixels[o + 2] = (byte)(Math.Clamp(r / m * 0.7 + 0.3, 0, 1) * 255 * k);
            pixels[o + 1] = (byte)(Math.Clamp(g / m * 0.7 + 0.3, 0, 1) * 255 * k);
            pixels[o] = (byte)(Math.Clamp(b / m * 0.7 + 0.3, 0, 1) * 255 * k);
            pixels[o + 3] = (byte)(255 * k);
        }

        var bitmap = reuse ?? new WriteableBitmap(new PixelSize(n, n), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < n; y++)
                Marshal.Copy(pixels, y * n * 4, fb.Address + y * fb.RowBytes, n * 4);
        return bitmap;
    }
}
