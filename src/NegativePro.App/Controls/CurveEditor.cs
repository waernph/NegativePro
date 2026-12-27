using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using NegativePro.Core.Processing;

namespace NegativePro.App.Controls;

/// <summary>
/// Editor for a <see cref="CurveSet"/>. Shows the active channel's curve over the histogram.
/// Click to add a point, drag to move, double-click / right-click or drag out of the box to remove.
/// </summary>
public class CurveEditor : Control
{
    public static readonly StyledProperty<CurveSet> CurvesProperty =
        AvaloniaProperty.Register<CurveEditor, CurveSet>(nameof(Curves), CurveSet.Identity, defaultBindingMode: BindingMode.TwoWay);

    /// <summary>0 = luminance, 1 = red, 2 = green, 3 = blue.</summary>
    public static readonly StyledProperty<int> ChannelProperty =
        AvaloniaProperty.Register<CurveEditor, int>(nameof(Channel));

    public static readonly StyledProperty<int[][]?> HistogramProperty =
        AvaloniaProperty.Register<CurveEditor, int[][]?>(nameof(Histogram));

    private const double Pad = 6;          // room so end points aren't clipped
    private const double HitRadius = 9;
    private const double RemoveDistance = 30;

    private static readonly Color[] ChannelColors =
    [
        Color.FromRgb(235, 235, 235),
        Color.FromRgb(240, 85, 85),
        Color.FromRgb(90, 215, 100),
        Color.FromRgb(95, 145, 250),
    ];
    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
    private static readonly IPen DiagonalPen = new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1, new DashStyle([3, 3], 0));

    private int _dragIndex = -1;
    private bool _dragOutside;
    private int _hoverIndex = -1;

    static CurveEditor()
    {
        AffectsRender<CurveEditor>(CurvesProperty, ChannelProperty, HistogramProperty);
    }

    public CurveSet Curves { get => GetValue(CurvesProperty); set => SetValue(CurvesProperty, value); }
    public int Channel { get => GetValue(ChannelProperty); set => SetValue(ChannelProperty, value); }
    public int[][]? Histogram { get => GetValue(HistogramProperty); set => SetValue(HistogramProperty, value); }

    private int SafeChannel => Math.Clamp(Channel, 0, 3);
    private ToneCurve Active => (Curves ?? CurveSet.Identity)[SafeChannel];

    private Rect Plot => new(Pad, Pad, Math.Max(1, Bounds.Width - 2 * Pad), Math.Max(1, Bounds.Height - 2 * Pad));

    private Point ToScreen(double x, double y) { var p = Plot; return new(p.X + x * p.Width, p.Bottom - y * p.Height); }
    private (double X, double Y) ToCurve(Point s) { var p = Plot; return ((s.X - p.X) / p.Width, (p.Bottom - s.Y) / p.Height); }

    private int HitTest(Point s)
    {
        var pts = Active.Points;
        int best = -1;
        double bestDist = HitRadius;
        for (int i = 0; i < pts.Count; i++)
        {
            var d = Point.Distance(ToScreen(pts[i].X, pts[i].Y), s);
            if (d <= bestDist) { best = i; bestDist = d; }
        }
        return best;
    }

    private void SetActive(ToneCurve curve) => Curves = (Curves ?? CurveSet.Identity).With(SafeChannel, curve);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pos = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        int hit = HitTest(pos);

        if (props.IsRightButtonPressed || (props.IsLeftButtonPressed && e.ClickCount == 2))
        {
            if (hit >= 0) SetActive(Active.RemovePoint(hit));
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;

        if (hit < 0)
        {
            var (x, _) = ToCurve(pos);
            // New points land on the curve, so a click alone never changes the image; dragging then shapes it.
            var (curve, index) = Active.AddPoint(Math.Clamp(x, 0, 1), Active.Evaluate(Math.Clamp(x, 0, 1)));
            if (index < 0) return;
            SetActive(curve);
            hit = index;
        }
        _dragIndex = hit;
        _dragOutside = false;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (_dragIndex < 0)
        {
            int hover = HitTest(pos);
            if (hover != _hoverIndex) { _hoverIndex = hover; InvalidateVisual(); }
            Cursor = hover >= 0 ? new Cursor(StandardCursorType.SizeAll) : new Cursor(StandardCursorType.Cross);
            return;
        }

        var curve = Active;
        bool interior = _dragIndex > 0 && _dragIndex < curve.Points.Count - 1;
        var plot = Plot;
        _dragOutside = interior && (pos.X < plot.Left - RemoveDistance || pos.X > plot.Right + RemoveDistance ||
                                    pos.Y < plot.Top - RemoveDistance || pos.Y > plot.Bottom + RemoveDistance);
        if (_dragOutside) { InvalidateVisual(); return; }

        var (x, y) = ToCurve(pos);
        SetActive(curve.MovePoint(_dragIndex, x, y));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex < 0) return;
        if (_dragOutside) SetActive(Active.RemovePoint(_dragIndex));
        _dragIndex = -1;
        _dragOutside = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverIndex >= 0) { _hoverIndex = -1; InvalidateVisual(); }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        var plot = Plot;
        int channel = SafeChannel;

        for (int i = 1; i < 4; i++)
        {
            double gx = Math.Round(plot.X + plot.Width * i / 4) + 0.5, gy = Math.Round(plot.Y + plot.Height * i / 4) + 0.5;
            context.DrawLine(GridPen, new Point(gx, plot.Top), new Point(gx, plot.Bottom));
            context.DrawLine(GridPen, new Point(plot.Left, gy), new Point(plot.Right, gy));
        }
        context.DrawLine(DiagonalPen, ToScreen(0, 0), ToScreen(1, 1));
        DrawHistogram(context, plot, channel);

        var curves = Curves ?? CurveSet.Identity;
        // The other channels, faintly, so their effect stays visible.
        for (int c = 0; c < 4; c++)
            if (c != channel && !curves[c].IsIdentity)
                DrawCurve(context, curves[c], new Pen(new SolidColorBrush(ChannelColors[c], 0.35), 1));

        var active = curves[channel];
        var color = ChannelColors[channel];
        DrawCurve(context, active, new Pen(new SolidColorBrush(color), 1.75));

        var pts = active.Points;
        for (int i = 0; i < pts.Count; i++)
        {
            bool removing = i == _dragIndex && _dragOutside;
            bool hot = i == _dragIndex || i == _hoverIndex;
            var center = ToScreen(pts[i].X, pts[i].Y);
            double r = hot ? 5 : 4;
            context.DrawEllipse(removing ? Brushes.Transparent : new SolidColorBrush(hot ? color : Color.FromRgb(20, 20, 20)),
                                new Pen(new SolidColorBrush(removing ? Colors.OrangeRed : color), 1.5), center, r, r);
        }

        if (_dragIndex >= 0 && _dragIndex < pts.Count)
        {
            var p = pts[_dragIndex];
            var label = _dragOutside ? "Släpp för att ta bort" : $"In {p.X * 255:0}  →  Ut {p.Y * 255:0}";
            var text = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                         Typeface.Default, 11, Brushes.White);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), new Rect(plot.X + 2, plot.Y + 2, text.Width + 8, text.Height + 4));
            context.DrawText(text, new Point(plot.X + 6, plot.Y + 4));
        }
    }

    private void DrawCurve(DrawingContext context, ToneCurve curve, IPen pen)
    {
        var geometry = new StreamGeometry();
        int steps = Math.Max(32, (int)Plot.Width);
        using (var g = geometry.Open())
        {
            g.BeginFigure(ToScreen(0, curve.Evaluate(0)), false);
            for (int i = 1; i <= steps; i++)
            {
                double x = (double)i / steps;
                g.LineTo(ToScreen(x, curve.Evaluate(x)));
            }
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawHistogram(DrawingContext context, Rect plot, int channel)
    {
        if (Histogram is not { Length: 3 } data) return;
        var bins = new double[256];
        for (int i = 0; i < 256; i++)
            bins[i] = channel == 0 ? (data[0][i] + data[1][i] + data[2][i]) / 3.0 : data[channel - 1][i];
        double max = 1;
        for (int i = 1; i < 255; i++) max = Math.Max(max, bins[i]);
        double scale = 1 / Math.Sqrt(max);

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(plot.Left, plot.Bottom), true);
            for (int i = 0; i < 256; i++)
                g.LineTo(new Point(plot.Left + i / 255.0 * plot.Width, plot.Bottom - Math.Min(1, Math.Sqrt(bins[i]) * scale) * plot.Height));
            g.LineTo(new Point(plot.Right, plot.Bottom));
            g.EndFigure(true);
        }
        context.DrawGeometry(new SolidColorBrush(ChannelColors[channel], 0.13), null, geometry);
    }
}
