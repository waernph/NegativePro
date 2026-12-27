using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NegativePro.Core.Imaging;

namespace NegativePro.App.Controls;

/// <summary>RGB overlay waveform: for every image column, how many pixels have each value (bottom = black).</summary>
public class WaveformView : Control
{
    public static readonly StyledProperty<int[][]?> DataProperty =
        AvaloniaProperty.Register<WaveformView, int[][]?>(nameof(Data));

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1);
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));

    private WriteableBitmap? _bitmap;

    static WaveformView()
    {
        AffectsRender<WaveformView>(DataProperty);
    }

    public int[][]? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty) _bitmap = Build(Data, _bitmap);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Background, bounds);
        if (_bitmap is not null)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
                context.DrawImage(_bitmap, new Rect(_bitmap.Size), bounds);
        }

        // 0, 25, 50, 75, 100 % lines.
        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(bounds.Height - 1 - (bounds.Height - 1) * i / 4.0) + 0.5;
            context.DrawLine(GridPen, new Point(0, y), new Point(bounds.Width, y));
        }
        var text = new FormattedText("100", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 9, LabelBrush);
        context.DrawText(text, new Point(3, 1));
    }

    /// <summary>Additive R/G/B on black, log-scaled so faint traces stay visible.</summary>
    private static WriteableBitmap? Build(int[][]? data, WriteableBitmap? reuse)
    {
        const int w = Scopes.WaveformColumns, h = Scopes.WaveformLevels;
        if (data is not { Length: 3 } || data[0].Length != w * h) return null;

        int max = 1;
        foreach (var channel in data)
            foreach (var c in channel) max = Math.Max(max, c);
        double norm = 1 / Math.Log(1 + max * 0.25);   // saturate the densest quarter: easier to read

        var pixels = new byte[w * h * 4];
        for (int level = 0; level < h; level++)
        {
            int dstRow = (h - 1 - level) * w;   // level 0 at the bottom
            for (int x = 0; x < w; x++)
            {
                int i = level * w + x, o = (dstRow + x) * 4;
                pixels[o + 2] = Intensity(data[0][i]);
                pixels[o + 1] = Intensity(data[1][i]);
                pixels[o] = Intensity(data[2][i]);
                pixels[o + 3] = 255;
            }
        }

        var bitmap = reuse ?? new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < h; y++)
                Marshal.Copy(pixels, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        return bitmap;

        byte Intensity(int count) => count == 0 ? (byte)0 : (byte)Math.Min(255, 40 + 215 * Math.Log(1 + count) * norm);
    }
}
