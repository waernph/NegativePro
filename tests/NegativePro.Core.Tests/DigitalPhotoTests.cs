using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

/// <summary>The Foto workspace: ordinary digital images go through the same renderer without inversion or auto levels.</summary>
public class DigitalPhotoTests
{
    /// <summary>An sRGB image: grey ramp 0..255 on the top row, a coloured row below.</summary>
    private static RgbImage16 SrgbImage()
    {
        const int w = 256, h = 2;
        var data = new ushort[w * h * 3];
        for (int x = 0; x < w; x++)
        {
            ushort v = (ushort)(x * 257);
            data[x * 3] = data[x * 3 + 1] = data[x * 3 + 2] = v;
            int o = (w + x) * 3;
            data[o] = (ushort)(200 * 257); data[o + 1] = (ushort)(90 * 257); data[o + 2] = (ushort)(40 * 257);
        }
        return new RgbImage16(w, h, data, TransferFunction.Srgb);
    }

    private static byte[] Render(RgbImage16 image, ConversionSettings settings)
    {
        var levels = NegativeConverter.Analyze(image, settings);
        var buffer = new byte[image.Width * image.Height * 4];
        NegativeConverter.RenderBgra(image, levels, settings, buffer, image.Width * 4);
        return buffer;
    }

    [Fact]
    public void DefaultSettings_ReproduceTheImage()
    {
        var image = SrgbImage();
        var buf = Render(image, ConversionSettings.DefaultDigital);
        for (int x = 0; x < image.Width; x++)
        {
            int o = x * 4;
            Assert.InRange(buf[o + 1], x - 1, x + 1);   // grey ramp unchanged (within rounding)
        }
        int c = image.Width * 4 + 100 * 4;
        Assert.InRange(buf[c + 2], 199, 201);
        Assert.InRange(buf[c + 1], 89, 91);
        Assert.InRange(buf[c], 39, 41);
    }

    [Fact]
    public void Analysis_DoesNotDependOnTheImage()
    {
        var dark = new RgbImage16(2, 2, new ushort[12], TransferFunction.Srgb);
        Assert.Equal(NegativeConverter.DigitalLevels, NegativeConverter.Analyze(dark, ConversionSettings.DefaultDigital));
        Assert.Equal(NegativeConverter.DigitalLevels, NegativeConverter.Analyze(SrgbImage(), ConversionSettings.DefaultDigital));
    }

    [Fact]
    public void PlusOneStop_DoublesLinearLight()
    {
        var image = SrgbImage();
        var buf = Render(image, ConversionSettings.DefaultDigital with { Exposure = 1 });
        // sRGB 100 ≈ 12.7 % linear → 25.4 % linear ≈ sRGB 137.
        Assert.InRange(buf[100 * 4 + 1], 135, 139);
    }

    [Fact]
    public void Contrast_PivotsOnMidGrey()
    {
        var image = SrgbImage();
        var flat = Render(image, ConversionSettings.DefaultDigital);
        var punchy = Render(image, ConversionSettings.DefaultDigital with { Contrast = 1.5 });
        // 18 % grey (sRGB ≈ 118) stays; darker gets darker, lighter gets lighter.
        Assert.InRange(punchy[118 * 4 + 1], flat[118 * 4 + 1] - 2, flat[118 * 4 + 1] + 2);
        Assert.True(punchy[60 * 4 + 1] < flat[60 * 4 + 1] - 5);
        Assert.True(punchy[180 * 4 + 1] > flat[180 * 4 + 1] + 5);
    }

    [Fact]
    public void GreyPoint_MakesThePatchNeutral()
    {
        var image = SrgbImage();
        var settings = ConversionSettings.DefaultDigital;
        var levels = NegativeConverter.Analyze(image, settings);
        // The coloured row: neutralize it.
        var area = new NormalizedRect(0, 0.5, 1, 0.5);
        var balanced = settings with { Balance = NegativeConverter.ComputeNeutralBalance(image, levels, settings, area) };
        var buf = Render(image, balanced);
        int c = image.Width * 4 + 100 * 4;
        int r = buf[c + 2], g = buf[c + 1], b = buf[c];
        Assert.InRange(Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)), 0, 3);
    }

    [Fact]
    public void BlackAndWhitePoint_StretchTheTones()
    {
        var image = SrgbImage();
        var settings = ConversionSettings.DefaultDigital with { BlackPoint = 64 / 255.0, WhitePoint = 192 / 255.0 };
        var buf = Render(image, settings);
        int G(int x) => buf[x * 4 + 1];
        Assert.Equal(0, G(10));
        Assert.InRange(G(64), 0, 2);
        Assert.InRange(G(128), 126, 130);      // the middle stays
        Assert.InRange(G(192), 253, 255);
        Assert.Equal(255, G(240));
        Assert.True(G(100) < 100 && G(160) > 160, "tones between are stretched apart");

        // Switched off: the image is unchanged again.
        var off = Render(image, settings.WithEnabled(Adjustment.BlackPoint | Adjustment.WhitePoint, false));
        Assert.InRange(off[10 * 4 + 1], 9, 11);
        Assert.InRange(off[240 * 4 + 1], 239, 241);
    }

    [Fact]
    public void BlackAndWhitePoint_BeyondTheEnds_LiftBlackAndLowerWhite()
    {
        var image = SrgbImage();
        var buf = Render(image, ConversionSettings.DefaultDigital with { BlackPoint = -30 / 255.0, WhitePoint = 280 / 255.0 });
        int G(int x) => buf[x * 4 + 1];
        Assert.InRange(G(0), 29, 31);         // black lifted to 30
        Assert.InRange(G(255), 229, 231);     // white lowered to 510 − 280 = 230
        Assert.InRange(G(128), 128, 131);     // the middle about where it was
        for (int x = 1; x < 256; x++) Assert.True(G(x) >= G(x - 1), "still increasing");
    }
}
