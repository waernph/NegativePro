namespace NegativePro.Core.Imaging;

/// <summary>
/// Video-style scopes computed from the displayed (sRGB, BGRA8888) image:
/// a waveform (value per image column) and a vectorscope (Cb/Cr chroma, BT.709).
/// </summary>
public static class Scopes
{
    public const int WaveformColumns = 256;
    public const int WaveformLevels = 128;
    public const int VectorscopeSize = 128;

    /// <summary>Hue angle of the skin-tone ("I") line in degrees, counter-clockwise from +Cb (standard vectorscope).</summary>
    public const double SkinToneAngle = 123;

    // About a million samples are plenty for a scope a few hundred pixels wide.
    private static int SampleStep(PixelRect area) => Math.Max(1, (int)Math.Sqrt((double)area.Width * area.Height / 1_000_000));

    /// <summary>
    /// Per channel (R, G, B) counts in a <see cref="WaveformColumns"/> × <see cref="WaveformLevels"/> grid,
    /// row-major with row 0 = black (bottom of the scope).
    /// </summary>
    public static int[][] Waveform(byte[] bgra, int stride, PixelRect area)
    {
        var counts = new[] { new int[WaveformColumns * WaveformLevels], new int[WaveformColumns * WaveformLevels], new int[WaveformColumns * WaveformLevels] };
        int step = SampleStep(area);
        for (int y = area.Y; y < area.Y + area.Height; y += step)
        {
            int row = y * stride;
            for (int x = area.X; x < area.X + area.Width; x += step)
            {
                int o = row + x * 4;
                int col = (x - area.X) * WaveformColumns / area.Width;
                counts[0][Level(bgra[o + 2]) * WaveformColumns + col]++;
                counts[1][Level(bgra[o + 1]) * WaveformColumns + col]++;
                counts[2][Level(bgra[o]) * WaveformColumns + col]++;
            }
        }
        return counts;

        static int Level(byte v) => v * (WaveformLevels - 1) / 255;
    }

    /// <summary>
    /// Counts in a <see cref="VectorscopeSize"/>² grid over Cb, Cr ∈ [−0.5, 0.5]; x = Cb (right = blue),
    /// y = −Cr (row 0 = top = red). Pure, fully saturated colours land on the edge circle.
    /// </summary>
    public static int[] Vectorscope(byte[] bgra, int stride, PixelRect area)
    {
        var counts = new int[VectorscopeSize * VectorscopeSize];
        int step = SampleStep(area);
        for (int y = area.Y; y < area.Y + area.Height; y += step)
        {
            int row = y * stride;
            for (int x = area.X; x < area.X + area.Width; x += step)
            {
                int o = row + x * 4;
                var (cb, cr) = Chroma(bgra[o + 2] / 255.0, bgra[o + 1] / 255.0, bgra[o] / 255.0);
                int bx = Math.Clamp((int)((cb + 0.5) * VectorscopeSize), 0, VectorscopeSize - 1);
                int by = Math.Clamp((int)((0.5 - cr) * VectorscopeSize), 0, VectorscopeSize - 1);
                counts[by * VectorscopeSize + bx]++;
            }
        }
        return counts;
    }

    /// <summary>BT.709 colour difference of gamma-encoded R'G'B' (0..1): Cb, Cr ∈ [−0.5, 0.5].</summary>
    public static (double Cb, double Cr) Chroma(double r, double g, double b)
    {
        double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return ((b - y) / 1.8556, (r - y) / 1.5748);
    }

    /// <summary>R'G'B' for a luma and chroma (inverse of <see cref="Chroma"/>), unclamped.</summary>
    public static (double R, double G, double B) FromChroma(double y, double cb, double cr)
    {
        double r = y + 1.5748 * cr, b = y + 1.8556 * cb;
        double g = (y - 0.2126 * r - 0.0722 * b) / 0.7152;
        return (r, g, b);
    }
}
