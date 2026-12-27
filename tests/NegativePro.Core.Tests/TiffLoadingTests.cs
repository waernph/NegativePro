using ImageMagick;
using NegativePro.Core.Imaging;
using NegativePro.Core.IO;

namespace NegativePro.Core.Tests;

public class TiffLoadingTests
{
    private static string TempPath(string ext) => Path.Combine(Path.GetTempPath(), $"negpro-{Guid.NewGuid():N}{ext}");

    [Theory]
    [InlineData(8, ColorType.TrueColor, ".tif")]
    [InlineData(16, ColorType.TrueColor, ".TIFF")]
    [InlineData(16, ColorType.Grayscale, ".tif")]
    [InlineData(8, ColorType.Grayscale, ".tif")]
    [InlineData(16, ColorType.TrueColorAlpha, ".tif")]
    public void Loads_ScannerStyleTiffs(int depth, ColorType colorType, string ext)
    {
        var path = TempPath(ext);
        try
        {
            using (var img = new MagickImage(new MagickColor("#C08040"), 64, 48))
            {
                if (colorType == ColorType.TrueColorAlpha) img.Alpha(AlphaAction.Opaque);
                img.ColorType = colorType;
                img.Depth = (uint)depth;
                img.Write(path, MagickFormat.Tiff);
            }

            Assert.True(ImageLoader.IsSupported(path));
            var loaded = ImageLoader.Load(path);
            Assert.Equal(64, loaded.Width);
            Assert.Equal(48, loaded.Height);
            Assert.Equal(64 * 48 * 3, loaded.Data.Length);
            Assert.Equal(TransferFunction.Srgb, loaded.Transfer);
            if (colorType == ColorType.Grayscale)
                Assert.Equal(loaded.Data[0], loaded.Data[2]);
            else
                Assert.True(loaded.Data[0] > loaded.Data[2] + 20000, "Expected orange-ish pixel");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DngAndTiff_AreRecognised()
    {
        Assert.True(ImageLoader.IsRaw("frame.DNG"));
        Assert.True(ImageLoader.IsSupported("scan.TIF"));
        Assert.True(ImageLoader.IsSupported("scan.tiff"));
    }
}

public class InputEncodingTests
{
    [Fact]
    public void LinearOverride_GivesNeutralResult_ForLinearScanReadAsSrgb()
    {
        // A VueScan raw file: linear data in a TIFF that the loader takes for sRGB.
        var linearScan = SyntheticNegative.Create().WithTransfer(TransferFunction.Srgb);
        var settings = Processing.ConversionSettings.Default with { Input = Processing.InputEncoding.Linear, BlackClipPercent = 0, WhiteClipPercent = 0 };

        var prepared = Processing.NegativePipeline.PrepareSource(linearScan, settings);
        Assert.Equal(TransferFunction.Linear, prepared.Transfer);

        var result = Processing.NegativeConverter.Render16(prepared, Processing.NegativeConverter.Analyze(prepared, settings), settings);
        int i = (100 * result.Width + 150) * 3;
        int spread = new[] { result.Data[i], result.Data[i + 1], result.Data[i + 2] }.Max() - new[] { result.Data[i], result.Data[i + 1], result.Data[i + 2] }.Min();
        Assert.InRange(spread, 0, 1000);
    }

    [Fact]
    public void Override_IsIgnoredForCameraRaw()
    {
        var raw = SyntheticNegative.Create().WithTransfer(TransferFunction.Bt709);
        var prepared = Processing.NegativePipeline.PrepareSource(raw, Processing.ConversionSettings.Default with { Input = Processing.InputEncoding.Linear });
        Assert.Equal(TransferFunction.Bt709, prepared.Transfer);
    }
}
