using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// The tone curve a camera puts on its own JPEGs: brighter midtones, contrast, and highlights that ease into white.
/// Measured on near-neutral areas of 19 Canon EOS R6 photos (RAW against the JPEG in the same file), where it was
/// almost the same in every picture.
/// </summary>
public static class CameraCurve
{
    // Display value (0..255) for linear light 2^-9, 2^-8.5, … 2^0.
    private static readonly double[] Display = [4, 6, 9, 13, 19, 27, 37, 51, 70, 92, 118, 145, 169, 190, 209, 227, 240, 249, 255];
    private const double Stops = 9;

    private static readonly double[] Slopes = MonotoneSlopes(Display);
    private static readonly double ToeGain = ColorMath.ToLinear(Display[0] / 255, TransferFunction.Srgb) * Math.Pow(2, Stops);

    /// <summary>Linear light 0..1 → linear light 0..1.</summary>
    public static double Apply(double linear)
    {
        if (linear >= 1) return 1;
        double t = linear <= 0 ? -1 : (Math.Log2(linear) + Stops) * 2;
        if (t <= 0) return Math.Max(0, linear) * ToeGain;   // straight line down to black
        int i = Math.Min((int)t, Display.Length - 2);
        double f = t - i, f2 = f * f, f3 = f2 * f;
        double v = Display[i] * (2 * f3 - 3 * f2 + 1) + Slopes[i] * (f3 - 2 * f2 + f)
                   + Display[i + 1] * (3 * f2 - 2 * f3) + Slopes[i + 1] * (f3 - f2);
        return ColorMath.ToLinear(Math.Clamp(v / 255, 0, 1), TransferFunction.Srgb);
    }

    /// <summary>Tangents of a cubic through evenly spaced rising points that never overshoots.</summary>
    private static double[] MonotoneSlopes(double[] y)
    {
        var m = new double[y.Length];
        for (int i = 1; i < y.Length - 1; i++)
        {
            double a = y[i] - y[i - 1], b = y[i + 1] - y[i];
            m[i] = 2 * a * b / (a + b);
        }
        m[0] = y[1] - y[0];
        m[^1] = y[^1] - y[^2];
        return m;
    }
}
