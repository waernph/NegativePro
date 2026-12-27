using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class DetailFilterTests
{
    // Levels from an ordinary frame (full tonal range), so test scenes aren't stretched or clipped.
    private static readonly FilmLevels Levels = NegativeConverter.Analyze(SyntheticNegative.Create(), ConversionSettings.Default);

    private static RgbImage16 Flat(int w, int h) => SyntheticNegative.Create(w, h, (_, _) => (0.18, 0.18, 0.18));

    /// <summary>The flat mid-grey negative with random per-pixel noise in every channel.</summary>
    private static RgbImage16 Noisy(int w, int h, int seed = 1)
    {
        var flat = Flat(w, h);
        var rnd = new Random(seed);
        var data = (ushort[])flat.Data.Clone();
        for (int i = 0; i < data.Length; i++)
            data[i] = (ushort)Math.Clamp(data[i] + rnd.Next(-700, 700), 0, 65535);
        return new RgbImage16(w, h, data, flat.Transfer);
    }

    /// <summary>Std of the luminance and of the R−B colour difference of <paramref name="img"/> − <paramref name="clean"/>.</summary>
    private static (double Luma, double Chroma) NoiseStd(RgbImage16 img, RgbImage16 clean)
    {
        int n = img.Width * img.Height;
        double sy = 0, syy = 0, sc = 0, scc = 0;
        for (int i = 0; i < img.Data.Length; i += 3)
        {
            double r = img.Data[i] - clean.Data[i], g = img.Data[i + 1] - clean.Data[i + 1], b = img.Data[i + 2] - clean.Data[i + 2];
            double y = 0.2126 * r + 0.7152 * g + 0.0722 * b, c = r - b;
            sy += y; syy += y * y; sc += c; scc += c * c;
        }
        return (Math.Sqrt(syy / n - Math.Pow(sy / n, 2)), Math.Sqrt(scc / n - Math.Pow(sc / n, 2)));
    }

    private static RgbImage16 Render(RgbImage16 image, ConversionSettings s) =>
        new NegativeRenderer(image.Transfer, Levels, s).Render16(image, new PixelRect(0, 0, image.Width, image.Height));

    [Fact]
    public void Noise_reduction_lowers_luma_and_colour_noise()
    {
        var image = Noisy(160, 120);
        var clean = Render(Flat(160, 120), ConversionSettings.Default);
        var before = NoiseStd(Render(image, ConversionSettings.Default), clean);
        var luma = NoiseStd(Render(image, ConversionSettings.Default with { NoiseReduction = 1 }), clean);
        var colour = NoiseStd(Render(image, ConversionSettings.Default with { ColourNoiseReduction = 1 }), clean);
        Assert.True(luma.Luma < before.Luma * 0.6, $"luma {luma.Luma} vs {before.Luma}");
        Assert.True(colour.Chroma < before.Chroma * 0.5, $"chroma {colour.Chroma} vs {before.Chroma}");
    }

    [Fact]
    public void Sharpening_increases_edge_contrast()
    {
        var image = SyntheticNegative.Create(120, 40, (x, _) => x < 60 ? (0.05, 0.05, 0.05) : (0.6, 0.6, 0.6));
        var plain = Render(image, ConversionSettings.Default);
        var sharp = Render(image, ConversionSettings.Default with { Sharpening = 1.5, SharpenRadius = 1.5 });
        int row = 20 * 120 * 3;
        // Just left of the edge gets darker, just right gets brighter (overshoot).
        Assert.True(sharp.Data[row + 58 * 3 + 1] < plain.Data[row + 58 * 3 + 1]);
        Assert.True(sharp.Data[row + 61 * 3 + 1] > plain.Data[row + 61 * 3 + 1]);
        // Far from the edge nothing changes.
        Assert.InRange(sharp.Data[row + 10 * 3 + 1] - plain.Data[row + 10 * 3 + 1], -2, 2);
    }

    [Fact]
    public void Rendering_a_region_matches_the_same_region_of_a_full_render()
    {
        var image = Noisy(200, 900, seed: 7);   // taller than one processing band
        var s = ConversionSettings.Default with { Sharpening = 1, NoiseReduction = 0.6, ColourNoiseReduction = 0.8 };
        var renderer = new NegativeRenderer(image.Transfer, Levels, s);
        var full = renderer.Render16(image, new PixelRect(0, 0, 200, 900));
        var part = renderer.Render16(image, new PixelRect(50, 370, 60, 40));
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 60 * 3; x++)
                // Running sums start at different places, so allow float rounding (1/65535).
                Assert.InRange(full.Data[((370 + y) * 200 + 50) * 3 + x] - part.Data[y * 60 * 3 + x], -2, 2);
    }

    [Fact]
    public void Downscaled_image_uses_proportionally_smaller_radius()
    {
        var image = Noisy(400, 300);
        Assert.Equal(1, image.Scale);
        var small = image.Downscale(100);
        Assert.Equal(4, small.Scale);
        Assert.Equal(4, small.Orient(90, true).Crop(new PixelRect(0, 0, 10, 10)).Scale);
    }

    [Fact]
    public void Switched_off_detail_group_renders_like_no_detail()
    {
        var image = Noisy(80, 60);
        var s = (ConversionSettings.Default with { Sharpening = 2, NoiseReduction = 1 }).WithEnabled(Adjustment.DetailGroup, false);
        Assert.Equal(Render(image, ConversionSettings.Default).Data, Render(image, s).Data);
    }
}
