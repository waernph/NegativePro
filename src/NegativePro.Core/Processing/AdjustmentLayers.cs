using System.Text.Json;
using System.Text.Json.Serialization;
using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// One step of a layer mask: a polyline painted with a round brush, or a gradient (<see cref="Shape"/>). Points are
/// normalized coordinates of the <em>source</em> image (before rotation/flip, so the mask follows the picture when
/// it is turned).
/// </summary>
public sealed class BrushStroke : IEquatable<BrushStroke>
{
    /// <summary>A painted path (the default) or a gradient; decides what <see cref="Points"/> mean.</summary>
    public MaskShape Shape { get; init; }

    [JsonIgnore]
    public bool IsGradient => Shape != MaskShape.Brush;

    /// <summary>Erases (removes from the mask) instead of painting.</summary>
    public bool Erase { get; init; }

    /// <summary>Brush radius as a fraction of the image's long edge (not used by gradients).</summary>
    public double Size { get; init; } = 0.05;

    /// <summary>0 = soft edge all the way from the centre, 1 = hard edge (not used by linear gradients).</summary>
    public double Hardness { get; init; } = 0.5;

    /// <summary>How much one stroke adds (or removes), 0..1.</summary>
    public double Flow { get; init; } = 1;

    /// <summary>The path as x0, y0, x1, y1, … (normalized source coordinates).</summary>
    public double[] Points { get; init; } = [];

    public BrushStroke WithPoints(double[] points) =>
        new() { Shape = Shape, Erase = Erase, Size = Size, Hardness = Hardness, Flow = Flow, Points = points };

    public bool Equals(BrushStroke? other) =>
        other is not null && Shape == other.Shape && Erase == other.Erase && Size == other.Size && Hardness == other.Hardness
        && Flow == other.Flow && Points.AsSpan().SequenceEqual(other.Points);

    public override bool Equals(object? obj) => Equals(obj as BrushStroke);

    public override int GetHashCode() => HashCode.Combine(Shape, Erase, Size, Hardness, Flow, Points.Length);
}

/// <summary>A layer mask: a start value (empty or filled) plus brush strokes and gradients in the order they were
/// added, optionally inverted.</summary>
public sealed class LayerMask : IEquatable<LayerMask>
{
    public static LayerMask Empty { get; } = new();

    public static LayerMask Full { get; } = new() { Filled = true };

    /// <summary>True = the mask starts covering the whole image (strokes then mostly erase).</summary>
    public bool Filled { get; init; }

    /// <summary>Use 1 − mask.</summary>
    public bool Inverted { get; init; }

    public IReadOnlyList<BrushStroke> Strokes { get; init; } = [];

    [JsonIgnore]
    public bool IsEmpty => !Filled && !Inverted && Strokes.All(s => s.Erase);

    [JsonIgnore]
    public bool IsFull => (Filled != Inverted) && Strokes.Count == 0;

    public LayerMask WithStroke(BrushStroke stroke) => new() { Filled = Filled, Inverted = Inverted, Strokes = [.. Strokes, stroke] };

    /// <summary>Replaces the last stroke (used while a stroke is being painted).</summary>
    public LayerMask WithLastStroke(BrushStroke stroke) =>
        Strokes.Count == 0 ? WithStroke(stroke) : new() { Filled = Filled, Inverted = Inverted, Strokes = [.. Strokes.Take(Strokes.Count - 1), stroke] };

    /// <summary>Replaces step number <paramref name="index"/> (null removes it).</summary>
    public LayerMask WithStrokeAt(int index, BrushStroke? stroke)
    {
        var strokes = Strokes.ToList();
        if (stroke is null) strokes.RemoveAt(index);
        else strokes[index] = stroke;
        return new() { Filled = Filled, Inverted = Inverted, Strokes = strokes };
    }

    public bool Equals(LayerMask? other) =>
        other is not null && Filled == other.Filled && Inverted == other.Inverted && Strokes.SequenceEqual(other.Strokes);

    public override bool Equals(object? obj) => Equals(obj as LayerMask);

    public override int GetHashCode() => HashCode.Combine(Filled, Inverted, Strokes.Count);

    /// <summary>
    /// Mask values (0..1) for <paramref name="area"/> of an oriented image of <paramref name="width"/> ×
    /// <paramref name="height"/> pixels, row by row. The result is the same at every resolution.
    /// </summary>
    public float[] Rasterize(int width, int height, PixelRect area, int rotation, bool flipHorizontal) =>
        Rasterize(width, height, 0, 0, area, rotation, flipHorizontal);

    /// <summary>
    /// Mask values for <paramref name="area"/> of an image that is a part of the whole oriented frame: the frame
    /// would be <paramref name="frameWidth"/> × <paramref name="frameHeight"/> pixels at this image's scale, and
    /// the image starts at (<paramref name="offsetX"/>, <paramref name="offsetY"/>) in it.
    /// </summary>
    public float[] Rasterize(double frameWidth, double frameHeight, double offsetX, double offsetY, PixelRect area,
                             int rotation, bool flipHorizontal)
    {
        var geometry = new MaskGeometry(frameWidth, frameHeight, offsetX, offsetY, area, ((rotation % 360) + 360) % 360, flipHorizontal);
        var raw = MaskRasterCache.Get(geometry, Filled, Strokes);
        if (!Inverted) return raw;
        var inverted = new float[raw.Length];
        Parallel.For(0, area.Height, y =>
        {
            for (int i = y * area.Width, end = i + area.Width; i < end; i++) inverted[i] = 1f - raw[i];
        });
        return inverted;
    }

    /// <summary>
    /// Adds one stroke to <paramref name="mask"/>. Only the rows and columns the stroke can reach are visited, and
    /// rows run in parallel: per row, each segment of the path covers an x range, and the stroke's coverage there
    /// is the strongest brush value of any segment (so overlapping segments do not build up).
    /// </summary>
    internal static void ApplyStroke(float[] mask, BrushStroke s, in MaskGeometry g)
    {
        if (s.IsGradient) { ApplyGradient(mask, s, g); return; }
        if (s.Points.Length < 2) return;
        var area = g.Area;
        double radius = Math.Max(0.5, s.Size * Math.Max(g.FrameWidth, g.FrameHeight));
        float hard = (float)Math.Clamp(s.Hardness, 0, 0.999);
        float flow = (float)Math.Clamp(s.Flow, 0, 1);
        bool erase = s.Erase;
        int n = s.Points.Length / 2;
        var px = new double[n];
        var py = new double[n];
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        for (int i = 0; i < n; i++)
        {
            var (u, v) = SourceToOriented(s.Points[2 * i], s.Points[2 * i + 1], g.Rotation, g.Flip);
            px[i] = u * g.FrameWidth - g.OffsetX;
            py[i] = v * g.FrameHeight - g.OffsetY;
            minX = Math.Min(minX, px[i]); maxX = Math.Max(maxX, px[i]);
            minY = Math.Min(minY, py[i]); maxY = Math.Max(maxY, py[i]);
        }
        int y0 = Math.Max(area.Y, (int)Math.Floor(minY - radius)), y1 = Math.Min(area.Y + area.Height - 1, (int)Math.Ceiling(maxY + radius));
        int bx0 = Math.Max(area.X, (int)Math.Floor(minX - radius)), bx1 = Math.Min(area.X + area.Width - 1, (int)Math.Ceiling(maxX + radius));
        if (y0 > y1 || bx0 > bx1) return;

        int segments = Math.Max(1, n - 1);
        int span = bx1 - bx0 + 1;
        double invRadius = 1 / radius;
        Parallel.For(y0, y1 + 1, () => new float[span], (y, _, coverage) =>
        {
            Array.Clear(coverage);
            double cy = y + 0.5;
            bool any = false;
            for (int k = 0; k < segments; k++)
            {
                double ax = px[k], ay = py[k];
                double ex = px[Math.Min(k + 1, n - 1)], ey = py[Math.Min(k + 1, n - 1)];
                if (cy < Math.Min(ay, ey) - radius || cy > Math.Max(ay, ey) + radius) continue;
                int x0 = Math.Max(bx0, (int)Math.Floor(Math.Min(ax, ex) - radius));
                int x1 = Math.Min(bx1, (int)Math.Ceiling(Math.Max(ax, ex) + radius));
                double dx = ex - ax, dy = ey - ay, len2 = dx * dx + dy * dy;
                double inv = len2 > 0 ? 1 / len2 : 0;
                for (int x = x0; x <= x1; x++)
                {
                    double cx = x + 0.5;
                    double t = Math.Clamp(((cx - ax) * dx + (cy - ay) * dy) * inv, 0, 1);
                    double qx = cx - (ax + t * dx), qy = cy - (ay + t * dy);
                    double d2 = (qx * qx + qy * qy) * invRadius * invRadius;
                    if (d2 >= 1) continue;
                    float d = (float)Math.Sqrt(d2);
                    float f = d <= hard ? 1f : 1f - SmoothStep((d - hard) / (1f - hard));
                    ref float c = ref coverage[x - bx0];
                    if (f > c) { c = f; any = true; }
                }
            }
            if (!any) return coverage;
            int row = (y - area.Y) * area.Width - area.X;
            for (int x = bx0; x <= bx1; x++)
            {
                float c = coverage[x - bx0];
                if (c <= 0f) continue;
                ref float m = ref mask[row + x];
                m = erase ? m * (1f - flow * c) : m + (1f - m) * flow * c;
            }
            return coverage;
        }, _ => { });
    }

    /// <summary>Adds a gradient to <paramref name="mask"/> the same way as a stroke: painting adds, erasing removes.</summary>
    private static void ApplyGradient(float[] mask, BrushStroke s, in MaskGeometry g)
    {
        if (s.Points.Length < (s.Shape == MaskShape.Elliptical ? 6 : 4)) return;
        var area = g.Area;
        var geometry = g;
        (double X, double Y) Pixel(int i)
        {
            var (u, v) = SourceToOriented(s.Points[2 * i], s.Points[2 * i + 1], geometry.Rotation, geometry.Flip);
            return (u * geometry.FrameWidth - geometry.OffsetX, v * geometry.FrameHeight - geometry.OffsetY);
        }
        var c = Pixel(0);
        var p1 = Pixel(1);
        double ax = p1.X - c.X, ay = p1.Y - c.Y;   // linear: start → end, otherwise the first half axis
        float hard = (float)Math.Clamp(s.Hardness, 0, 0.999);
        float flow = (float)Math.Clamp(s.Flow, 0, 1);
        bool erase = s.Erase, linear = s.Shape == MaskShape.Linear;

        // The pixel's position (p, q) is measured along two directions: p = 0..1 along a linear gradient;
        // p² + q² = 1 on the edge of a circle or ellipse.
        double px, py, qx = 0, qy = 0;
        int x0 = area.X, x1 = area.X + area.Width, y0 = area.Y, y1 = area.Y + area.Height;
        if (linear)
        {
            double len2 = ax * ax + ay * ay;
            if (len2 < 1e-12) return;
            (px, py) = (ax / len2, ay / len2);
        }
        else
        {
            double bx = -ay, by = ax;
            if (s.Shape == MaskShape.Elliptical)
            {
                var p2 = Pixel(2);
                (bx, by) = (p2.X - c.X, p2.Y - c.Y);
            }
            double det = ax * by - ay * bx;
            if (Math.Abs(det) < 1e-12) return;
            (px, py, qx, qy) = (by / det, -bx / det, -ay / det, ax / det);
            double reachX = Math.Sqrt(ax * ax + bx * bx), reachY = Math.Sqrt(ay * ay + by * by);
            x0 = (int)Math.Clamp(Math.Floor(c.X - reachX), x0, x1); x1 = (int)Math.Clamp(Math.Ceiling(c.X + reachX) + 1, x0, x1);
            y0 = (int)Math.Clamp(Math.Floor(c.Y - reachY), y0, y1); y1 = (int)Math.Clamp(Math.Ceiling(c.Y + reachY) + 1, y0, y1);
        }

        Parallel.For(y0, y1, y =>
        {
            int row = (y - area.Y) * area.Width - area.X;
            double dy = y + 0.5 - c.Y;
            for (int x = x0; x < x1; x++)
            {
                double dx = x + 0.5 - c.X, p = dx * px + dy * py;
                float f;
                if (linear) f = 1f - SmoothStep((float)Math.Clamp(p, 0, 1));
                else
                {
                    double q = dx * qx + dy * qy, d2 = p * p + q * q;
                    if (d2 >= 1) continue;
                    float d = (float)Math.Sqrt(d2);
                    f = d <= hard ? 1f : 1f - SmoothStep((d - hard) / (1f - hard));
                }
                ref float m = ref mask[row + x];
                m = erase ? m * (1f - flow * f) : m + (1f - m) * flow * f;
            }
        });
    }

    private static float SmoothStep(float t) => t * t * (3f - 2f * t);

    /// <summary>Normalized source coordinates → normalized coordinates of the image rotated clockwise by
    /// <paramref name="rotation"/> and then mirrored (as <see cref="RgbImage16.Orient"/> does).</summary>
    public static (double U, double V) SourceToOriented(double s, double t, int rotation, bool flip)
    {
        var (ou, v) = (((rotation % 360) + 360) % 360) switch
        {
            90 => (1 - t, s),
            180 => (1 - s, 1 - t),
            270 => (t, 1 - s),
            _ => (s, t),
        };
        return (flip ? 1 - ou : ou, v);
    }

    /// <summary>The inverse of <see cref="SourceToOriented"/>.</summary>
    public static (double S, double T) OrientedToSource(double u, double v, int rotation, bool flip)
    {
        double ou = flip ? 1 - u : u;
        return (((rotation % 360) + 360) % 360) switch
        {
            90 => (v, 1 - ou),
            180 => (1 - ou, 1 - v),
            270 => (1 - v, ou),
            _ => (ou, v),
        };
    }
}

/// <summary>Where a mask is rasterized: the frame size at this scale, the offset of the rendered image in it,
/// the area of that image, and the orientation.</summary>
internal readonly record struct MaskGeometry(double FrameWidth, double FrameHeight, double OffsetX, double OffsetY,
                                              PixelRect Area, int Rotation, bool Flip);

/// <summary>
/// Recently rasterized masks (before inversion). Painting only ever appends a stroke or extends the last one, so
/// a mask is built from the longest cached prefix of its strokes (compared by reference): while a stroke is being
/// painted only that stroke is drawn again. Results are shared and must not be changed by callers.
/// </summary>
internal static class MaskRasterCache
{
    private const int MaxEntries = 8;
    // Preview- and screen-sized areas only: exports are not cached, and neither are the small areas around the
    // brush while painting (they are quick to draw and would push the useful entries out).
    private const long MaxPixels = 6_000_000, MinPixels = 250_000;

    private sealed record Entry(MaskGeometry Geometry, bool Filled, BrushStroke[] Strokes, float[] Raster);

    private static readonly List<Entry> Entries = [];   // least recently used first
    private static readonly Lock Gate = new();

    public static float[] Get(MaskGeometry g, bool filled, IReadOnlyList<BrushStroke> strokes)
    {
        long pixels = (long)g.Area.Width * g.Area.Height;
        bool cache = pixels is <= MaxPixels and >= MinPixels;
        Entry? best = null;
        if (cache)
        {
            lock (Gate)
            {
                foreach (var e in Entries)
                    if (e.Filled == filled && e.Strokes.Length <= strokes.Count && e.Geometry == g
                        && (best is null || e.Strokes.Length > best.Strokes.Length) && IsPrefix(e.Strokes, strokes))
                        best = e;
                if (best is not null) { Entries.Remove(best); Entries.Add(best); }
            }
            if (best is not null && best.Strokes.Length == strokes.Count) return best.Raster;
        }

        float[] mask;
        if (best is not null) mask = (float[])best.Raster.Clone();
        else
        {
            mask = new float[pixels];
            if (filled) Array.Fill(mask, 1f);
        }
        int start = best?.Strokes.Length ?? 0;
        for (int i = start; i < strokes.Count; i++)
        {
            LayerMask.ApplyStroke(mask, strokes[i], g);
            // Everything but the last stroke is the stable base while the last one is being painted.
            if (cache && i == strokes.Count - 2)
                Store(new Entry(g, filled, [.. strokes.Take(i + 1)], (float[])mask.Clone()));
        }
        if (cache) Store(new Entry(g, filled, [.. strokes], mask));
        return mask;
    }

    private static bool IsPrefix(BrushStroke[] prefix, IReadOnlyList<BrushStroke> strokes)
    {
        for (int i = 0; i < prefix.Length; i++)
            if (!ReferenceEquals(prefix[i], strokes[i])) return false;
        return true;
    }

    private static void Store(Entry entry)
    {
        lock (Gate)
        {
            Entries.Add(entry);
            while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        }
    }
}

/// <summary>
/// A local adjustment on top of the background: its own tone and colour settings, applied where the mask is
/// painted (times the opacity). Applied to the display values after curves, before sharpening/noise reduction.
/// </summary>
public sealed record AdjustmentLayer
{
    public string Name { get; init; } = "Lager";
    public bool Enabled { get; init; } = true;
    public double Opacity { get; init; } = 1;
    public LayerMask Mask { get; init; } = LayerMask.Empty;

    public double Exposure { get; init; }          // EV
    public double Contrast { get; init; } = 1;     // 0.5 .. 2, around mid grey
    public double Highlights { get; init; }        // -1 .. 1
    public double Shadows { get; init; }           // -1 .. 1
    public double Temperature { get; init; }       // -1 .. 1
    public double Tint { get; init; }              // -1 .. 1
    public double Saturation { get; init; } = 1;   // 0 .. 2

    /// <summary>True when the adjustments do nothing (the mask may still be painted).</summary>
    [JsonIgnore]
    public bool IsNeutral => Exposure == 0 && Contrast == 1 && Highlights == 0 && Shadows == 0
                             && Temperature == 0 && Tint == 0 && Saturation == 1;
}

/// <summary>The adjustment layers of an image, bottom first. Compared by value; stored as a JSON array.</summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(LayerStack), nameof(Create))]
[JsonConverter(typeof(LayerStackJsonConverter))]
public sealed class LayerStack : IEquatable<LayerStack>
{
    private readonly AdjustmentLayer[] _layers;

    public static LayerStack Empty { get; } = new([]);

    public LayerStack(IEnumerable<AdjustmentLayer> layers) => _layers = layers.Where(l => l is not null).ToArray();

    public static LayerStack Create(ReadOnlySpan<AdjustmentLayer> layers) => new(layers.ToArray());

    public IReadOnlyList<AdjustmentLayer> Layers => _layers;
    public int Count => _layers.Length;
    public AdjustmentLayer this[int index] => _layers[index];
    public IEnumerator<AdjustmentLayer> GetEnumerator() => ((IEnumerable<AdjustmentLayer>)_layers).GetEnumerator();

    public LayerStack Add(AdjustmentLayer layer) => new([.. _layers, layer]);
    public LayerStack RemoveAt(int index) => new(_layers.Where((_, i) => i != index));
    public LayerStack With(int index, AdjustmentLayer layer) => new(_layers.Select((l, i) => i == index ? layer : l));

    public bool Equals(LayerStack? other) => other is not null && _layers.AsSpan().SequenceEqual(other._layers);
    public override bool Equals(object? obj) => Equals(obj as LayerStack);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var l in _layers) hash.Add(l);
        return hash.ToHashCode();
    }
}

public sealed class LayerStackJsonConverter : JsonConverter<LayerStack>
{
    public override bool HandleNull => true;

    public override LayerStack Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return LayerStack.Empty;
        var layers = JsonSerializer.Deserialize<List<AdjustmentLayer>>(ref reader, options);
        return layers is { Count: > 0 } ? new LayerStack(layers) : LayerStack.Empty;
    }

    public override void Write(Utf8JsonWriter writer, LayerStack? value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value?.Layers ?? [], options);
}

/// <summary>
/// The prepared adjustment layers of one render: per-channel lookup tables for each layer, and the mask geometry.
/// Immutable and thread-safe; <see cref="Create"/> returns null when no layer would change anything.
/// </summary>
public sealed class LayerCompositor
{
    private const int LutSize = 4096;

    private readonly Prepared[] _layers;
    private readonly int _rotation;
    private readonly bool _flip;

    /// <summary>Preview only: show this layer's mask as a red overlay.</summary>
    private readonly int? _showMask;

    private sealed record Prepared(AdjustmentLayer Layer, float[][] Luts, float Saturation, float Opacity, int Index);

    private LayerCompositor(Prepared[] layers, int rotation, bool flip, int? showMask)
    {
        _layers = layers;
        _rotation = rotation;
        _flip = flip;
        _showMask = showMask;
    }

    public static LayerCompositor? Create(ConversionSettings settings)
    {
        var stack = settings.Layers ?? LayerStack.Empty;
        int? show = settings.MaskLayer is { } m && m >= 0 && m < stack.Count ? m : null;
        var prepared = new List<Prepared>();
        for (int i = 0; i < stack.Count; i++)
        {
            var l = stack[i];
            bool shown = show == i;
            if (!shown && (!l.Enabled || l.Opacity <= 0 || l.IsNeutral || l.Mask.IsEmpty)) continue;
            prepared.Add(new Prepared(l, BuildLuts(l), (float)l.Saturation, (float)Math.Clamp(l.Opacity, 0, 1), i));
        }
        return prepared.Count == 0 ? null : new LayerCompositor([.. prepared], settings.Rotation, settings.FlipHorizontal, show);
    }

    /// <summary>
    /// The masks for <paramref name="area"/> of an oriented image (or a part of one), one per prepared layer.
    /// Call once per region, then <see cref="Apply"/> for each pixel.
    /// </summary>
    public float[]?[] Masks(RgbImage16 image, PixelRect area)
    {
        var region = image.Region;
        double frameW = image.Width / region.Width, frameH = image.Height / region.Height;
        double offX = region.X * frameW, offY = region.Y * frameH;
        return [.. _layers.Select(p => p.Layer.Mask.IsFull
            ? null
            : p.Layer.Mask.Rasterize(frameW, frameH, offX, offY, area, _rotation, _flip))];
    }

    /// <summary>Applies the layers to one row of display values (r, g, b interleaved); <paramref name="row"/> is the
    /// row of the mask region.</summary>
    public void ApplyRow(float[]?[] masks, int row, int width, float[] buffer)
    {
        int m = row * width;
        for (int k = 0; k < width * 3; k += 3, m++)
        {
            float r = buffer[k], g = buffer[k + 1], b = buffer[k + 2];
            Apply(masks, m, ref r, ref g, ref b);
            buffer[k] = r; buffer[k + 1] = g; buffer[k + 2] = b;
        }
    }

    /// <summary>Applies the layers to one display pixel; <paramref name="index"/> is its position in the mask region.</summary>
    public void Apply(float[]?[] masks, int index, ref float r, ref float g, ref float b)
    {
        for (int k = 0; k < _layers.Length; k++)
        {
            var p = _layers[k];
            float m = masks[k] is { } mask ? mask[index] : 1f;
            if (_showMask == p.Index)
            {
                // Red overlay where the layer is painted.
                float a = 0.6f * m;
                r += (1f - r) * a; g *= 1f - a; b *= 1f - a;
                continue;
            }
            float w = m * p.Opacity;
            if (w <= 0f) continue;
            float nr = Lookup(p.Luts[0], r), ng = Lookup(p.Luts[1], g), nb = Lookup(p.Luts[2], b);
            if (p.Saturation != 1f)
            {
                float luma = 0.2126f * nr + 0.7152f * ng + 0.0722f * nb;
                nr = Math.Clamp(luma + (nr - luma) * p.Saturation, 0f, 1f);
                ng = Math.Clamp(luma + (ng - luma) * p.Saturation, 0f, 1f);
                nb = Math.Clamp(luma + (nb - luma) * p.Saturation, 0f, 1f);
            }
            r += (nr - r) * w;
            g += (ng - g) * w;
            b += (nb - b) * w;
        }
    }

    private static float Lookup(float[] lut, float v)
    {
        float idx = Math.Clamp(v, 0f, 1f) * LutSize;
        int i = (int)idx;
        if (i >= LutSize) return lut[LutSize];
        return lut[i] + (lut[i + 1] - lut[i]) * (idx - i);
    }

    /// <summary>
    /// Display value → display value for each channel: white balance and exposure as gains on linear light,
    /// contrast as a power around 18 % grey, then the shadows/highlights curve of the main conversion.
    /// </summary>
    private static float[][] BuildLuts(AdjustmentLayer l)
    {
        // Same strength as the background's temperature/tint for digital photos (0.1 of the 3.6 log10 range).
        const double WbLog = 0.1 * NegativeConverter.DigitalLogRange;
        double ev = Math.Pow(2, l.Exposure);
        double[] gains =
        [
            ev * Math.Pow(10, WbLog * l.Temperature),
            ev * Math.Pow(10, -WbLog * l.Tint),
            ev * Math.Pow(10, -WbLog * l.Temperature),
        ];
        double c = Math.Clamp(l.Contrast, 0.1, 4);
        var luts = new float[3][];
        for (int ch = 0; ch < 3; ch++)
        {
            var lut = luts[ch] = new float[LutSize + 1];
            for (int i = 0; i <= LutSize; i++)
            {
                double lin = ColorMath.ToLinear(i / (double)LutSize, TransferFunction.Srgb) * gains[ch];
                if (c != 1 && lin > 0) lin = NegativeConverter.MidGrey * Math.Pow(lin / NegativeConverter.MidGrey, c);
                double p = ColorMath.LinearToSrgb(Math.Clamp(lin, 0, 1));
                lut[i] = (float)NegativeConverter.ShadowsHighlights(p, l.Shadows, l.Highlights);
            }
        }
        return luts;
    }
}
