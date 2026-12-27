using System.Runtime.InteropServices;
using ImageMagick;
using NegativePro.Core.Imaging;

namespace NegativePro.Core.IO;

public enum ExportFormat
{
    Tiff16,
    Jpeg,
    Png16,
}

public static class ImageExporter
{
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Tiff16 => ".tif",
        ExportFormat.Jpeg => ".jpg",
        ExportFormat.Png16 => ".png",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Writes an sRGB-encoded image to disk with an embedded sRGB ICC profile.</summary>
    public static void Save(RgbImage16 image, string path, ExportFormat format, int jpegQuality = 95)
    {
        if (image.Transfer != TransferFunction.Srgb)
            throw new ArgumentException("Exported images must be sRGB encoded.", nameof(image));

        var bytes = MemoryMarshal.AsBytes(image.Data.AsSpan()).ToArray();
        using var output = new MagickImage();
        output.ReadPixels(bytes, new PixelReadSettings((uint)image.Width, (uint)image.Height, StorageType.Short, PixelMapping.RGB));
        output.ColorSpace = ColorSpace.sRGB;
        output.SetProfile(ColorProfiles.SRGB);

        switch (format)
        {
            case ExportFormat.Tiff16:
                output.Depth = 16;
                output.Settings.Compression = CompressionMethod.Zip;
                output.Write(path, MagickFormat.Tiff);
                break;
            case ExportFormat.Png16:
                output.Depth = 16;
                output.Write(path, MagickFormat.Png48);
                break;
            case ExportFormat.Jpeg:
                output.Depth = 8;
                output.Quality = (uint)Math.Clamp(jpegQuality, 1, 100);
                output.Write(path, MagickFormat.Jpeg);
                break;
        }
    }
}
