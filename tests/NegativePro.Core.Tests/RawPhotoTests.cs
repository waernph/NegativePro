using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

/// <summary>How RAW files are developed in the Foto workspace: camera curve and automatic rotation.</summary>
public class RawPhotoTests
{
    [Fact]
    public void Camera_curve_brightens_midtones_and_eases_into_white()
    {
        static double Display(double stops) => ColorMath.LinearToSrgb(CameraCurve.Apply(Math.Pow(2, stops))) * 255;
        Assert.Equal(0, CameraCurve.Apply(0));
        Assert.Equal(1, CameraCurve.Apply(1), 6);
        Assert.Equal(118, Display(-4), 1);
        Assert.Equal(209, Display(-2), 1);
        Assert.True(Display(0) - Display(-0.5) < Display(-2) - Display(-2.5));
        double last = -1;
        for (int i = 0; i <= 20000; i++)
        {
            double v = CameraCurve.Apply(i / 20000.0);
            Assert.True(v > last);
            last = v;
        }
    }

    [Fact]
    public void Standard_look_applies_the_curve_and_keeps_grey_neutral()
    {
        const int w = 256;
        var data = new ushort[w * 3];
        for (int x = 0; x < w; x++) data[x * 3] = data[x * 3 + 1] = data[x * 3 + 2] = (ushort)(x * 257);
        var image = new RgbImage16(w, 1, data, TransferFunction.Srgb);
        var s = ConversionSettings.DefaultRawPhoto;
        var result = NegativeConverter.Render16(image, NegativeConverter.Analyze(image, s), s).Data;
        for (int x = 8; x < w; x++)
        {
            double expected = ColorMath.LinearToSrgb(CameraCurve.Apply(ColorMath.ToLinear(x / 255.0, TransferFunction.Srgb))) * 255;
            Assert.InRange(result[x * 3 + 1] / 257.0, expected - 0.5, expected + 0.5);
            Assert.InRange(result[x * 3] - result[x * 3 + 1], -2, 2);
        }
    }

    [Theory]
    [InlineData(90)] [InlineData(180)] [InlineData(270)]
    public void Raw_files_are_turned_upright_only_when_asked(int needed)
    {
        var data = Enumerable.Range(0, 4 * 2 * 3).Select(i => (ushort)(i * 100)).ToArray();
        var image = new RgbImage16(4, 2, data, TransferFunction.Bt709) { SourceRotation = needed };

        var upright = NegativePipeline.PrepareSource(image, ConversionSettings.DefaultRawPhoto);
        Assert.Equal(image.Orient(needed, false).Data, upright.Data);
        Assert.Equal(0, upright.SourceRotation);
        // The user's own rotation comes on top, and the mirroring last.
        Assert.Equal(upright.Orient(90, true).Data,
            NegativePipeline.PrepareSource(image, ConversionSettings.DefaultRawPhoto with { Rotation = 90, FlipHorizontal = true }).Data);
        Assert.Same(image, NegativePipeline.PrepareSource(image, ConversionSettings.DefaultDigital));
        Assert.Same(image, NegativePipeline.PrepareSource(image, ConversionSettings.Default));
        Assert.Equal(needed, image.Downscale(2).SourceRotation);
    }

    [Fact]
    public void Photos_edited_earlier_keep_their_look_and_rotation()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ConversionSettings>("""{ "Kind": 3, "Exposure": 0.5 }""")!;
        Assert.Equal(ConversionSettings.DefaultDigital with { Exposure = 0.5 }, old);
        Assert.Equal((PhotoLook.Neutral, false), (old.Look, old.AutoRotate));
    }
}
