using System;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>
/// Keeps the rendered background (everything except the adjustment layers and film grain) of one area of one image. When only the
/// layers change they are put on again over the kept background, and while a mask is being painted only around the
/// brush. Not thread-safe: each view (preview, zoom detail) has its own, used from one render at a time.
/// </summary>
internal sealed class LayeredRender
{
    private ConversionSettings? _key;
    private RgbImage16? _image;
    private PixelRect _area;
    private FilmLevels? _levels;
    private float[]? _background;
    private NegativeRenderer? _base;

    /// <summary>The settings that decide the background: the same settings without layers and grain.</summary>
    public static ConversionSettings BackgroundKey(ConversionSettings s) =>
        s with
        {
            Layers = LayerStack.Empty, MaskLayer = null,
            GrainAmount = 0, GrainSize = ConversionSettings.Default.GrainSize, GrainColour = 0,
            Disabled = s.Disabled & ~(Adjustment.LayersGroup | Adjustment.GrainGroup),
        };

    /// <summary>Forget the background (e.g. the destination buffer was overwritten by something else).</summary>
    public void Invalidate() => _background = null;

    /// <summary>
    /// Renders <paramref name="area"/> of <paramref name="image"/> into <paramref name="destination"/> (BGRA, area
    /// top-left at 0, 0). With <paramref name="dirty"/> (normalized coordinates of the whole oriented frame) only
    /// that part is redone; the caller guarantees the destination still holds the previous result of this object.
    /// Returns the renderer for these settings (layers included), e.g. for the loupe.
    /// </summary>
    public NegativeRenderer Render(RgbImage16 image, PixelRect area, FilmLevels levels, ConversionSettings settings,
                                   byte[] destination, int stride, NormalizedRect? dirty)
    {
        var key = BackgroundKey(settings);
        if (_background is null || !ReferenceEquals(image, _image) || area != _area || levels != _levels || key != _key)
        {
            _base = new NegativeRenderer(image.Transfer, levels, key);
            _background = _base.RenderBackground(image, area);
            (_key, _image, _area, _levels) = (key, image, area, levels);
            dirty = null;
        }

        var renderer = _base!.WithLayers(settings);
        var part = dirty is { } d ? ToPixels(d, image) : area;
        NegativeRenderer.CompositeBgra(image, area, _background, renderer.Layers, destination, stride, part, renderer.Grain);
        return renderer;
    }

    /// <summary>A rectangle of the whole frame (normalized) in pixels of <paramref name="image"/>, which may be a
    /// cut-out of the frame (<see cref="RgbImage16.Region"/>), with a pixel of margin.</summary>
    private static PixelRect ToPixels(NormalizedRect r, RgbImage16 image)
    {
        var region = image.Region;
        double sx = image.Width / region.Width, sy = image.Height / region.Height;
        int x0 = (int)Math.Floor((r.X - region.X) * sx) - 1, y0 = (int)Math.Floor((r.Y - region.Y) * sy) - 1;
        int x1 = (int)Math.Ceiling((r.X + r.Width - region.X) * sx) + 1, y1 = (int)Math.Ceiling((r.Y + r.Height - region.Y) * sy) + 1;
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0);
        x1 = Math.Min(image.Width, x1); y1 = Math.Min(image.Height, y1);
        return new PixelRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>The smallest rectangle holding both (null = nothing yet).</summary>
    public static NormalizedRect Union(NormalizedRect? a, NormalizedRect b)
    {
        if (a is not { } r) return b;
        double x0 = Math.Min(r.X, b.X), y0 = Math.Min(r.Y, b.Y);
        double x1 = Math.Max(r.X + r.Width, b.X + b.Width), y1 = Math.Max(r.Y + r.Height, b.Y + b.Height);
        return new NormalizedRect(x0, y0, x1 - x0, y1 - y0);
    }
}
