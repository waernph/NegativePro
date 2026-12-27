using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using NegativePro.Core.Processing;

namespace NegativePro.App.Controls;

/// <summary>
/// A colour wheel: the puck's direction is the hue, its distance from the centre the amount (0..1).
/// Hue 0 (red) points right and hues go counter-clockwise. Click or drag to move the puck; hold Shift for
/// fine control; double-click to reset.
/// </summary>
public class ColorWheelControl : Control
{
    public static readonly StyledProperty<double> HueProperty =
        AvaloniaProperty.Register<ColorWheelControl, double>(nameof(Hue), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> AmountProperty =
        AvaloniaProperty.Register<ColorWheelControl, double>(nameof(Amount), defaultBindingMode: BindingMode.TwoWay);

    private const int Segments = 120;
    private const double FineFactor = 0.2;

    private static readonly IBrush[] SegmentBrushes = CreateSegmentBrushes();
    private static readonly IBrush CentreFade = new RadialGradientBrush
    {
        GradientStops =
        {
            new GradientStop(Color.FromArgb(255, 0x5A, 0x5A, 0x5A), 0),
            new GradientStop(Color.FromArgb(0, 0x5A, 0x5A, 0x5A), 1),
        },
    };
    private static readonly IPen RingPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 1);
    private static readonly IPen CrossPen = new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1);
    private static readonly IPen PuckPen = new Pen(Brushes.White, 2);
    private static readonly IPen PuckShadow = new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 4);
    private static readonly IPen LinePen = new Pen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), 1);

    private Geometry[]? _segments;
    private Size _segmentSize;
    private bool _dragging;
    private Point _lastPointer;
    private Point _puck;   // in unit-disc coordinates while dragging (x right, y up)

    static ColorWheelControl()
    {
        AffectsRender<ColorWheelControl>(HueProperty, AmountProperty);
        FocusableProperty.OverrideDefaultValue<ColorWheelControl>(false);
    }

    public ColorWheelControl()
    {
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public double Hue { get => GetValue(HueProperty); set => SetValue(HueProperty, value); }
    public double Amount { get => GetValue(AmountProperty); set => SetValue(AmountProperty, value); }

    private Point Centre => new(Bounds.Width / 2, Bounds.Height / 2);
    private double Radius => Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) / 2 - 2);

    private static IBrush[] CreateSegmentBrushes()
    {
        var brushes = new IBrush[Segments];
        for (int i = 0; i < Segments; i++)
        {
            var (r, g, b) = ColorGrading.HslToRgb((i + 0.5) * 360.0 / Segments, 0.75, 0.5);
            brushes[i] = new SolidColorBrush(Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255)));
        }
        return brushes;
    }

    private Point ToScreen(double x, double y) => new(Centre.X + x * Radius, Centre.Y - y * Radius);

    private void BuildSegments()
    {
        if (_segments is not null && _segmentSize == Bounds.Size) return;
        _segmentSize = Bounds.Size;
        _segments = new Geometry[Segments];
        double step = 2 * Math.PI / Segments, overlap = step * 0.15;   // overlap hides antialiasing seams
        for (int i = 0; i < Segments; i++)
        {
            double a0 = i * step - overlap, a1 = (i + 1) * step + overlap;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(Centre, true);
                ctx.LineTo(ToScreen(Math.Cos(a0), Math.Sin(a0)));
                ctx.ArcTo(ToScreen(Math.Cos(a1), Math.Sin(a1)), new Size(Radius, Radius), 0, false, SweepDirection.CounterClockwise);
                ctx.EndFigure(true);
            }
            _segments[i] = g;
        }
    }

    public override void Render(DrawingContext context)
    {
        BuildSegments();
        for (int i = 0; i < Segments; i++) context.DrawGeometry(SegmentBrushes[i], null, _segments![i]);
        context.DrawEllipse(CentreFade, RingPen, Centre, Radius, Radius);
        context.DrawLine(CrossPen, new Point(Centre.X - Radius, Centre.Y), new Point(Centre.X + Radius, Centre.Y));
        context.DrawLine(CrossPen, new Point(Centre.X, Centre.Y - Radius), new Point(Centre.X, Centre.Y + Radius));

        double a = Hue * Math.PI / 180, amount = Math.Clamp(Amount, 0, 1);
        var puck = ToScreen(Math.Cos(a) * amount, Math.Sin(a) * amount);
        if (amount > 0) context.DrawLine(LinePen, Centre, puck);
        context.DrawEllipse(null, PuckShadow, puck, 5, 5);
        context.DrawEllipse(null, PuckPen, puck, 5, 5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            Amount = 0;
            e.Handled = true;
            return;
        }
        var pos = e.GetPosition(this);
        double a = Hue * Math.PI / 180, amount = Math.Clamp(Amount, 0, 1);
        _puck = new Point(Math.Cos(a) * amount, Math.Sin(a) * amount);
        // Shift: move from where the puck is (fine control); otherwise jump to the pointer.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            SetPuck(new Point((pos.X - Centre.X) / Radius, (Centre.Y - pos.Y) / Radius));
        _lastPointer = pos;
        _dragging = true;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        var pos = e.GetPosition(this);
        double factor = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? FineFactor : 1;
        var delta = pos - _lastPointer;
        _lastPointer = pos;
        SetPuck(new Point(_puck.X + delta.X / Radius * factor, _puck.Y - delta.Y / Radius * factor));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    private void SetPuck(Point p)
    {
        double amount = Math.Sqrt(p.X * p.X + p.Y * p.Y);
        if (amount > 1) p = new Point(p.X / amount, p.Y / amount);
        _puck = p;
        amount = Math.Min(1, amount);
        if (amount > 1e-4)
        {
            double hue = Math.Atan2(p.Y, p.X) * 180 / Math.PI;
            Hue = Math.Round((hue + 360) % 360, 1);
        }
        Amount = Math.Round(amount, 3);
    }
}
