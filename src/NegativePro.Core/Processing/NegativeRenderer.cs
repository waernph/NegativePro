using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// A prepared conversion for one set of settings and levels. Building it computes the lookup tables once;
/// rendering any region (whole preview, zoomed detail, loupe) is then cheap. Immutable and thread-safe.
/// </summary>
public sealed class NegativeRenderer
{
    private const int Encode8Size = 4096;
    private const int Encode16Size = 65535;

    private readonly float[][] _channelLuts;
    private readonly float[] _tone;
    private readonly float _contrast, _saturation;
    private readonly bool _blackAndWhite;
    private readonly Lazy<float[]> _encode8, _encode16;
    private readonly byte[]? _passthrough;   // code value → display byte, for "original" view
    private readonly CurveLuts? _curves;     // null = no curves
    private readonly ColorGrading? _grading; // null = no colour balance / selective colour
    private readonly LayerCompositor? _layers; // null = no adjustment layers
    private readonly FilmGrain? _grain;      // null = no added film grain
    private readonly DetailFilter? _detail;  // null = no sharpening / noise reduction
    private readonly float[]? _matrix;       // film calibration colour matrix (linear light), null = none
    private readonly float _span;            // calibrated levels range (log10 units)

    private NegativeRenderer(TransferFunction transfer)
    {
        Transfer = transfer;
        Levels = new FilmLevels(new Rgb(1, 1, 1), Rgb.Zero, new Rgb(1, 1, 1));
        _channelLuts = [];
        _tone = [];
        _encode8 = _encode16 = new(() => []);
        var lin = ColorMath.BuildLinearizationLut(transfer);
        _passthrough = new byte[65536];
        for (int v = 0; v < _passthrough.Length; v++)
            _passthrough[v] = (byte)Math.Round(ColorMath.LinearToSrgb(lin[v]) * 255);
    }

    /// <summary>
    /// A renderer that shows the input as it is (no inversion, levels or adjustments), only converted to sRGB
    /// for display. Used for the "original" view, e.g. to pick the film base on the orange negative.
    /// </summary>
    public static NegativeRenderer Original(TransferFunction transfer) => new(transfer);

    public bool IsOriginal => _passthrough is not null;

    public NegativeRenderer(TransferFunction transfer, FilmLevels levels, ConversionSettings settings)
    {
        settings = settings.Effective();
        Transfer = transfer;
        Levels = levels;
        _channelLuts = NegativeConverter.BuildChannelLuts(transfer, levels, settings);
        _tone = NegativeConverter.BuildToneLut(settings.Exposure, settings.Kind, settings.Look);
        _contrast = (float)settings.Contrast;
        _blackAndWhite = settings.Kind == FilmKind.BlackAndWhite;
        _saturation = _blackAndWhite ? 0f : (float)settings.Saturation;
        _encode8 = new(() => NegativeConverter.BuildSrgbEncodeLut(Encode8Size, settings));
        _encode16 = new(() => NegativeConverter.BuildSrgbEncodeLut(Encode16Size, settings));
        _curves = CurveLuts.Create(settings.Curves);
        _grading = ColorGrading.Create(settings);
        _layers = LayerCompositor.Create(settings);
        _grain = FilmGrain.Create(settings);
        _detail = DetailFilter.Create(settings);
        if (NegativeConverter.Calibrated(settings) is { } calibration)
        {
            _matrix = [.. calibration.Matrix.Select(v => (float)v)];
            _span = (float)(levels.DMax.R - levels.DMin.R);
        }
    }

    /// <summary>A copy that shares every table but takes the adjustment layers and film grain from
    /// <paramref name="settings"/>. Cheap: changing a layer (or painting its mask) or the grain does not rebuild the conversion.</summary>
    public NegativeRenderer WithLayers(ConversionSettings settings)
    {
        settings = settings.Effective();
        return new(this, LayerCompositor.Create(settings), FilmGrain.Create(settings));
    }

    private NegativeRenderer(NegativeRenderer other, LayerCompositor? layers, FilmGrain? grain)
    {
        Transfer = other.Transfer;
        Levels = other.Levels;
        _channelLuts = other._channelLuts;
        _tone = other._tone;
        _contrast = other._contrast;
        _saturation = other._saturation;
        _blackAndWhite = other._blackAndWhite;
        _encode8 = other._encode8;
        _encode16 = other._encode16;
        _passthrough = other._passthrough;
        _curves = other._curves;
        _grading = other._grading;
        _detail = other._detail;
        _matrix = other._matrix;
        _span = other._span;
        _layers = layers;
        _grain = grain;
    }

    public TransferFunction Transfer { get; }
    public FilmLevels Levels { get; }

    /// <summary>Renders <paramref name="area"/> of <paramref name="image"/> into a BGRA8888 buffer, starting at
    /// pixel (<paramref name="destX"/>, <paramref name="destY"/>) of the destination.</summary>
    public void RenderBgra(RgbImage16 image, PixelRect area, byte[] destination, int stride, int destX = 0, int destY = 0)
    {
        CheckTransfer(image);
        if (destination.Length < stride * (destY + area.Height) || stride < (destX + area.Width) * 4)
            throw new ArgumentException("Destination buffer too small.", nameof(destination));

        if (_passthrough is { } pass)
        {
            RenderPassthrough(image, area.ClampTo(image.Width, image.Height), pass, destination, stride, destX, destY);
            return;
        }

        RenderDisplay(image, area, _encode8.Value, Encode8Size, (row, width, buf) =>
        {
            int o = (destY + row) * stride + destX * 4;
            for (int x = 0; x < width; x++, o += 4)
            {
                destination[o + 2] = (byte)(buf[x * 3] * 255f + 0.5f);
                destination[o + 1] = (byte)(buf[x * 3 + 1] * 255f + 0.5f);
                destination[o] = (byte)(buf[x * 3 + 2] * 255f + 0.5f);
                destination[o + 3] = 255;
            }
        });
    }

    private static void RenderPassthrough(RgbImage16 image, PixelRect area, byte[] lut, byte[] destination, int stride, int destX, int destY)
    {
        var src = image.Data;
        int w = image.Width;
        Parallel.For(0, area.Height, row =>
        {
            int i = ((area.Y + row) * w + area.X) * 3;
            int o = (destY + row) * stride + destX * 4;
            for (int x = 0; x < area.Width; x++, i += 3, o += 4)
            {
                destination[o + 2] = lut[src[i]];
                destination[o + 1] = lut[src[i + 1]];
                destination[o] = lut[src[i + 2]];
                destination[o + 3] = 255;
            }
        });
    }

    /// <summary>Renders <paramref name="area"/> to a 16-bit sRGB-encoded image.</summary>
    public RgbImage16 Render16(RgbImage16 image, PixelRect area)
    {
        CheckTransfer(image);
        if (IsOriginal) throw new InvalidOperationException("The original view is for display only.");
        area = area.ClampTo(image.Width, image.Height);
        var dst = new ushort[area.Width * area.Height * 3];
        RenderDisplay(image, area, _encode16.Value, Encode16Size, (row, width, buf) =>
        {
            int o = row * width * 3;
            for (int k = 0; k < width * 3; k++)
                dst[o + k] = (ushort)(buf[k] * 65535f + 0.5f);
        });
        return new RgbImage16(area.Width, area.Height, dst, TransferFunction.Srgb);
    }

    /// <summary>The adjustment layers of these settings (null = none), for <see cref="CompositeBgra"/>.</summary>
    public LayerCompositor? Layers => _layers;

    /// <summary>The film grain of these settings (null = none), for <see cref="CompositeBgra"/>.</summary>
    public FilmGrain? Grain => _grain;

    /// <summary>
    /// The display values (r, g, b interleaved, 0..1) of <paramref name="area"/> <em>without</em> the adjustment
    /// layers and film grain. The preview keeps them, so that painting a mask only has to put the layers on top again.
    /// </summary>
    public float[] RenderBackground(RgbImage16 image, PixelRect area)
    {
        CheckTransfer(image);
        if (IsOriginal) throw new InvalidOperationException("The original view has no background render.");
        area = area.ClampTo(image.Width, image.Height);
        var result = new float[area.Width * area.Height * 3];
        RenderDisplay(image, area, _encode8.Value, Encode8Size,
            (row, width, buf) => Array.Copy(buf, 0, result, row * width * 3, width * 3), withLayers: false);
        return result;
    }

    /// <summary>
    /// Puts <paramref name="layers"/> and then <paramref name="grain"/> on top of a background from <see cref="RenderBackground"/> (same image and
    /// area) and writes BGRA to <paramref name="destination"/> (top-left at pixel 0, 0).
    /// </summary>
    public static void CompositeBgra(RgbImage16 image, PixelRect area, float[] background, LayerCompositor? layers,
                                     byte[] destination, int stride, FilmGrain? grain = null) =>
        CompositeBgra(image, area, background, layers, destination, stride, area, grain);

    /// <summary>
    /// As <see cref="CompositeBgra(RgbImage16, PixelRect, float[], LayerCompositor?, byte[], int, FilmGrain?)"/>, but only for
    /// <paramref name="part"/> of the area (image pixels); the rest of the destination is left as it is. Used while
    /// painting: only the pixels around the brush change.
    /// </summary>
    public static void CompositeBgra(RgbImage16 image, PixelRect area, float[] background, LayerCompositor? layers,
                                     byte[] destination, int stride, PixelRect part, FilmGrain? grain = null)
    {
        area = area.ClampTo(image.Width, image.Height);
        int px0 = Math.Max(area.X, part.X), py0 = Math.Max(area.Y, part.Y);
        int px1 = Math.Min(area.X + area.Width, part.X + part.Width), py1 = Math.Min(area.Y + area.Height, part.Y + part.Height);
        if (px1 <= px0 || py1 <= py0) return;
        part = new PixelRect(px0, py0, px1 - px0, py1 - py0);
        var masks = layers?.Masks(image, part);
        var grainField = grain?.For(image);
        int width = part.Width, areaWidth = area.Width;
        Parallel.For(0, part.Height, () => new float[width * 3], (row, _, buf) =>
        {
            int ay = part.Y - area.Y + row, ax = part.X - area.X;
            Array.Copy(background, (ay * areaWidth + ax) * 3, buf, 0, width * 3);
            if (masks is not null) layers!.ApplyRow(masks, row, width, buf);
            grainField?.ApplyRow(part.X, part.Y + row, width, buf);
            int o = ay * stride + ax * 4;
            for (int x = 0; x < width; x++, o += 4)
            {
                destination[o + 2] = (byte)(buf[x * 3] * 255f + 0.5f);
                destination[o + 1] = (byte)(buf[x * 3 + 1] * 255f + 0.5f);
                destination[o] = (byte)(buf[x * 3 + 2] * 255f + 0.5f);
                destination[o + 3] = 255;
            }
            return buf;
        }, _ => { });
    }

    /// <summary>Areas larger than this put the adjustment layers on in bands (their masks need memory per pixel).</summary>
    private const long LayerBandPixels = 8_000_000;

    /// <summary>
    /// Renders to display values (sRGB-encoded, curves applied, 0..1), then sharpening / noise reduction, then the
    /// adjustment layers and last the film grain. The sink gets each output row (relative to <paramref name="area"/>), possibly from
    /// several threads.
    /// </summary>
    private void RenderDisplay(RgbImage16 image, PixelRect area, float[] enc, int encSize, Action<int, int, float[]> sink,
                               bool withLayers = true)
    {
        var curves = _curves;
        var grading = _grading;
        var layers = withLayers ? _layers : null;
        void Encode(float[] buf, int width)
        {
            for (int k = 0; k < width * 3; k += 3)
            {
                float r = enc[(int)(buf[k] * encSize)], g = enc[(int)(buf[k + 1] * encSize)], b = enc[(int)(buf[k + 2] * encSize)];
                grading?.Apply(ref r, ref g, ref b);
                curves?.Apply(ref r, ref g, ref b);
                buf[k] = r; buf[k + 1] = g; buf[k + 2] = b;
            }
        }

        area = area.ClampTo(image.Width, image.Height);
        if (withLayers && _grain?.For(image) is { } grain)
        {
            var output = sink;
            sink = (row, width, buf) =>
            {
                grain.ApplyRow(area.X, area.Y + row, width, buf);
                output(row, width, buf);
            };
        }
        if (_detail is not { } detail)
        {
            if (layers is null || (long)area.Width * area.Height <= LayerBandPixels)
            {
                var masks = layers?.Masks(image, area);
                Render(image, area, (row, width, buf) =>
                {
                    Encode(buf, width);
                    if (masks is not null) layers!.ApplyRow(masks, row, width, buf);
                    sink(row, width, buf);
                });
                return;
            }
            const int LayerBand = 512;
            for (int y0 = 0; y0 < area.Height; y0 += LayerBand)
            {
                var band = new PixelRect(area.X, area.Y + y0, area.Width, Math.Min(LayerBand, area.Height - y0));
                var masks = layers.Masks(image, band);
                int offset = y0;
                Render(image, band, (row, width, buf) =>
                {
                    Encode(buf, width);
                    layers.ApplyRow(masks, row, width, buf);
                    sink(offset + row, width, buf);
                });
            }
            return;
        }

        // Spatial filters: work in horizontal bands (bounded memory for 50 MP exports), each rendered with a
        // margin of real neighbouring pixels so band and tile edges look like the inside.
        double scale = image.Scale;
        int margin = detail.Margin(scale);
        const int Band = 384;
        int ex0 = Math.Max(0, area.X - margin), ex1 = Math.Min(image.Width, area.X + area.Width + margin), w = ex1 - ex0;
        int planeSize = w * Math.Min(image.Height, Math.Min(Band, area.Height) + 2 * margin);
        // Planes and scratch are reused for every band of this call (renderers are shared between threads).
        var yPlane = new float[planeSize];
        var cbPlane = new float[planeSize];
        var crPlane = new float[planeSize];
        float[][] scratch = [new float[planeSize], new float[planeSize], new float[planeSize]];
        for (int y0 = 0; y0 < area.Height; y0 += Band)
        {
            int bandHeight = Math.Min(Band, area.Height - y0);
            int ey0 = Math.Max(0, area.Y + y0 - margin), ey1 = Math.Min(image.Height, area.Y + y0 + bandHeight + margin);
            int h = ey1 - ey0;

            var bandArea = new PixelRect(ex0, ey0, w, h);
            // The layers go on after the spatial filters, on the output rows of this band only.
            var bandMasks = layers?.Masks(image, new PixelRect(area.X, area.Y + y0, area.Width, bandHeight));
            Render(image, bandArea, (row, width, buf) =>
            {
                Encode(buf, width);
                for (int x = 0, i = row * w; x < width; x++, i++)
                {
                    float r = buf[x * 3], g = buf[x * 3 + 1], b = buf[x * 3 + 2];
                    float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    yPlane[i] = luma; cbPlane[i] = b - luma; crPlane[i] = r - luma;
                }
            });

            detail.Apply(yPlane, cbPlane, crPlane, w, h, scale, scratch);

            int offX = area.X - ex0, offY = area.Y + y0 - ey0, outWidth = area.Width;
            Parallel.For(0, bandHeight, () => new float[outWidth * 3], (row, _, buf) =>
            {
                for (int x = 0, i = (offY + row) * w + offX; x < outWidth; x++, i++)
                {
                    float luma = yPlane[i], r = luma + crPlane[i], b = luma + cbPlane[i];
                    float g = (luma - 0.2126f * r - 0.0722f * b) / 0.7152f;
                    buf[x * 3] = Math.Clamp(r, 0f, 1f);
                    buf[x * 3 + 1] = Math.Clamp(g, 0f, 1f);
                    buf[x * 3 + 2] = Math.Clamp(b, 0f, 1f);
                }
                if (bandMasks is not null) layers!.ApplyRow(bandMasks, row, outWidth, buf);
                sink(y0 + row, outWidth, buf);
                return buf;
            }, _ => { });
        }
    }

    private void CheckTransfer(RgbImage16 image)
    {
        if (image.Transfer != Transfer)
            throw new ArgumentException($"Renderer was built for {Transfer} input, image is {image.Transfer}.", nameof(image));
    }

    private void Render(RgbImage16 image, PixelRect area, Action<int, int, float[]> rowSink)
    {
        area = area.ClampTo(image.Width, image.Height);
        var luts = _channelLuts;
        var tone = _tone;
        float contrast = _contrast, sat = _saturation;
        bool bw = _blackAndWhite;
        var matrix = _matrix;
        float span = _span;
        const float toneMin = NegativeConverter.ToneMin;
        const int toneSize = NegativeConverter.ToneLutSize;
        const float toneScale = toneSize / (NegativeConverter.ToneMax - NegativeConverter.ToneMin);
        var src = image.Data;
        int w = image.Width;

        Parallel.For(0, area.Height, () => new float[area.Width * 3], (row, _, buffer) =>
        {
            int y = area.Y + row;
            for (int x = 0; x < area.Width; x++)
            {
                int i = (y * w + area.X + x) * 3;
                float n0 = luts[0][src[i]], n1 = luts[1][src[i + 1]], n2 = luts[2][src[i + 2]];
                if (bw) n0 = n1 = n2 = (n0 + n1 + n2) / 3f;
                if (matrix is not null)
                {
                    // Calibration matrix on (relative) linear exposure, then back to normalized log values.
                    float e0 = MathF.Pow(10f, n0 * span), e1 = MathF.Pow(10f, n1 * span), e2 = MathF.Pow(10f, n2 * span);
                    float m0 = matrix[0] * e0 + matrix[1] * e1 + matrix[2] * e2;
                    float m1 = matrix[3] * e0 + matrix[4] * e1 + matrix[5] * e2;
                    float m2 = matrix[6] * e0 + matrix[7] * e1 + matrix[8] * e2;
                    n0 = MathF.Log10(MathF.Max(m0, 1e-4f)) / span;
                    n1 = MathF.Log10(MathF.Max(m1, 1e-4f)) / span;
                    n2 = MathF.Log10(MathF.Max(m2, 1e-4f)) / span;
                }

                float r = Tone(n0), g = Tone(n1), b = Tone(n2);

                if (sat != 1f)
                {
                    float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    r = luma + (r - luma) * sat;
                    g = luma + (g - luma) * sat;
                    b = luma + (b - luma) * sat;
                }

                int o = x * 3;
                buffer[o] = Math.Clamp(r, 0f, 1f);
                buffer[o + 1] = Math.Clamp(g, 0f, 1f);
                buffer[o + 2] = Math.Clamp(b, 0f, 1f);
            }
            rowSink(row, area.Width, buffer);
            return buffer;
        }, _ => { });

        float Tone(float n)
        {
            float m = 0.5f + (n - 0.5f) * contrast;
            float idx = (m - toneMin) * toneScale;
            if (idx <= 0) return tone[0];
            if (idx >= toneSize) return tone[toneSize];
            int k = (int)idx;
            float f = idx - k;
            return tone[k] + (tone[k + 1] - tone[k]) * f;
        }
    }
}
