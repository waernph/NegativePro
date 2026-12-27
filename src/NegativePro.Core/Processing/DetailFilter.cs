namespace NegativePro.Core.Processing;

/// <summary>
/// Sharpening and noise reduction, applied to display values split into luminance (Y) and colour difference
/// (Cb = B − Y, Cr = R − Y). All radii are given in full-resolution pixels and converted with the image scale,
/// so the result matches between the downscaled preview, the zoomed view and the export.
/// </summary>
internal sealed class DetailFilter
{
    private readonly double _sharpen, _radius, _lumaNoise, _colourNoise;

    private DetailFilter(ConversionSettings s)
    {
        _sharpen = Math.Clamp(s.Sharpening, 0, 3);
        _radius = Math.Clamp(s.SharpenRadius, 0.3, 5);
        _lumaNoise = Math.Clamp(s.NoiseReduction, 0, 1);
        _colourNoise = Math.Clamp(s.ColourNoiseReduction, 0, 1);
    }

    /// <summary>Null when the settings do nothing spatial (the common, fast case).</summary>
    public static DetailFilter? Create(ConversionSettings s) =>
        s.Sharpening > 0 || s.NoiseReduction > 0 || s.ColourNoiseReduction > 0 ? new DetailFilter(s) : null;

    // Blur sizes in full-resolution pixels.
    private double ColourSigma => 1 + 7 * _colourNoise;
    private double LumaSigma => 0.6 + 1.8 * _lumaNoise;

    /// <summary>Extra pixels needed around a region so its edges are filtered like the inside.</summary>
    public int Margin(double scale)
    {
        scale = Math.Max(scale, 1e-6);
        int Reach(bool on, double sigma) => on && Blur.Sigma(sigma / scale) ? Blur.Support(sigma / scale) : 0;
        // Luminance noise reduction and sharpening run one after the other on Y, so their reaches add up.
        int colour = Reach(_colourNoise > 0, ColourSigma);
        int luma = Reach(_lumaNoise > 0, LumaSigma) + Reach(_sharpen > 0, _radius);
        return Math.Max(colour, luma) + 1;
    }

    /// <summary>Filters the planes in place. <paramref name="scale"/> = full-resolution pixels per pixel.
    /// The arrays may be longer than width × height (reused between bands); <paramref name="scratch"/> needs three.</summary>
    public void Apply(float[] y, float[] cb, float[] cr, int width, int height, double scale, float[][] scratch)
    {
        float[] blurA = scratch[0], blurB = scratch[1], tmp = scratch[2];
        scale = Math.Max(scale, 1e-6);

        if (_colourNoise > 0 && Blur.Sigma(ColourSigma / scale))
        {
            float blend = (float)Math.Min(1, _colourNoise * 2);
            var bcb = Blur.Gaussian(cb, blurA, tmp, width, height, ColourSigma / scale);
            var bcr = Blur.Gaussian(cr, blurB, tmp, width, height, ColourSigma / scale);
            Parallel.For(0, height, row =>
            {
                for (int i = row * width, end = i + width; i < end; i++)
                {
                    cb[i] += (bcb[i] - cb[i]) * blend;
                    cr[i] += (bcr[i] - cr[i]) * blend;
                }
            });
        }

        if (_lumaNoise > 0 && Blur.Sigma(LumaSigma / scale))
        {
            // Edge-aware smoothing: move towards the blurred value only where it is close (grain/noise),
            // keep real edges where the blurred value differs a lot.
            var blurred = Blur.Gaussian(y, blurA, tmp, width, height, LumaSigma / scale);
            float threshold = (float)(0.015 + 0.075 * _lumaNoise);
            float amount = (float)Math.Min(1, 0.4 + _lumaNoise);
            Parallel.For(0, height, row =>
            {
                for (int i = row * width, end = i + width; i < end; i++)
                {
                    float d = blurred[i] - y[i];
                    float q = d / threshold;
                    y[i] += d * amount * MathF.Exp(-q * q);
                }
            });
        }

        if (_sharpen > 0 && Blur.Sigma(_radius / scale))
        {
            // Unsharp mask on luminance only, so colour edges don't get coloured halos.
            var blurred = Blur.Gaussian(y, blurA, tmp, width, height, _radius / scale);
            float amount = (float)_sharpen;
            Parallel.For(0, height, row =>
            {
                for (int i = row * width, end = i + width; i < end; i++)
                    y[i] += (y[i] - blurred[i]) * amount;
            });
        }
    }
}

/// <summary>Fast Gaussian approximation: three successive box blurs, edges clamped.</summary>
internal static class Blur
{
    /// <summary>Below this the blur would be a no-op at this scale (e.g. sharpening seen in a small preview).</summary>
    public static bool Sigma(double sigma) => sigma >= 0.25;

    /// <summary>Blurs the first width × height values of <paramref name="src"/> into <paramref name="dst"/>
    /// (returned), using <paramref name="tmp"/> as scratch. <paramref name="src"/> is not changed.</summary>
    public static float[] Gaussian(float[] src, float[] dst, float[] tmp, int width, int height, double sigma)
    {
        Array.Copy(src, dst, width * height);
        foreach (int r in BoxRadii(sigma))
        {
            Horizontal(dst, tmp, width, height, r);
            Vertical(tmp, dst, width, height, r);
        }
        return dst;
    }

    /// <summary>How far (in pixels, per axis) a value can travel through <see cref="Gaussian"/>.</summary>
    public static int Support(double sigma) => BoxRadii(sigma).Sum();

    private static int[] BoxRadii(double sigma)
    {
        const int n = 3;
        double wIdeal = Math.Sqrt(12 * sigma * sigma / n + 1);
        int wl = (int)Math.Floor(wIdeal);
        if (wl % 2 == 0) wl--;
        int wu = wl + 2;
        double mIdeal = (12 * sigma * sigma - n * wl * wl - 4 * n * wl - 3 * n) / (-4.0 * wl - 4);
        int m = (int)Math.Round(mIdeal);
        var radii = new int[n];
        for (int i = 0; i < n; i++) radii[i] = ((i < m ? wl : wu) - 1) / 2;
        return radii;
    }

    private static void Horizontal(float[] src, float[] dst, int w, int h, int r)
    {
        if (r <= 0) { Array.Copy(src, dst, w * h); return; }
        float inv = 1f / (2 * r + 1);
        Parallel.For(0, h, y =>
        {
            int row = y * w;
            float sum = 0;
            for (int k = -r; k <= r; k++) sum += src[row + Math.Clamp(k, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                dst[row + x] = sum * inv;
                sum += src[row + Math.Min(x + r + 1, w - 1)] - src[row + Math.Max(x - r, 0)];
            }
        });
    }

    private static void Vertical(float[] src, float[] dst, int w, int h, int r)
    {
        if (r <= 0) { Array.Copy(src, dst, w * h); return; }
        float inv = 1f / (2 * r + 1);
        // Columns in strips so each thread walks memory row by row.
        const int strip = 64;
        Parallel.For(0, (w + strip - 1) / strip, s =>
        {
            int x0 = s * strip, x1 = Math.Min(w, x0 + strip), n = x1 - x0;
            Span<float> sums = stackalloc float[strip];
            for (int i = 0; i < n; i++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++) sum += src[Math.Clamp(k, 0, h - 1) * w + x0 + i];
                sums[i] = sum;
            }
            for (int y = 0; y < h; y++)
            {
                int add = Math.Min(y + r + 1, h - 1) * w, sub = Math.Max(y - r, 0) * w, o = y * w;
                for (int i = 0; i < n; i++)
                {
                    int x = x0 + i;
                    dst[o + x] = sums[i] * inv;
                    sums[i] += src[add + x] - src[sub + x];
                }
            }
        });
    }
}
