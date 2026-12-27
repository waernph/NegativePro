namespace NegativePro.Core.Processing;

/// <summary>One colour wheel: a tint (hue in degrees, amount 0..1) and a lightness shift (-1..1).</summary>
public sealed record ColorWheel
{
    public double Hue { get; init; }
    public double Amount { get; init; }
    public double Lightness { get; init; }

    public static ColorWheel Neutral { get; } = new();
    public bool IsNeutral => Amount == 0 && Lightness == 0;
}

/// <summary>Three-way colour balance: separate wheels for shadows, midtones and highlights.</summary>
public sealed record ColorBalance
{
    public ColorWheel Shadows { get; init; } = ColorWheel.Neutral;
    public ColorWheel Midtones { get; init; } = ColorWheel.Neutral;
    public ColorWheel Highlights { get; init; } = ColorWheel.Neutral;

    public static ColorBalance Neutral { get; } = new();
    public bool IsNeutral => (Shadows ?? ColorWheel.Neutral).IsNeutral && (Midtones ?? ColorWheel.Neutral).IsNeutral
                             && (Highlights ?? ColorWheel.Neutral).IsNeutral;

    /// <summary>0 = shadows, 1 = midtones, 2 = highlights.</summary>
    public ColorWheel this[int zone] => (zone switch { 0 => Shadows, 1 => Midtones, _ => Highlights }) ?? ColorWheel.Neutral;

    public ColorBalance With(int zone, ColorWheel wheel) => zone switch
    {
        0 => this with { Shadows = wheel },
        1 => this with { Midtones = wheel },
        _ => this with { Highlights = wheel },
    };
}

/// <summary>
/// A selected range of hues (like a colour editor) and its HSL adjustment. Hues within <see cref="Width"/>/2 of
/// <see cref="Hue"/> get the full adjustment, fading out over <see cref="Smoothness"/> degrees beyond that.
/// </summary>
public sealed record ColorRange
{
    /// <summary>Centre of the range, degrees (0 = red, 120 = green, 240 = blue).</summary>
    public double Hue { get; init; }
    /// <summary>Full-strength width, degrees.</summary>
    public double Width { get; init; } = 30;
    /// <summary>Fall-off on each side, degrees.</summary>
    public double Smoothness { get; init; } = 30;

    /// <summary>Hue rotation, degrees (-30..30).</summary>
    public double HueShift { get; init; }
    /// <summary>-1 (grey) .. 1 (double saturation).</summary>
    public double Saturation { get; init; }
    /// <summary>-1 (darker) .. 1 (lighter).</summary>
    public double Lightness { get; init; }

    public bool IsNeutral => HueShift == 0 && Saturation == 0 && Lightness == 0;

    /// <summary>How much a pixel of hue <paramref name="hue"/> and HSL saturation <paramref name="saturation"/> belongs to the range.</summary>
    public double Weight(double hue, double saturation)
    {
        double d = Math.Abs(hue - Hue) % 360;
        if (d > 180) d = 360 - d;
        double half = Math.Max(0, Width) / 2, smooth = Math.Max(0, Smoothness);
        double w;
        if (d <= half) w = 1;
        else if (smooth > 0 && d < half + smooth) w = 0.5 * (1 + Math.Cos(Math.PI * (d - half) / smooth));
        else return 0;
        // Near-grey pixels have no reliable hue: leave them alone.
        return w * SmoothStep(0.03, 0.15, saturation);
    }

    internal static double SmoothStep(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// Applies colour balance and selective colour to display (sRGB-encoded, 0..1) values. Built once per render from
/// the settings; null from <see cref="Create"/> when nothing would change. Thread-safe.
/// </summary>
public sealed class ColorGrading
{
    // Largest shift of a display value at full amount / lightness.
    private const float WheelStrength = 0.12f, WheelLightness = 0.15f;

    private readonly float[] _tint = new float[9];     // zone * 3 + channel
    private readonly float[] _light = new float[3];
    private readonly bool _balance;
    private readonly ColorRange[] _ranges;
    private readonly ColorRange? _mask;

    private ColorGrading(ColorBalance balance, ColorRange[] ranges, ColorRange? mask)
    {
        _balance = !balance.IsNeutral;
        for (int z = 0; z < 3; z++)
        {
            var wheel = balance[z];
            var (r, g, b) = TintDirection(wheel.Hue);
            float a = (float)Math.Clamp(wheel.Amount, 0, 1) * WheelStrength;
            _tint[z * 3] = (float)r * a; _tint[z * 3 + 1] = (float)g * a; _tint[z * 3 + 2] = (float)b * a;
            _light[z] = (float)Math.Clamp(wheel.Lightness, -1, 1) * WheelLightness;
        }
        _ranges = ranges;
        _mask = mask;
    }

    public static ColorGrading? Create(ConversionSettings settings)
    {
        var balance = settings.ColourBalance ?? ColorBalance.Neutral;
        var all = settings.SelectiveColour ?? ColorRangeSet.Empty;
        var ranges = all.Ranges.Where(r => !r.IsNeutral).ToArray();
        ColorRange? mask = settings.MaskRange is int i && i >= 0 && i < all.Count ? all[i] : null;
        if (balance.IsNeutral && ranges.Length == 0 && mask is null) return null;
        return new ColorGrading(balance, ranges, mask);
    }

    /// <summary>Unit chroma direction (no change in luma) for a hue: the direction a wheel pushes colours.</summary>
    public static (double R, double G, double B) TintDirection(double hue)
    {
        var (r, g, b) = HslToRgb(hue, 1, 0.5);
        double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        r -= luma; g -= luma; b -= luma;
        double max = Math.Max(Math.Abs(r), Math.Max(Math.Abs(g), Math.Abs(b)));
        return max < 1e-9 ? (0, 0, 0) : (r / max, g / max, b / max);
    }

    public void Apply(ref float r, ref float g, ref float b)
    {
        if (_balance)
        {
            float luma = Math.Clamp(0.2126f * r + 0.7152f * g + 0.0722f * b, 0f, 1f);
            // Shadows act most around 10–30 %, highlights around 70–90 %, midtones around 50 %;
            // pure black and pure white stay put.
            float ws = (1 - luma) * (1 - luma) * SmoothStepF(0f, 0.1f, luma);
            float wh = luma * luma * SmoothStepF(0f, 0.1f, 1 - luma);
            float wm = 4 * luma * (1 - luma);
            r += ws * (_tint[0] + _light[0]) + wm * (_tint[3] + _light[1]) + wh * (_tint[6] + _light[2]);
            g += ws * (_tint[1] + _light[0]) + wm * (_tint[4] + _light[1]) + wh * (_tint[7] + _light[2]);
            b += ws * (_tint[2] + _light[0]) + wm * (_tint[5] + _light[1]) + wh * (_tint[8] + _light[2]);
            r = Math.Clamp(r, 0f, 1f); g = Math.Clamp(g, 0f, 1f); b = Math.Clamp(b, 0f, 1f);
        }

        if (_ranges.Length == 0 && _mask is null) return;
        var (h, s, l) = RgbToHsl(r, g, b);

        if (_mask is { } mask)
        {
            // "Show selection": the selected colours as they are, everything else grey.
            float w = (float)mask.Weight(h, s);
            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            r = luma + (r - luma) * w; g = luma + (g - luma) * w; b = luma + (b - luma) * w;
            return;
        }

        double nh = h, ns = s, nl = l;
        bool changed = false;
        foreach (var range in _ranges)
        {
            double w = range.Weight(h, s);   // membership from the original colour, so ranges don't chain
            if (w <= 0) continue;
            changed = true;
            nh += range.HueShift * w;
            ns *= 1 + Math.Clamp(range.Saturation, -1, 1) * w;
            double light = Math.Clamp(range.Lightness, -1, 1) * w * 0.5;
            nl += light > 0 ? (1 - nl) * light : nl * light;
        }
        if (!changed) return;
        var (nr, ng, nb) = HslToRgb(nh, Math.Clamp(ns, 0, 1), Math.Clamp(nl, 0, 1));
        r = (float)nr; g = (float)ng; b = (float)nb;
    }

    private static float SmoothStepF(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    /// <summary>RGB (0..1) → hue (degrees), saturation and lightness (0..1).</summary>
    public static (double H, double S, double L) RgbToHsl(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0)
                 : max == g ? (b - r) / d + 2
                 : (r - g) / d + 4;
        return (h * 60, Math.Clamp(s, 0, 1), l);
    }

    public static (double R, double G, double B) HslToRgb(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360;
        if (s <= 0) return (l, l, l);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        return (Channel(p, q, h + 1.0 / 3), Channel(p, q, h), Channel(p, q, h - 1.0 / 3));

        static double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
    }
}

/// <summary>
/// The selective colour ranges of one image. Immutable and compared by value (so settings read back from JSON equal
/// the ones written). Supports collection expressions: <c>[new ColorRange { Hue = 30 }]</c>.
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(ColorRangeSet), nameof(Create))]
[System.Text.Json.Serialization.JsonConverter(typeof(ColorRangeSetJsonConverter))]
public sealed class ColorRangeSet : IEquatable<ColorRangeSet>
{
    private readonly ColorRange[] _ranges;

    public static ColorRangeSet Empty { get; } = new([]);

    public ColorRangeSet(IReadOnlyList<ColorRange> ranges) => _ranges = (ranges ?? []).Where(r => r is not null).ToArray();

    public static ColorRangeSet Create(ReadOnlySpan<ColorRange> ranges) => new(ranges.ToArray());

    public IReadOnlyList<ColorRange> Ranges => _ranges;

    public int Count => _ranges.Length;

    public ColorRange this[int index] => _ranges[index];

    public IEnumerator<ColorRange> GetEnumerator() => ((IEnumerable<ColorRange>)_ranges).GetEnumerator();

    public bool Equals(ColorRangeSet? other) => other is not null && _ranges.AsSpan().SequenceEqual(other._ranges);
    public override bool Equals(object? obj) => Equals(obj as ColorRangeSet);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var r in _ranges) hash.Add(r);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Writes a <see cref="ColorRangeSet"/> as a plain JSON array of ranges. Also reads the object form
/// <c>{"Ranges": [...]}</c>, and treats <c>null</c> as no ranges, so older catalogs still open.
/// </summary>
public sealed class ColorRangeSetJsonConverter : System.Text.Json.Serialization.JsonConverter<ColorRangeSet>
{
    public override bool HandleNull => true;

    public override ColorRangeSet Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case System.Text.Json.JsonTokenType.Null:
                return ColorRangeSet.Empty;
            case System.Text.Json.JsonTokenType.StartArray:
                return ReadArray(ref reader, options);
            case System.Text.Json.JsonTokenType.StartObject:
                var result = ColorRangeSet.Empty;
                while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndObject)
                {
                    var name = reader.GetString();
                    reader.Read();
                    if (string.Equals(name, nameof(ColorRangeSet.Ranges), StringComparison.OrdinalIgnoreCase)
                        && reader.TokenType == System.Text.Json.JsonTokenType.StartArray)
                        result = ReadArray(ref reader, options);
                    else
                        reader.Skip();
                }
                return result;
            default:
                throw new System.Text.Json.JsonException($"Unexpected token {reader.TokenType} for colour ranges.");
        }
    }

    private static ColorRangeSet ReadArray(ref System.Text.Json.Utf8JsonReader reader, System.Text.Json.JsonSerializerOptions options)
    {
        var ranges = System.Text.Json.JsonSerializer.Deserialize<List<ColorRange>>(ref reader, options);
        return ranges is { Count: > 0 } ? new ColorRangeSet(ranges) : ColorRangeSet.Empty;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, ColorRangeSet? value, System.Text.Json.JsonSerializerOptions options)
        => System.Text.Json.JsonSerializer.Serialize(writer, value?.Ranges ?? [], options);
}
