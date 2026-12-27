using NegativePro.Core.Imaging;
using NegativePro.Core.IO;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class ImageAndIoTests
{
    private static RgbImage16 Numbered(int w, int h)
    {
        var data = new ushort[w * h * 3];
        for (int i = 0; i < w * h; i++) data[i * 3] = (ushort)i;
        return new RgbImage16(w, h, data, TransferFunction.Linear);
    }

    private static int At(RgbImage16 img, int x, int y) => img.Data[(y * img.Width + x) * 3];

    [Theory]
    [InlineData(90, false, 2, 0)]   // top-left goes to top-right
    [InlineData(180, false, 3, 2)]
    [InlineData(270, false, 0, 3)]
    [InlineData(0, true, 3, 0)]
    public void Orient_MovesTopLeftCorner(int rotation, bool flip, int expectedX, int expectedY)
    {
        var img = Numbered(4, 3);
        var o = img.Orient(rotation, flip);
        Assert.Equal(0, At(o, expectedX, expectedY));
    }

    [Fact]
    public void Downscale_LimitsLongestEdge()
    {
        var img = Numbered(1000, 600).Downscale(250);
        Assert.True(Math.Max(img.Width, img.Height) <= 250);
    }

    [Fact]
    public void Sidecar_RoundTrips()
    {
        var file = Path.Combine(Path.GetTempPath(), $"negpro-{Guid.NewGuid():N}.cr3");
        var settings = ConversionSettings.Default with
        {
            Kind = FilmKind.BlackAndWhite, Rotation = 90, Exposure = 0.5,
            Crop = new NormalizedRect(0.1, 0.2, 0.3, 0.4), FilmBase = new Rgb(0.8, 0.4, 0.2),
            LockedLevels = new FilmLevels(new Rgb(1, 1, 1), new Rgb(0.1, 0.1, 0.1), new Rgb(1, 1, 1)),
        };
        try
        {
            SidecarStore.Save(file, settings);
            Assert.Equal(settings, SidecarStore.TryLoad(file));
        }
        finally
        {
            File.Delete(SidecarStore.PathFor(file));
        }
    }

    [Theory]
    [InlineData(ExportFormat.Tiff16)]
    [InlineData(ExportFormat.Jpeg)]
    [InlineData(ExportFormat.Png16)]
    public void Export_ThenLoad_RoundTrips(ExportFormat format)
    {
        var neg = SyntheticNegative.Create();
        var settings = ConversionSettings.Default;
        var positive = NegativeConverter.Render16(neg, NegativeConverter.Analyze(neg, settings), settings);
        var path = Path.Combine(Path.GetTempPath(), $"negpro-{Guid.NewGuid():N}{ImageExporter.Extension(format)}");
        try
        {
            ImageExporter.Save(positive, path, format);
            var loaded = ImageLoader.Load(path);
            Assert.Equal(positive.Width, loaded.Width);
            Assert.Equal(positive.Height, loaded.Height);
            int i = (50 * positive.Width + 250) * 3 + 1;
            Assert.InRange(Math.Abs(loaded.Data[i] - positive.Data[i]), 0, 800);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
