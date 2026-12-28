using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// Film grain added on top of the finished picture. The pattern is a fixed function of the pixel position in the
/// whole frame, so zoom, loupe, crops and export show the same grain. In a downscaled image it is weakened the way
/// real grain is when pixels are averaged, so the preview looks like a scaled-down export. Immutable and thread-safe.
/// </summary>
public sealed class FilmGrain
{
    public const double MinSize = 1, MaxSize = 8;

    /// <summary>Standard deviation of the grain in mid-grey (display values 0..1) at full amount.</summary>
    internal const double MaxDeviation = 0.1;

    // Two repeating noise tiles of coprime sizes are added: the sum only repeats after TileA × TileB pixels.
    private const int TileA = 509, TileB = 557;

    private readonly double _amount, _sigma;
    private readonly float _colour;

    private FilmGrain(ConversionSettings s)
    {
        _amount = Math.Clamp(s.GrainAmount, 0, 1) * MaxDeviation;
        _sigma = Math.Clamp(s.GrainSize, MinSize, MaxSize) / 2;
        _colour = (float)Math.Clamp(s.GrainColour, 0, 1);
    }

    /// <summary>Null when the settings add no grain. Expects <see cref="ConversionSettings.Effective"/> settings.</summary>
    public static FilmGrain? Create(ConversionSettings s) => s.GrainAmount > 0 ? new FilmGrain(s) : null;

    /// <summary>The grain for one image (or cut-out of the frame) at its scale.</summary>
    internal Field For(RgbImage16 image)
    {
        double scale = Math.Max(1, image.Scale);
        var region = image.Region;
        return new Field(
            Tiles(_sigma / scale),
            (float)(_amount * Averaged(_sigma, (int)Math.Round(scale))),
            _colour,
            (int)Math.Round(region.X * image.Width / region.Width),
            (int)Math.Round(region.Y * image.Height / region.Height));
    }

    /// <summary>What is left of the grain's standard deviation when n × n pixels are averaged into one.</summary>
    private static double Averaged(double sigma, int n)
    {
        double sum = n;
        for (int d = 1; d < n; d++) sum += 2 * (n - d) * Math.Exp(-d * d / (4 * sigma * sigma));
        return sum / ((double)n * n);   // variance along one axis = deviation over both
    }

    internal sealed class Field((float[] A, float[] B) tiles, float strength, float colour, int offsetX, int offsetY)
    {
        /// <summary>Adds grain to a row of display values (r, g, b interleaved) that starts at pixel
        /// (<paramref name="x"/>, <paramref name="y"/>) of the image.</summary>
        public void ApplyRow(int x, int y, int width, float[] buffer)
        {
            x += offsetX;
            y += offsetY;
            // Mono grain shared by the channels, mixed with one independent pattern per channel (kept at unit deviation).
            float mono = strength, own = 0;
            if (colour > 0)
            {
                float norm = strength / MathF.Sqrt((1 - colour) * (1 - colour) + colour * colour);
                mono = (1 - colour) * norm;
                own = colour * norm;
            }
            for (int i = 0, k = 0; i < width; i++, k += 3)
            {
                float r = buffer[k], g = buffer[k + 1], b = buffer[k + 2];
                float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                // Strongest in the midtones; pure black and white stay clean.
                float weight = 4 * luma * (1 - luma);
                if (weight <= 0) continue;
                float shared = mono * Noise(x + i, y, 0);
                float dr = shared, dg = shared, db = shared;
                if (own > 0)
                {
                    dr += own * Noise(x + i, y, 1);
                    dg += own * Noise(x + i, y, 2);
                    db += own * Noise(x + i, y, 3);
                }
                buffer[k] = Math.Clamp(r + weight * dr, 0f, 1f);
                buffer[k + 1] = Math.Clamp(g + weight * dg, 0f, 1f);
                buffer[k + 2] = Math.Clamp(b + weight * db, 0f, 1f);
            }
        }

        /// <summary>Pattern number <paramref name="n"/>: the same tiles, shifted far apart.</summary>
        private float Noise(int x, int y, int n) =>
            (tiles.A[(y + n * 131) % TileA * TileA + (x + n * 127) % TileA] +
             tiles.B[(y + n * 71) % TileB * TileB + (x + n * 197) % TileB]) * 0.70710678f;
    }

    #region Noise tiles

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<int, (float[], float[])> Cache = [];

    /// <summary>The tiles for a blur, kept because every render (e.g. while dragging the amount) needs them.</summary>
    private static (float[], float[]) Tiles(double sigma)
    {
        int key = (int)Math.Round(sigma * 100);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var tiles)) return tiles;
            if (Cache.Count >= 8) Cache.Clear();
            return Cache[key] = (BuildTile(TileA, key / 100.0, 1), BuildTile(TileB, key / 100.0, 2));
        }
    }

    /// <summary>Gaussian noise blurred with wrap-around (so the tile repeats seamlessly), mean 0 and deviation 1.</summary>
    private static float[] BuildTile(int size, double sigma, int seed)
    {
        var random = new Random(seed);   // a seeded Random gives the same sequence on every platform
        var tile = new float[size * size];
        for (int i = 0; i < tile.Length; i++)
            tile[i] = (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));

        int radius = (int)Math.Ceiling(3 * sigma);
        if (sigma >= 0.2)
        {
            var kernel = new float[2 * radius + 1];
            for (int d = -radius; d <= radius; d++) kernel[d + radius] = (float)Math.Exp(-d * d / (2 * sigma * sigma));
            // Each pass blurs along the rows and transposes, so two passes blur both ways.
            for (int pass = 0; pass < 2; pass++)
            {
                var src = tile;
                var dst = new float[tile.Length];
                Parallel.For(0, size, y =>
                {
                    for (int x = 0; x < size; x++)
                    {
                        float sum = 0;
                        for (int d = -radius; d <= radius; d++) sum += kernel[d + radius] * src[y * size + (x + d + size) % size];
                        dst[x * size + y] = sum;
                    }
                });
                tile = dst;
            }
        }

        double mean = tile.Average(v => (double)v);
        double deviation = Math.Sqrt(tile.Average(v => (v - mean) * (v - mean)));
        for (int i = 0; i < tile.Length; i++) tile[i] = (float)((tile[i] - mean) / deviation);
        return tile;
    }

    #endregion
}
