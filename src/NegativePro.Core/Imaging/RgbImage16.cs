namespace NegativePro.Core.Imaging;

/// <summary>Describes how the stored 16-bit values relate to linear light.</summary>
public enum TransferFunction
{
    Linear,
    /// <summary>LibRaw default output curve (BT.709: power 0.45, toe slope 4.5).</summary>
    Bt709,
    Srgb,
}

/// <summary>
/// Interleaved 16-bit RGB image (R,G,B,R,G,B…). Immutable by convention: transforms return new instances.
/// </summary>
public sealed class RgbImage16
{
    public RgbImage16(int width, int height, ushort[] data, TransferFunction transfer)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (data.Length != width * height * 3)
            throw new ArgumentException($"Expected {width * height * 3} samples, got {data.Length}.", nameof(data));
        Width = width;
        Height = height;
        Data = data;
        Transfer = transfer;
    }

    public int Width { get; }
    public int Height { get; }
    public ushort[] Data { get; }
    public TransferFunction Transfer { get; }

    /// <summary>Original (full-resolution) pixels per pixel of this image: 1 at full size, larger when downscaled.
    /// Lets spatial filters (sharpening, noise reduction) act the same at every zoom level.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Where this image lies in the whole oriented frame (normalized): <see cref="NormalizedRect.Full"/>
    /// unless it was cut out with <see cref="Crop"/>. Lets layer masks line up in zoomed and cropped renders.</summary>
    public NormalizedRect Region { get; init; } = NormalizedRect.Full;

    /// <summary>Clockwise degrees that turn a camera RAW image upright, as the camera recorded it. Only information:
    /// the pixels are as the sensor lies (see <see cref="Processing.ConversionSettings.AutoRotate"/>).</summary>
    public int SourceRotation { get; init; }

    /// <summary>Same pixels, reinterpreted with another transfer function (no copy).</summary>
    public RgbImage16 WithTransfer(TransferFunction transfer) =>
        transfer == Transfer ? this : new RgbImage16(Width, Height, Data, transfer) { Scale = Scale, Region = Region, SourceRotation = SourceRotation };

    /// <summary>Box-filter downscale so the longest edge is at most <paramref name="maxEdge"/> pixels.</summary>
    public RgbImage16 Downscale(int maxEdge)
    {
        int longest = Math.Max(Width, Height);
        if (longest <= maxEdge) return this;

        int factor = (int)Math.Ceiling(longest / (double)maxEdge);
        int w = Width / factor, h = Height / factor;
        var dst = new ushort[w * h * 3];
        var src = Data;
        int srcW = Width;
        int area = factor * factor;

        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                long r = 0, g = 0, b = 0;
                for (int dy = 0; dy < factor; dy++)
                {
                    int row = ((y * factor + dy) * srcW + x * factor) * 3;
                    for (int dx = 0; dx < factor; dx++)
                    {
                        int i = row + dx * 3;
                        r += src[i]; g += src[i + 1]; b += src[i + 2];
                    }
                }
                int o = (y * w + x) * 3;
                dst[o] = (ushort)(r / area);
                dst[o + 1] = (ushort)(g / area);
                dst[o + 2] = (ushort)(b / area);
            }
        });
        return new RgbImage16(w, h, dst, Transfer) { Scale = Scale * factor, Region = Region, SourceRotation = SourceRotation };
    }

    /// <summary>Rotates clockwise by a multiple of 90° and optionally mirrors horizontally (applied after rotation).</summary>
    public RgbImage16 Orient(int rotationDegrees, bool flipHorizontal)
    {
        int rot = ((rotationDegrees % 360) + 360) % 360;
        if (rot % 90 != 0) throw new ArgumentException("Rotation must be a multiple of 90°.", nameof(rotationDegrees));
        if (rot == 0 && !flipHorizontal) return this;

        bool swap = rot is 90 or 270;
        int w = swap ? Height : Width, h = swap ? Width : Height;
        int sw = Width, sh = Height;
        var dst = new ushort[Data.Length];
        var src = Data;

        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int ox = flipHorizontal ? w - 1 - x : x;
                // (ox, y) in rotated space -> (sx, sy) in source space
                (int sx, int sy) = rot switch
                {
                    90 => (y, sh - 1 - ox),
                    180 => (sw - 1 - ox, sh - 1 - y),
                    270 => (sw - 1 - y, ox),
                    _ => (ox, y),
                };
                int s = (sy * sw + sx) * 3, d = (y * w + x) * 3;
                dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s + 2];
            }
        });
        return new RgbImage16(w, h, dst, Transfer) { Scale = Scale };
    }

    public RgbImage16 Crop(PixelRect rect)
    {
        rect = rect.ClampTo(Width, Height);
        if (rect.X == 0 && rect.Y == 0 && rect.Width == Width && rect.Height == Height) return this;
        var dst = new ushort[rect.Width * rect.Height * 3];
        for (int y = 0; y < rect.Height; y++)
            Array.Copy(Data, ((rect.Y + y) * Width + rect.X) * 3, dst, y * rect.Width * 3, rect.Width * 3);
        var region = new NormalizedRect(
            Region.X + Region.Width * rect.X / Width, Region.Y + Region.Height * rect.Y / Height,
            Region.Width * rect.Width / Width, Region.Height * rect.Height / Height);
        return new RgbImage16(rect.Width, rect.Height, dst, Transfer) { Scale = Scale, Region = region, SourceRotation = SourceRotation };
    }
}

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public PixelRect ClampTo(int width, int height)
    {
        int x = Math.Clamp(X, 0, width - 1), y = Math.Clamp(Y, 0, height - 1);
        int w = Math.Clamp(Width, 1, width - x), h = Math.Clamp(Height, 1, height - y);
        return new PixelRect(x, y, w, h);
    }
}

/// <summary>Rectangle in normalized (0..1) coordinates of the oriented image.</summary>
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public static readonly NormalizedRect Full = new(0, 0, 1, 1);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static NormalizedRect FromPoints(double x1, double y1, double x2, double y2)
    {
        double l = Math.Clamp(Math.Min(x1, x2), 0, 1), r = Math.Clamp(Math.Max(x1, x2), 0, 1);
        double t = Math.Clamp(Math.Min(y1, y2), 0, 1), b = Math.Clamp(Math.Max(y1, y2), 0, 1);
        return new NormalizedRect(l, t, r - l, b - t);
    }

    public NormalizedRect Inset(double fraction) =>
        new(X + Width * fraction, Y + Height * fraction, Width * (1 - 2 * fraction), Height * (1 - 2 * fraction));

    public PixelRect ToPixels(int width, int height) => new PixelRect(
        (int)Math.Round(X * width), (int)Math.Round(Y * height),
        Math.Max(1, (int)Math.Round(Width * width)), Math.Max(1, (int)Math.Round(Height * height))).ClampTo(width, height);
}
