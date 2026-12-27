using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class NegativeConverterTests
{
    private static (byte r, byte g, byte b) PixelAt(byte[] bgra, int stride, int x, int y)
    {
        int o = y * stride + x * 4;
        return (bgra[o + 2], bgra[o + 1], bgra[o]);
    }

    private static (byte[] buffer, int stride) Render(RgbImage16 image, ConversionSettings settings)
    {
        var levels = NegativeConverter.Analyze(image, settings);
        int stride = image.Width * 4;
        var buffer = new byte[stride * image.Height];
        NegativeConverter.RenderBgra(image, levels, settings, buffer, stride);
        return (buffer, stride);
    }

    [Fact]
    public void GreyRamp_BecomesNeutralAndMonotonic()
    {
        var neg = SyntheticNegative.Create();
        var (buf, stride) = Render(neg, ConversionSettings.Default with { BlackClipPercent = 0, WhiteClipPercent = 0 });

        int previous = -1;
        for (int x = 20; x < neg.Width - 20; x += 10)
        {
            var (r, g, b) = PixelAt(buf, stride, x, neg.Height / 2);
            Assert.InRange(Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)), 0, 3); // neutral
            Assert.True(g > previous, $"Not monotonic at x={x}: {g} <= {previous}");
            previous = g;
        }
    }

    [Fact]
    public void BrightestSceneValue_IsLight_DarkestIsDark()
    {
        var neg = SyntheticNegative.Create();
        var (buf, stride) = Render(neg, ConversionSettings.Default);
        Assert.True(PixelAt(buf, stride, neg.Width - 5, 10).g > 220);
        Assert.True(PixelAt(buf, stride, 5, 10).g < 35);
    }

    [Fact]
    public void ColouredPatch_KeepsItsHue()
    {
        // Left half: grey ramp for levels; right half: a reddish patch.
        var neg = SyntheticNegative.Create(scene: (x, y) =>
        {
            if (x > 200 && y > 100) return (0.4, 0.08, 0.06);
            double v = 0.01 * Math.Pow(100, x / 299.0);
            return (v, v, v);
        });
        var (buf, stride) = Render(neg, ConversionSettings.Default);
        var (r, g, b) = PixelAt(buf, stride, 250, 150);
        Assert.True(r > g + 40 && r > b + 40, $"Expected red, got ({r},{g},{b})");
    }

    [Fact]
    public void NeutralBalance_RemovesColourCastFromPickedArea()
    {
        var neg = SyntheticNegative.Create(scene: (x, y) =>
        {
            double v = 0.01 * Math.Pow(100, x / 299.0);
            return y < 100 ? (v, v, v) : (v * 1.5, v, v * 0.7); // bottom half warm-tinted
        });
        var settings = ConversionSettings.Default;
        var levels = NegativeConverter.Analyze(neg, settings);
        var area = new NormalizedRect(0.4, 0.6, 0.2, 0.2);
        var balanced = settings with { Balance = NegativeConverter.ComputeNeutralBalance(neg, levels, settings, area) };

        var (buf, stride) = Render(neg, balanced with { LockedLevels = levels });
        var (r, g, b) = PixelAt(buf, stride, 150, 150);
        Assert.InRange(Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)), 0, 4);
    }

    [Fact]
    public void BlackAndWhite_ProducesGreyPixels()
    {
        var neg = SyntheticNegative.Create(scene: (x, y) => (0.5, 0.1, 0.05 + x / 600.0));
        var (buf, stride) = Render(neg, ConversionSettings.Default with { Kind = FilmKind.BlackAndWhite });
        var (r, g, b) = PixelAt(buf, stride, 100, 100);
        Assert.Equal(r, g);
        Assert.Equal(g, b);
    }

    [Fact]
    public void Exposure_BrightensImage()
    {
        var neg = SyntheticNegative.Create();
        var (a, stride) = Render(neg, ConversionSettings.Default);
        var (b, _) = Render(neg, ConversionSettings.Default with { Exposure = 1 });
        Assert.True(PixelAt(b, stride, 150, 50).g > PixelAt(a, stride, 150, 50).g);
    }

    [Fact]
    public void ManualFilmBase_IsMeasuredFromRebate()
    {
        var neg = SyntheticNegative.Create(scene: (x, y) => x < 20 ? (0.0063, 0.0063, 0.0063) : (0.2, 0.2, 0.2));
        var measured = NegativeConverter.MeasureFilmBase(neg, new NormalizedRect(0, 0, 0.05, 1));
        // scene 10^-2.2 → zero density → exactly the base
        Assert.Equal(SyntheticNegative.Base[0], measured.R, 2);
        Assert.Equal(SyntheticNegative.Base[1], measured.G, 2);
        Assert.Equal(SyntheticNegative.Base[2], measured.B, 2);
    }

    [Fact]
    public void Render16_AppliesCrop()
    {
        var neg = SyntheticNegative.Create();
        var settings = ConversionSettings.Default with { Crop = new NormalizedRect(0.1, 0.1, 0.5, 0.5) };
        var result = NegativeConverter.Render16(neg, NegativeConverter.Analyze(neg, settings), settings);
        Assert.Equal(150, result.Width);
        Assert.Equal(100, result.Height);
        Assert.Equal(TransferFunction.Srgb, result.Transfer);
    }
}

public class ToneCurveTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    [InlineData(1, -1)]
    public void ShadowsHighlights_IsMonotonicAndKeepsEndPoints(double shadows, double highlights)
    {
        Assert.Equal(0, NegativeConverter.ShadowsHighlights(0, shadows, highlights), 6);
        Assert.Equal(1, NegativeConverter.ShadowsHighlights(1, shadows, highlights), 6);
        double prev = -1;
        for (int i = 0; i <= 1000; i++)
        {
            double v = NegativeConverter.ShadowsHighlights(i / 1000.0, shadows, highlights);
            Assert.True(v >= prev, $"Not monotonic at {i / 1000.0}");
            prev = v;
        }
    }

    [Fact]
    public void Shadows_MainlyAffectDarkTones_HighlightsBrightTones()
    {
        double dark = 0.25, bright = 0.8;
        double liftDark = NegativeConverter.ShadowsHighlights(dark, 1, 0) - dark;
        double liftBright = NegativeConverter.ShadowsHighlights(bright, 1, 0) - bright;
        Assert.True(liftDark > 0.1 && liftDark > 2 * liftBright);

        double recoverBright = bright - NegativeConverter.ShadowsHighlights(bright, 0, -1);
        double recoverDark = dark - NegativeConverter.ShadowsHighlights(dark, 0, -1);
        Assert.True(recoverBright > 0.08 && recoverBright > 2 * recoverDark);
    }

    [Fact]
    public void Shadows_BrightenDarkPartOfRenderedImage()
    {
        var neg = SyntheticNegative.Create();
        var s = ConversionSettings.Default;
        var levels = NegativeConverter.Analyze(neg, s);
        var a = NegativeConverter.Render16(neg, levels, s);
        var b = NegativeConverter.Render16(neg, levels, s with { Shadows = 1 });
        int i = (50 * neg.Width + 60) * 3 + 1;
        Assert.True(b.Data[i] > a.Data[i]);
    }

    [Fact]
    public void HistogramBgra_CountsPixelsInArea()
    {
        var neg = SyntheticNegative.Create();
        var s = ConversionSettings.Default;
        var buf = new byte[neg.Width * neg.Height * 4];
        NegativeConverter.RenderBgra(neg, NegativeConverter.Analyze(neg, s), s, buf, neg.Width * 4);
        var hist = NegativeConverter.HistogramBgra(buf, neg.Width * 4, new NegativePro.Core.Imaging.PixelRect(10, 10, 100, 50));
        Assert.All(hist, h => Assert.Equal(5000, h.Sum()));
    }
}

public class NegativeRendererTests
{
    [Fact]
    public void RegionRender_MatchesSamePixelsOfFullRender()
    {
        var neg = SyntheticNegative.Create();
        var s = ConversionSettings.Default;
        var renderer = new NegativeRenderer(neg.Transfer, NegativeConverter.Analyze(neg, s), s);
        int stride = neg.Width * 4;
        var full = new byte[stride * neg.Height];
        renderer.RenderBgra(neg, new NegativePro.Core.Imaging.PixelRect(0, 0, neg.Width, neg.Height), full, stride);

        // Render a 20×10 region into the middle of a 40×30 buffer (as the loupe does).
        var small = new byte[40 * 4 * 30];
        renderer.RenderBgra(neg, new NegativePro.Core.Imaging.PixelRect(100, 50, 20, 10), small, 40 * 4, destX: 10, destY: 5);
        for (int y = 0; y < 10; y++)
        for (int x = 0; x < 20; x++)
        for (int c = 0; c < 4; c++)
            Assert.Equal(full[(50 + y) * stride + (100 + x) * 4 + c], small[(5 + y) * 160 + (10 + x) * 4 + c]);
    }
}

public class OriginalViewTests
{
    [Fact]
    public void Original_ShowsSrgbInputUnchanged()
    {
        var data = new ushort[] { 65535, 32768, 0, 257 * 200, 257 * 100, 257 * 50 };
        var img = new NegativePro.Core.Imaging.RgbImage16(2, 1, data, NegativePro.Core.Imaging.TransferFunction.Srgb);
        var buf = new byte[8];
        NegativeRenderer.Original(img.Transfer).RenderBgra(img, new NegativePro.Core.Imaging.PixelRect(0, 0, 2, 1), buf, 8);
        Assert.Equal(new byte[] { 0, 128, 255, 255, 50, 100, 200, 255 }, buf);
    }

    [Fact]
    public void Original_OfNegative_IsStillOrange()
    {
        var neg = SyntheticNegative.Create();
        var buf = new byte[neg.Width * neg.Height * 4];
        NegativeRenderer.Original(neg.Transfer).RenderBgra(neg, new NegativePro.Core.Imaging.PixelRect(0, 0, neg.Width, neg.Height), buf, neg.Width * 4);
        int o = (100 * neg.Width + 10) * 4;   // thin part of the negative ≈ film base
        Assert.True(buf[o + 2] > buf[o + 1] && buf[o + 1] > buf[o], "Expected R > G > B (orange mask)");
    }
}
