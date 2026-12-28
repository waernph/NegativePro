using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// Converts camera-scanned film negatives to positives.
///
/// Pipeline per channel c:
///   lin     = linearize(code value)
///   T       = lin / base_c                 (transmittance relative to film base → removes orange mask)
///   D       = -log10(T)                    (density above base; ~ proportional to log scene exposure)
///   n       = (D - Dmin_c) / (Dmax_c - Dmin_c) + offset_c     (per-channel levels → neutral greys)
///   m       = 0.5 + (n - 0.5) * contrast
///   out     = (10^(m·R) - 1) / (10^R - 1) · 2^exposure       (log → linear)
/// then saturation in linear light and sRGB encoding.
/// </summary>
public static class NegativeConverter
{
    /// <summary>
    /// Scene log10 range mapped between black and white point (~4.7 stops). Chosen so that the middle of the
    /// negative's density range lands near 18 % grey (display ≈ 0.45), as a correctly exposed print would.
    /// </summary>
    public const double LogRange = 1.4;

    private const double MaxDensity = 4.0;
    private const int HistogramBins = 4000;
    private const double AnalysisInset = 0.04;

    /// <summary>
    /// Digital photos: log10 range of the normalized value n around 18 % grey (12 stops). With the fixed
    /// <see cref="DigitalLevels"/> n = 0.5 + log10(linear / 0.18) / DigitalLogRange, so contrast pivots on mid
    /// grey and the default settings reproduce the input exactly.
    /// </summary>
    public const double DigitalLogRange = 3.6;
    internal const double MidGrey = 0.18;

    /// <summary>Fixed levels for digital photos (no film base, no auto levels).</summary>
    public static FilmLevels DigitalLevels { get; } = CreateDigitalLevels();

    private static FilmLevels CreateDigitalLevels()
    {
        double mid = MaxDensity + Math.Log10(MidGrey);
        double lo = mid - 0.5 * DigitalLogRange, hi = mid + 0.5 * DigitalLogRange;
        return new FilmLevels(new Rgb(1, 1, 1), new Rgb(lo, lo, lo), new Rgb(hi, hi, hi));
    }

    // Tone LUT domain for m (normalized log value after contrast).
    internal const float ToneMin = -1.5f, ToneMax = 2.5f;
    internal const int ToneLutSize = 16384;

    #region Analysis

    /// <summary>Mean linear RGB inside <paramref name="area"/>: use on a patch of unexposed film (rebate between frames).</summary>
    public static Rgb MeasureFilmBase(RgbImage16 image, NormalizedRect area)
    {
        var lut = ColorMath.BuildLinearizationLut(image.Transfer);
        var px = area.ToPixels(image.Width, image.Height);
        double r = 0, g = 0, b = 0;
        long n = 0;
        for (int y = px.Y; y < px.Y + px.Height; y++)
        for (int x = px.X; x < px.X + px.Width; x++)
        {
            int i = (y * image.Width + x) * 3;
            r += lut[image.Data[i]]; g += lut[image.Data[i + 1]]; b += lut[image.Data[i + 2]];
            n++;
        }
        return new Rgb(Math.Max(r / n, 1e-6), Math.Max(g / n, 1e-6), Math.Max(b / n, 1e-6));
    }

    /// <summary>Finds film base and per-channel density range of the (oriented) image inside its crop.</summary>
    public static FilmLevels Analyze(RgbImage16 image, ConversionSettings settings)
    {
        settings = settings.Effective();
        if (settings.Kind == FilmKind.Digital) return DigitalLevels;
        if (settings.LockedLevels is { } locked) return locked;

        var lut = ColorMath.BuildLinearizationLut(image.Transfer);
        var region = settings.Crop.Inset(AnalysisInset).ToPixels(image.Width, image.Height);

        Rgb filmBase = settings.FilmBase ?? EstimateBase(image, lut, region, settings.Kind);

        var hist = new long[3, HistogramBins];
        long count = 0;
        double[] baseArr = [filmBase.R, filmBase.G, filmBase.B];
        var calibration = Calibrated(settings);
        // Sample on a grid to keep analysis fast on full-resolution input.
        int step = Math.Max(1, (int)Math.Sqrt((double)region.Width * region.Height / 1_500_000));
        for (int y = region.Y; y < region.Y + region.Height; y += step)
        for (int x = region.X; x < region.X + region.Width; x += step)
        {
            int i = (y * image.Width + x) * 3;
            for (int c = 0; c < 3; c++)
            {
                double d = Density(lut[image.Data[i + c]], baseArr[c], settings.Kind);
                if (calibration is not null) d = calibration.Evaluate(c, d);
                int bin = Math.Clamp((int)(d / MaxDensity * HistogramBins), 0, HistogramBins - 1);
                hist[c, bin]++;
            }
            count++;
        }

        double lowQ = Math.Clamp(settings.BlackClipPercent, 0, 49) / 100.0;
        double highQ = 1 - Math.Clamp(settings.WhiteClipPercent, 0, 49) / 100.0;
        var dmin = new double[3];
        var dmax = new double[3];
        for (int c = 0; c < 3; c++)
        {
            dmin[c] = Percentile(hist, c, count, lowQ);
            dmax[c] = Percentile(hist, c, count, highQ);
            if (dmax[c] - dmin[c] < 0.02) dmax[c] = dmin[c] + 0.02;
        }

        if (settings.Kind == FilmKind.BlackAndWhite || calibration is not null)
        {
            // B&W, and calibrated film (whose greys are already equal in R, G and B): one range for all channels.
            // Keep channels locked together so the B&W tone curve is identical in R, G and B.
            double lo = dmin.Average(), hi = dmax.Average();
            dmin = [lo, lo, lo];
            dmax = [hi, hi, hi];
        }

        return new FilmLevels(filmBase, new Rgb(dmin[0], dmin[1], dmin[2]), new Rgb(dmax[0], dmax[1], dmax[2]));
    }

    /// <summary>
    /// Returns a <see cref="ConversionSettings.Balance"/> that makes the given area neutral grey.
    /// </summary>
    public static Rgb ComputeNeutralBalance(RgbImage16 image, FilmLevels levels, ConversionSettings settings, NormalizedRect area)
    {
        var lut = ColorMath.BuildLinearizationLut(image.Transfer);
        var px = area.ToPixels(image.Width, image.Height);
        var sum = new double[3];
        long n = 0;
        for (int y = px.Y; y < px.Y + px.Height; y++)
        for (int x = px.X; x < px.X + px.Width; x++)
        {
            int i = (y * image.Width + x) * 3;
            for (int c = 0; c < 3; c++)
                sum[c] += Normalize(lut[image.Data[i + c]], levels, c, settings.Kind, Calibrated(settings));
            n++;
        }
        var mean = sum.Select(s => s / n).ToArray();
        double target = mean.Average();
        return new Rgb(target - mean[0], target - mean[1], target - mean[2]);
    }

    private static Rgb EstimateBase(RgbImage16 image, float[] lut, PixelRect region, FilmKind kind)
    {
        if (kind == FilmKind.Positive) return new Rgb(1, 1, 1);

        // The film base is the least dense (brightest) part of a negative: take a high percentile per channel.
        const int bins = 65536;
        var hist = new long[3, bins];
        long count = 0;
        int step = Math.Max(1, (int)Math.Sqrt((double)region.Width * region.Height / 1_000_000));
        for (int y = region.Y; y < region.Y + region.Height; y += step)
        for (int x = region.X; x < region.X + region.Width; x += step)
        {
            int i = (y * image.Width + x) * 3;
            hist[0, image.Data[i]]++;
            hist[1, image.Data[i + 1]]++;
            hist[2, image.Data[i + 2]]++;
            count++;
        }

        var result = new double[3];
        for (int c = 0; c < 3; c++)
        {
            long target = (long)(count * 0.998), acc = 0;
            int v = bins - 1;
            for (int k = 0; k < bins; k++)
            {
                acc += hist[c, k];
                if (acc >= target) { v = k; break; }
            }
            result[c] = Math.Max(lut[v], 1e-6);
        }
        return new Rgb(result[0], result[1], result[2]);
    }

    private static double Percentile(long[,] hist, int c, long count, double q)
    {
        double target = count * q;
        long acc = 0;
        for (int k = 0; k < HistogramBins; k++)
        {
            acc += hist[c, k];
            if (acc > 0 && acc >= target) return (k + 0.5) / HistogramBins * MaxDensity;
        }
        return MaxDensity;
    }

    #endregion

    #region Per-pixel math

    /// <summary>Density of a linear value relative to the film base. For positives, returns "inverted" density so
    /// that the same normalization yields white for bright values.</summary>
    internal static double Density(double linear, double baseValue, FilmKind kind)
    {
        double t = Math.Clamp(linear / baseValue, 1e-6, 1.0);
        double d = -Math.Log10(t);
        return kind is FilmKind.Positive or FilmKind.Digital ? MaxDensity - d : d;
    }

    /// <summary>The calibration, when it applies (colour negatives only).</summary>
    internal static FilmCalibration? Calibrated(ConversionSettings s) => s.Kind == FilmKind.Color ? s.Calibration : null;

    internal static double Normalize(double linear, FilmLevels levels, int c, FilmKind kind, FilmCalibration? calibration = null)
    {
        double d = Density(linear, levels.Base[c], kind);
        if (calibration is not null) d = calibration.Evaluate(c, d);
        return (d - levels.DMin[c]) / (levels.DMax[c] - levels.DMin[c]);
    }

    /// <summary>Builds per-channel tables code value → normalized log value n (including colour offsets).</summary>
    internal static float[][] BuildChannelLuts(TransferFunction tf, FilmLevels levels, ConversionSettings s)
    {
        var lin = ColorMath.BuildLinearizationLut(tf);
        bool color = s.Kind != FilmKind.BlackAndWhite;
        // Offsets in normalized log space: warmer = more red, less blue; positive tint = less green (magenta).
        double[] offsets = color
            ? [s.Balance.R + s.Temperature * 0.1, s.Balance.G - s.Tint * 0.1, s.Balance.B - s.Temperature * 0.1]
            : [0, 0, 0];

        var calibration = Calibrated(s);
        var luts = new float[3][];
        Parallel.For(0, 3, c =>
        {
            var lut = new float[65536];
            for (int v = 0; v < lut.Length; v++)
                lut[v] = (float)(Normalize(lin[v], levels, c, s.Kind, calibration) + offsets[c]);
            luts[c] = lut;
        });
        return luts;
    }

    /// <summary>Table m → linear output light, including exposure.</summary>
    internal static float[] BuildToneLut(double exposure, FilmKind kind = FilmKind.Color, PhotoLook look = PhotoLook.Neutral)
    {
        var lut = new float[ToneLutSize + 1];
        if (kind == FilmKind.Digital)
        {
            // Inverse of the digital normalization: identity at default settings (then the camera curve, if chosen), hard clip at white.
            double digitalGain = MidGrey * Math.Pow(2, exposure);
            for (int i = 0; i <= ToneLutSize; i++)
            {
                double m = ToneMin + (ToneMax - ToneMin) * i / ToneLutSize;
                double linear = Math.Min(1.0, digitalGain * Math.Pow(10, (m - 0.5) * DigitalLogRange));
                lut[i] = (float)(look == PhotoLook.Standard ? CameraCurve.Apply(linear) : linear);
            }
            return lut;
        }
        double denom = Math.Pow(10, LogRange) - 1;
        double gain = Math.Pow(2, exposure);
        for (int i = 0; i <= ToneLutSize; i++)
        {
            double m = ToneMin + (ToneMax - ToneMin) * i / ToneLutSize;
            double lin = (Math.Pow(10, m * LogRange) - 1) / denom * gain;
            lin = SoftClip(lin);
            lut[i] = (float)lin;
        }
        return lut;
    }

    /// <summary>Gentle highlight shoulder above 0.8 instead of a hard clip.</summary>
    private static double SoftClip(double x)
    {
        if (x <= 0) return 0;
        const double knee = 0.8;
        if (x <= knee) return x;
        double over = (x - knee) / (1 - knee);
        return knee + (1 - knee) * (1 - Math.Exp(-over));
    }

    /// <summary>Linear → display (sRGB-encoded) table, with the shadows/highlights curve applied.</summary>
    internal static float[] BuildSrgbEncodeLut(int size, ConversionSettings s)
    {
        var lut = new float[size + 1];
        for (int i = 0; i <= size; i++)
            lut[i] = (float)Levels(ShadowsHighlights(ColorMath.LinearToSrgb(i / (double)size), s.Shadows, s.Highlights),
                                   s.BlackPoint, s.WhitePoint);
        return lut;
    }

    /// <summary>
    /// Black and white point on a display value. Inside 0..1 they are input levels: <paramref name="black"/> and
    /// below → 0, <paramref name="white"/> and above → 1, linear between. Beyond, they are output levels: a black
    /// point of −0.1 lifts black to 0.1, a white point of 1.1 lowers white to 0.9.
    /// </summary>
    internal static double Levels(double p, double black, double white)
    {
        black = Math.Clamp(black, ConversionSettings.MinBlackPoint, 0.5);
        white = Math.Clamp(white, 0.5, ConversionSettings.MaxWhitePoint);
        if (black == 0 && white == 1) return p;
        double inBlack = Math.Max(black, 0), inWhite = Math.Min(white, 1);
        double outBlack = Math.Max(-black, 0), outWhite = 1 - Math.Max(white - 1, 0);
        double t = Math.Clamp((p - inBlack) / Math.Max(1e-6, inWhite - inBlack), 0, 1);
        return outBlack + (outWhite - outBlack) * t;
    }

    // Max shift in display value. Keeps the curve monotonic for amounts in [-1, 1]
    // (the steepest slope of the weight functions is 27/4 at the end points).
    private const double ToneAmplitude = 0.14;

    /// <summary>
    /// Global shadows/highlights curve on a display value p (0..1). Shadows act around p≈1/3, highlights around
    /// p≈2/3; black and white points stay fixed.
    /// </summary>
    internal static double ShadowsHighlights(double p, double shadows, double highlights)
    {
        if (shadows == 0 && highlights == 0) return p;
        double ws = 6.75 * p * (1 - p) * (1 - p);
        double wh = 6.75 * p * p * (1 - p);
        return Math.Clamp(p + ToneAmplitude * (Math.Clamp(shadows, -1, 1) * ws + Math.Clamp(highlights, -1, 1) * wh), 0, 1);
    }

    /// <summary>256-bin histograms of the R, G and B display values of a BGRA buffer inside <paramref name="area"/>.</summary>
    public static int[][] HistogramBgra(byte[] bgra, int stride, PixelRect area)
    {
        int[][] hist = [new int[256], new int[256], new int[256]];
        for (int y = area.Y; y < area.Y + area.Height; y++)
        {
            int o = y * stride + area.X * 4;
            for (int x = 0; x < area.Width; x++, o += 4)
            {
                hist[2][bgra[o]]++;
                hist[1][bgra[o + 1]]++;
                hist[0][bgra[o + 2]]++;
            }
        }
        return hist;
    }

    #endregion

    #region Rendering

    /// <summary>Renders the full image into a BGRA8888 buffer (for on-screen preview).</summary>
    public static void RenderBgra(RgbImage16 image, FilmLevels levels, ConversionSettings settings, byte[] destination, int stride) =>
        new NegativeRenderer(image.Transfer, levels, settings)
            .RenderBgra(image, new PixelRect(0, 0, image.Width, image.Height), destination, stride);

    /// <summary>Renders the cropped image to 16-bit sRGB-encoded RGB (for export).</summary>
    public static RgbImage16 Render16(RgbImage16 image, FilmLevels levels, ConversionSettings settings) =>
        new NegativeRenderer(image.Transfer, levels, settings)
            .Render16(image, settings.Crop.ToPixels(image.Width, image.Height));

    #endregion
}
