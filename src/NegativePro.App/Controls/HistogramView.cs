using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NegativePro.App.Controls;

/// <summary>Overlaid R, G, B histogram (256 bins each) with clipping indicators.</summary>
public class HistogramView : Control
{
    public static readonly StyledProperty<int[][]?> DataProperty =
        AvaloniaProperty.Register<HistogramView, int[][]?>(nameof(Data));

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly IBrush[] Fills =
    [
        new SolidColorBrush(Color.FromArgb(150, 235, 70, 70)),
        new SolidColorBrush(Color.FromArgb(150, 80, 215, 90)),
        new SolidColorBrush(Color.FromArgb(150, 80, 130, 245)),
    ];
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
    private static readonly IBrush ClipBrush = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    static HistogramView()
    {
        AffectsRender<HistogramView>(DataProperty);
    }

    public int[][]? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);
        for (int i = 1; i < 4; i++)
        {
            double x = Math.Round(bounds.Width * i / 4) + 0.5;
            context.DrawLine(GridPen, new Point(x, 0), new Point(x, bounds.Height));
        }

        if (Data is not { Length: 3 } data) return;

        // Scale to the tallest interior bin so clipped end bins don't flatten the rest; sqrt for readability.
        double max = 1;
        foreach (var channel in data)
            for (int i = 1; i < 255; i++) max = Math.Max(max, channel[i]);
        double scale = 1 / Math.Sqrt(max);
        double w = bounds.Width, h = bounds.Height - 2;

        for (int c = 0; c < 3; c++)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(0, bounds.Height), true);
                for (int i = 0; i < 256; i++)
                {
                    double y = bounds.Height - Math.Min(1, Math.Sqrt(data[c][i]) * scale) * h;
                    g.LineTo(new Point(i / 255.0 * w, y));
                }
                g.LineTo(new Point(w, bounds.Height));
                g.EndFigure(true);
            }
            context.DrawGeometry(Fills[c], null, geometry);
        }

        // Clipping warnings: a bar in the corner when >0.5 % of the pixels sit at pure black/white.
        long total = 0;
        foreach (var v in data[1]) total += v;
        if (total == 0) return;
        bool clipBlack = false, clipWhite = false;
        foreach (var channel in data)
        {
            clipBlack |= channel[0] > total * 0.005;
            clipWhite |= channel[255] > total * 0.005;
        }
        if (clipBlack) context.FillRectangle(ClipBrush, new Rect(0, 0, 3, bounds.Height));
        if (clipWhite) context.FillRectangle(ClipBrush, new Rect(w - 3, 0, 3, bounds.Height));
    }
}
