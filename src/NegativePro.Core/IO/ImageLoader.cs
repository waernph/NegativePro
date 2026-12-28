using ImageMagick;
using ImageMagick.Formats;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.IO;

public static class ImageLoader
{
    /// <summary>Camera RAW extensions decoded through LibRaw (Canon EOS R6 produces .CR3).</summary>
    public static readonly IReadOnlySet<string> RawExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cr3", ".cr2", ".crw", ".dng", ".nef", ".arw", ".raf", ".orf", ".rw2", ".pef",
    };

    public static readonly IReadOnlySet<string> RasterExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".tif", ".tiff", ".png", ".jpg", ".jpeg",
    };

    public static bool IsSupported(string path)
    {
        var ext = Path.GetExtension(path);
        return RawExtensions.Contains(ext) || RasterExtensions.Contains(ext);
    }

    public static bool IsRaw(string path) => RawExtensions.Contains(Path.GetExtension(path));

    /// <summary>Decodes a file the way images of <paramref name="kind"/> need it (see <see cref="Load"/>).</summary>
    public static RgbImage16 Load(string path, FilmKind kind, CancellationToken cancellationToken = default) =>
        Load(path, cancellationToken, cameraWhiteBalance: kind == FilmKind.Digital);

    /// <summary>
    /// Decodes a file to 16-bit RGB. RAW files are demosaiced without auto-brightening and, for film, without
    /// camera/auto white balance, so the film base is not clipped and the orange mask is preserved for the
    /// converter. Digital photos use the white balance the camera recorded (<paramref name="cameraWhiteBalance"/>).
    /// </summary>
    public static RgbImage16 Load(string path, CancellationToken cancellationToken = default, bool cameraWhiteBalance = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool raw = IsRaw(path);
        var settings = new MagickReadSettings();
        if (raw)
        {
            settings.SetDefines(new DngReadDefines
            {
                UseCameraWhiteBalance = cameraWhiteBalance,
                UseAutoWhiteBalance = false,
                DisableAutoBrightness = true,
                OutputColor = DngOutputColor.SRGB,
                InterpolationQuality = DngInterpolation.Ahd,
            });
        }

        using var image = new MagickImage(path, settings);
        cancellationToken.ThrowIfCancellationRequested();

        if (!raw)
            image.AutoOrient();
        if (image.ColorSpace != ColorSpace.sRGB && image.ColorSpace != ColorSpace.RGB)
            image.ColorSpace = ColorSpace.sRGB;

        using var pixels = image.GetPixelsUnsafe();
        var data = pixels.ToShortArray(PixelMapping.RGB)
                   ?? throw new InvalidDataException($"Could not read pixels from '{path}'.");

        // LibRaw's default output curve is BT.709; ordinary scans/TIFFs are sRGB (or linear when tagged so).
        var transfer = raw ? TransferFunction.Bt709
            : image.ColorSpace == ColorSpace.RGB ? TransferFunction.Linear : TransferFunction.Srgb;

        return new RgbImage16((int)image.Width, (int)image.Height, data, transfer)
        {
            SourceRotation = !raw ? 0 : image.Orientation switch
            {
                Orientation.RightTop => 90,
                Orientation.BottomRight => 180,
                Orientation.LeftBottom => 270,
                _ => 0,
            },
        };
    }
}
