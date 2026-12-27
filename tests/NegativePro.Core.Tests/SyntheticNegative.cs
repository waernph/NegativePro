using NegativePro.Core.Imaging;

namespace NegativePro.Core.Tests;

/// <summary>Builds a fake camera scan of a colour negative from a known scene.</summary>
internal static class SyntheticNegative
{
    // Orange mask: blue and green are attenuated much more than red.
    public static readonly double[] Base = [0.80, 0.45, 0.25];
    // Different dye layer contrast per channel, as in real C-41 film.
    public static readonly double[] FilmGamma = [0.55, 0.62, 0.70];

    /// <summary>Scene: horizontal grey ramp (top half) and colour patches (bottom half), linear values 0.01..1.</summary>
    public static RgbImage16 Create(int width = 300, int height = 200, Func<int, int, (double r, double g, double b)>? scene = null)
    {
        scene ??= (x, y) =>
        {
            double v = 0.01 * Math.Pow(100, x / (double)(width - 1));
            return (v, v, v);
        };

        var data = new ushort[width * height * 3];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var (r, g, b) = scene(x, y);
            double[] s = [r, g, b];
            for (int c = 0; c < 3; c++)
            {
                // Density grows with log exposure; transmittance = base * 10^-D.
                double density = FilmGamma[c] * (Math.Log10(s[c]) + 2.2);
                double t = Base[c] * Math.Pow(10, -density);
                data[(y * width + x) * 3 + c] = (ushort)Math.Round(Math.Clamp(t, 0, 1) * 65535);
            }
        }
        return new RgbImage16(width, height, data, TransferFunction.Linear);
    }
}
