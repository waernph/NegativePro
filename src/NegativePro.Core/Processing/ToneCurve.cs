using System.Text.Json.Serialization;

namespace NegativePro.Core.Processing;

/// <summary>A control point of a curve; both coordinates are display (sRGB-encoded) values in 0..1.</summary>
public readonly record struct CurvePoint(double X, double Y);

/// <summary>
/// A smooth curve through control points, interpolated with a monotone cubic spline (Fritsch–Carlson) so it never
/// overshoots between points. Outside the first/last point the curve is flat. Immutable, compared by value.
/// </summary>
public sealed class ToneCurve : IEquatable<ToneCurve>
{
    /// <summary>Smallest horizontal distance kept between two points.</summary>
    public const double MinGap = 0.01;
    public const int MaxPoints = 16;

    private readonly CurvePoint[] _points;
    private readonly double[] _slopes;

    public static ToneCurve Identity { get; } = new([new(0, 0), new(1, 1)]);

    [JsonConstructor]
    public ToneCurve(IReadOnlyList<CurvePoint> points)
    {
        var sorted = (points ?? [])
            .Select(p => new CurvePoint(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1)))
            .OrderBy(p => p.X)
            .ToList();
        // Drop points that are (almost) on top of each other: a vertical step can't be a function.
        var kept = new List<CurvePoint>();
        foreach (var p in sorted)
            if (kept.Count == 0 || p.X - kept[^1].X >= MinGap / 2) kept.Add(p);
        if (kept.Count < 2) kept = [new(0, 0), new(1, 1)];
        if (kept.Count > MaxPoints) kept = kept.Take(MaxPoints).ToList();
        _points = kept.ToArray();
        _slopes = MonotoneSlopes(_points);
    }

    public IReadOnlyList<CurvePoint> Points => _points;

    [JsonIgnore]
    public bool IsIdentity => _points.Length == 2 && _points[0] == new CurvePoint(0, 0) && _points[1] == new CurvePoint(1, 1);

    public double Evaluate(double x)
    {
        var p = _points;
        if (x <= p[0].X) return p[0].Y;
        if (x >= p[^1].X) return p[^1].Y;
        int k = 0;
        while (x > p[k + 1].X) k++;
        double h = p[k + 1].X - p[k].X, t = (x - p[k].X) / h;
        double t2 = t * t, t3 = t2 * t;
        double y = (2 * t3 - 3 * t2 + 1) * p[k].Y + (t3 - 2 * t2 + t) * h * _slopes[k]
                 + (-2 * t3 + 3 * t2) * p[k + 1].Y + (t3 - t2) * h * _slopes[k + 1];
        return Math.Clamp(y, 0, 1);
    }

    /// <summary>Samples the curve at <paramref name="size"/>+1 evenly spaced inputs (0..1 inclusive).</summary>
    public float[] BuildLut(int size)
    {
        var lut = new float[size + 1];
        for (int i = 0; i <= size; i++) lut[i] = (float)Evaluate((double)i / size);
        return lut;
    }

    /// <summary>Returns a copy with point <paramref name="index"/> replaced (kept between its neighbours).</summary>
    public ToneCurve MovePoint(int index, double x, double y)
    {
        var pts = _points.ToArray();
        double lo = index > 0 ? pts[index - 1].X + MinGap : 0;
        double hi = index < pts.Length - 1 ? pts[index + 1].X - MinGap : 1;
        pts[index] = new CurvePoint(Math.Clamp(x, lo, Math.Max(lo, hi)), Math.Clamp(y, 0, 1));
        return new ToneCurve(pts);
    }

    /// <summary>Adds a point; returns the new curve and the index of the point (-1 if it could not be added).</summary>
    public (ToneCurve Curve, int Index) AddPoint(double x, double y)
    {
        if (_points.Length >= MaxPoints || _points.Any(p => Math.Abs(p.X - x) < MinGap)) return (this, -1);
        x = Math.Clamp(x, 0, 1);
        var curve = new ToneCurve(_points.Append(new CurvePoint(x, Math.Clamp(y, 0, 1))).ToArray());
        return (curve, Array.FindIndex(curve._points, p => p.X == x));
    }

    /// <summary>Removes an interior point (the end points always stay).</summary>
    public ToneCurve RemovePoint(int index) =>
        index <= 0 || index >= _points.Length - 1 ? this : new ToneCurve(_points.Where((_, i) => i != index).ToArray());

    private static double[] MonotoneSlopes(CurvePoint[] p)
    {
        int n = p.Length;
        var d = new double[n - 1];
        for (int i = 0; i < n - 1; i++) d[i] = (p[i + 1].Y - p[i].Y) / (p[i + 1].X - p[i].X);
        var m = new double[n];
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (int i = 1; i < n - 1; i++)
            m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
        for (int i = 0; i < n - 1; i++)
        {
            if (d[i] == 0) { m[i] = m[i + 1] = 0; continue; }
            double a = m[i] / d[i], b = m[i + 1] / d[i], s = a * a + b * b;
            if (s > 9)
            {
                double tau = 3 / Math.Sqrt(s);
                m[i] = tau * a * d[i];
                m[i + 1] = tau * b * d[i];
            }
        }
        return m;
    }

    public bool Equals(ToneCurve? other) => other is not null && _points.AsSpan().SequenceEqual(other._points);
    public override bool Equals(object? obj) => Equals(obj as ToneCurve);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var p in _points) hash.Add(p);
        return hash.ToHashCode();
    }
}

/// <summary>
/// The curves applied last, on display values: a luminance curve (changes brightness without shifting colour)
/// and one curve per colour channel.
/// </summary>
public sealed record CurveSet
{
    public ToneCurve Luminance { get; init; } = ToneCurve.Identity;
    public ToneCurve Red { get; init; } = ToneCurve.Identity;
    public ToneCurve Green { get; init; } = ToneCurve.Identity;
    public ToneCurve Blue { get; init; } = ToneCurve.Identity;

    public static CurveSet Identity { get; } = new();

    [JsonIgnore]
    public bool IsIdentity => Luminance.IsIdentity && Red.IsIdentity && Green.IsIdentity && Blue.IsIdentity;

    /// <summary>0 = luminance, 1 = red, 2 = green, 3 = blue.</summary>
    public ToneCurve this[int channel] => channel switch
    {
        0 => Luminance, 1 => Red, 2 => Green, 3 => Blue,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    public CurveSet With(int channel, ToneCurve curve) => channel switch
    {
        0 => this with { Luminance = curve },
        1 => this with { Red = curve },
        2 => this with { Green = curve },
        3 => this with { Blue = curve },
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };
}

/// <summary>Sampled curves for fast per-pixel use. Null channel LUT = identity, skipped.</summary>
internal sealed class CurveLuts
{
    private const int Size = 4096;
    private readonly float[]? _luma, _r, _g, _b;

    private CurveLuts(CurveSet set)
    {
        _luma = Sample(set.Luminance);
        _r = Sample(set.Red);
        _g = Sample(set.Green);
        _b = Sample(set.Blue);
    }

    public static CurveLuts? Create(CurveSet? set) => set is null || set.IsIdentity ? null : new CurveLuts(set);

    private static float[]? Sample(ToneCurve c) => c.IsIdentity ? null : c.BuildLut(Size);

    /// <summary>Applies the curves to one display-encoded pixel (values 0..1).</summary>
    public void Apply(ref float r, ref float g, ref float b)
    {
        if (_luma is { } l)
        {
            float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float y2 = Lookup(l, y);
            // Scale the colour to keep its hue; near black (where scaling explodes) blend to adding the change.
            float s = Math.Clamp(y / 0.05f, 0f, 1f);
            float k = y > 1e-6f ? y2 / y : 1f, d = y2 - y;
            r = Math.Clamp(s * r * k + (1 - s) * (r + d), 0f, 1f);
            g = Math.Clamp(s * g * k + (1 - s) * (g + d), 0f, 1f);
            b = Math.Clamp(s * b * k + (1 - s) * (b + d), 0f, 1f);
        }
        if (_r is { } lr) r = Lookup(lr, r);
        if (_g is { } lg) g = Lookup(lg, g);
        if (_b is { } lb) b = Lookup(lb, b);
    }

    private static float Lookup(float[] lut, float v)
    {
        float idx = Math.Clamp(v, 0f, 1f) * Size;
        int k = (int)idx;
        if (k >= Size) return lut[Size];
        return lut[k] + (lut[k + 1] - lut[k]) * (idx - k);
    }
}
