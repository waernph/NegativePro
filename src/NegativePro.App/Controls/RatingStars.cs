using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace NegativePro.App.Controls;

/// <summary>Five clickable stars. Clicking the current rating again clears it.</summary>
public class RatingStars : Control
{
    public static readonly StyledProperty<int> ValueProperty =
        AvaloniaProperty.Register<RatingStars, int>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> StarSizeProperty =
        AvaloniaProperty.Register<RatingStars, double>(nameof(StarSize), 13);

    private static readonly IBrush On = new SolidColorBrush(Color.FromRgb(0xF5, 0xC2, 0x42));
    private static readonly IBrush Off = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
    private static readonly IBrush Hover = new SolidColorBrush(Color.FromArgb(170, 0xF5, 0xC2, 0x42));

    private int _hover;   // 0 = not hovering

    static RatingStars()
    {
        AffectsRender<RatingStars>(ValueProperty, StarSizeProperty);
        AffectsMeasure<RatingStars>(StarSizeProperty);
    }

    public RatingStars()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Betyg (tangenterna 1–5, 0 tar bort)");
    }

    public int Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double StarSize { get => GetValue(StarSizeProperty); set => SetValue(StarSizeProperty, value); }

    private double Step => StarSize + 2;

    protected override Size MeasureOverride(Size availableSize) => new(Step * 5, StarSize + 2);

    private int StarAt(Point p) => Math.Clamp((int)(p.X / Step) + 1, 1, 5);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int star = StarAt(e.GetPosition(this));
        if (star != _hover) { _hover = star; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = 0;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        int star = StarAt(e.GetPosition(this));
        Value = star == Value ? 0 : star;
        e.Handled = true;   // don't also select/scroll the list item
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // whole area clickable
        for (int i = 1; i <= 5; i++)
        {
            var brush = i <= Value ? On : _hover >= i ? Hover : Off;
            context.DrawGeometry(brush, null, Star(new Point((i - 1) * Step + StarSize / 2 + 1, StarSize / 2 + 1), StarSize / 2));
        }
    }

    private static StreamGeometry Star(Point c, double r)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        for (int k = 0; k < 10; k++)
        {
            double radius = k % 2 == 0 ? r : r * 0.45;
            double angle = -Math.PI / 2 + k * Math.PI / 5;
            var p = new Point(c.X + radius * Math.Cos(angle), c.Y + radius * Math.Sin(angle));
            if (k == 0) ctx.BeginFigure(p, true); else ctx.LineTo(p);
        }
        ctx.EndFigure(true);
        return g;
    }
}
