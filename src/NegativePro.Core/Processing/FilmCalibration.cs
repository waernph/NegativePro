namespace NegativePro.Core.Processing;

/// <summary>
/// A measured characterisation of a film stock (with a given scanner), made from photographed colour charts.
/// <list type="bullet">
/// <item>Per channel, a curve from density above film base to "equivalent density" (log exposure, shifted so it
/// stays in density units). After it, a neutral grey has the same value in R, G and B at every exposure: this
/// removes the colour crossover a single white balance can't fix.</item>
/// <item>A 3×3 matrix in linear light (rows sum to 1, so greys stay grey) that corrects the film's colour.</item>
/// </list>
/// </summary>
public sealed record FilmCalibration
{
    /// <summary>Per channel (R, G, B): density knots, ascending.</summary>
    public required double[][] Knots { get; init; }

    /// <summary>Per channel (R, G, B): equivalent density at each knot. Linear between knots and beyond the ends.</summary>
    public required double[][] Values { get; init; }

    /// <summary>Row-major 3×3 colour matrix applied to linear light.</summary>
    public required double[] Matrix { get; init; }

    /// <summary>Mean and largest colour error (CIE ΔE 1976) of the chart patches after calibration.</summary>
    public double MeanDeltaE { get; init; }
    public double MaxDeltaE { get; init; }

    /// <summary>How many chart photos it was made from.</summary>
    public int Frames { get; init; }

    /// <summary>Name of the chart used (null in calibrations from before charts could be chosen).</summary>
    public string? Chart { get; init; }

    public double Evaluate(int channel, double density)
    {
        var k = Knots[channel];
        var v = Values[channel];
        int last = k.Length - 1;
        int i = density <= k[0] ? 0 : density >= k[last] ? last - 1 : FindSegment(k, density);
        return v[i] + (v[i + 1] - v[i]) * (density - k[i]) / (k[i + 1] - k[i]);
    }

    private static int FindSegment(double[] k, double x)
    {
        int lo = 0, hi = k.Length - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (k[mid] <= x) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    public bool Equals(FilmCalibration? other) =>
        other is not null && Matrix.AsSpan().SequenceEqual(other.Matrix) && Same(Knots, other.Knots) && Same(Values, other.Values)
        && MeanDeltaE == other.MeanDeltaE && MaxDeltaE == other.MaxDeltaE && Frames == other.Frames && Chart == other.Chart;

    private static bool Same(double[][] a, double[][] b) =>
        a.Length == b.Length && a.Zip(b).All(p => p.First.AsSpan().SequenceEqual(p.Second));

    public override int GetHashCode() => HashCode.Combine(Knots.Length, Matrix.FirstOrDefault(), Frames);
}
