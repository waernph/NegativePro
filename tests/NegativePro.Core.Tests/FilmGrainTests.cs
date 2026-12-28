using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class FilmGrainTests
{
    private static RgbImage16 Grey(int w, int h, int value = 128)
    {
        var data = new ushort[w * h * 3];
        Array.Fill(data, (ushort)(value * 257));
        return new RgbImage16(w, h, data, TransferFunction.Srgb);
    }

    private static readonly ConversionSettings Grainy = ConversionSettings.DefaultDigital with { GrainAmount = 0.5, GrainSize = 2 };

    private static NegativeRenderer Renderer(RgbImage16 image, ConversionSettings s) =>
        new(image.Transfer, NegativeConverter.Analyze(image, s), s);

    private static RgbImage16 Render(RgbImage16 image, ConversionSettings s) =>
        Renderer(image, s).Render16(image, new PixelRect(0, 0, image.Width, image.Height));

    /// <summary>Mean and standard deviation of the green channel, 0..1.</summary>
    private static (double Mean, double Std) Stats(RgbImage16 image)
    {
        var g = Enumerable.Range(0, image.Width * image.Height).Select(i => image.Data[i * 3 + 1] / 65535.0).ToArray();
        double mean = g.Average();
        return (mean, Math.Sqrt(g.Average(v => (v - mean) * (v - mean))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void Strength_follows_the_amount_whatever_the_size_and_brightness_is_kept(double size)
    {
        var image = Grey(600, 500);
        var plain = Stats(Render(image, ConversionSettings.DefaultDigital));
        var grain = Stats(Render(image, Grainy with { GrainSize = size }));
        Assert.InRange(grain.Mean - plain.Mean, -0.003, 0.003);
        Assert.InRange(grain.Std, 0.9 * 0.5 * FilmGrain.MaxDeviation, 1.1 * 0.5 * FilmGrain.MaxDeviation);
    }

    [Fact]
    public void Black_and_white_stay_clean()
    {
        foreach (int v in new[] { 0, 255 })
        {
            var image = Grey(40, 40, v);
            var (plain, grain) = (Render(image, ConversionSettings.DefaultDigital), Render(image, Grainy));
            // White is a hair below 1 after encoding, so allow a tenth of an 8-bit step.
            Assert.All(plain.Data.Zip(grain.Data), p => Assert.InRange(p.First - p.Second, -25, 25));
        }
    }

    [Fact]
    public void Grain_is_neutral_unless_colour_is_asked_for()
    {
        var image = Grey(60, 60);
        static bool Neutral(RgbImage16 i) => Enumerable.Range(0, i.Width * i.Height)
            .All(p => Math.Abs(i.Data[p * 3] - i.Data[p * 3 + 1]) <= 2 && Math.Abs(i.Data[p * 3 + 2] - i.Data[p * 3 + 1]) <= 2);
        Assert.True(Neutral(Render(image, Grainy)));
        Assert.False(Neutral(Render(image, Grainy with { GrainColour = 0.5 })));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]     // the banded path with spatial filters
    public void Zoom_and_crop_show_the_same_grain_as_the_export(double sharpening)
    {
        var image = Grey(700, 900);
        var s = Grainy with { GrainColour = 0.4, Sharpening = sharpening };
        var full = Render(image, s);
        var rect = new PixelRect(333, 401, 120, 90);
        var area = Renderer(image, s).Render16(image, rect);
        var cutOut = Render(image.Crop(rect), s);
        for (int y = 0; y < rect.Height; y++)
            for (int x = 0; x < rect.Width * 3; x++)
            {
                int expected = full.Data[((rect.Y + y) * 700 + rect.X) * 3 + x];
                Assert.InRange(area.Data[y * rect.Width * 3 + x] - expected, -2, 2);
                Assert.InRange(cutOut.Data[y * rect.Width * 3 + x] - expected, -2, 2);
            }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Preview_grain_is_as_strong_as_in_a_downscaled_export(double size)
    {
        var image = Grey(1600, 1200);
        var s = Grainy with { GrainSize = size };
        double export = Stats(Render(image, s).Downscale(400)).Std;
        double preview = Stats(Render(image.Downscale(400), s)).Std;
        Assert.InRange(preview / export, 0.85, 1.15);
    }

    [Fact]
    public void Kept_background_with_grain_on_top_matches_a_direct_render()
    {
        var image = Grey(120, 90);
        var area = new PixelRect(0, 0, 120, 90);
        var s = Grainy with { Layers = [new AdjustmentLayer { Mask = LayerMask.Full, Exposure = 0.5 }] };
        byte[] direct = new byte[120 * 90 * 4], composite = new byte[120 * 90 * 4];
        Renderer(image, s).RenderBgra(image, area, direct, 120 * 4);

        var plain = Renderer(image, ConversionSettings.DefaultDigital);
        var top = plain.WithLayers(s);
        NegativeRenderer.CompositeBgra(image, area, plain.RenderBackground(image, area), top.Layers, composite, 120 * 4, top.Grain);
        Assert.Equal(direct, composite);

        // Redoing only a part (as while painting) leaves the picture the same.
        NegativeRenderer.CompositeBgra(image, area, plain.RenderBackground(image, area), top.Layers, composite, 120 * 4,
            new PixelRect(30, 20, 50, 40), top.Grain);
        Assert.Equal(direct, composite);
    }

    [Fact]
    public void Switched_off_grain_renders_like_no_grain()
    {
        var image = Grey(50, 50);
        Assert.Equal(Render(image, ConversionSettings.DefaultDigital).Data,
            Render(image, Grainy.WithEnabled(Adjustment.GrainGroup, false)).Data);
    }
}
