using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

/// <summary>Adjustment layers with painted masks (Foto workspace).</summary>
public class AdjustmentLayerTests
{
    /// <summary>Uniform mid-grey sRGB image.</summary>
    private static RgbImage16 Grey(int w, int h, int value = 118)
    {
        var data = new ushort[w * h * 3];
        Array.Fill(data, (ushort)(value * 257));
        return new RgbImage16(w, h, data, TransferFunction.Srgb);
    }

    private static byte[] Render(RgbImage16 image, ConversionSettings settings)
    {
        var renderer = new NegativeRenderer(image.Transfer, NegativeConverter.Analyze(image, settings), settings);
        var buffer = new byte[image.Width * image.Height * 4];
        renderer.RenderBgra(image, new PixelRect(0, 0, image.Width, image.Height), buffer, image.Width * 4);
        return buffer;
    }

    private static int G(byte[] bgra, int width, int x, int y) => bgra[(y * width + x) * 4 + 1];

    private static ConversionSettings WithLayer(AdjustmentLayer layer) =>
        ConversionSettings.DefaultDigital with { Layers = [layer] };

    /// <summary>A horizontal stroke through the middle of the image.</summary>
    private static BrushStroke MiddleStroke(bool erase = false, double flow = 1) => new()
    {
        Size = 0.1, Hardness = 0.8, Flow = flow, Erase = erase, Points = [0.2, 0.5, 0.8, 0.5],
    };

    [Fact]
    public void NoLayers_NoCompositor()
    {
        Assert.Null(LayerCompositor.Create(ConversionSettings.DefaultDigital));
        Assert.Null(LayerCompositor.Create(WithLayer(new AdjustmentLayer { Exposure = 1 })));          // empty mask
        Assert.Null(LayerCompositor.Create(WithLayer(new AdjustmentLayer { Mask = LayerMask.Full })));  // no adjustment
        Assert.Null(LayerCompositor.Create(WithLayer(new AdjustmentLayer { Mask = LayerMask.Full, Exposure = 1, Enabled = false })));
    }

    [Fact]
    public void FilledLayer_ActsEverywhere_AndOpacityScalesIt()
    {
        var image = Grey(20, 10);
        int baseG = G(Render(image, ConversionSettings.DefaultDigital), 20, 5, 5);
        var full = Render(image, WithLayer(new AdjustmentLayer { Mask = LayerMask.Full, Exposure = 1 }));
        var half = Render(image, WithLayer(new AdjustmentLayer { Mask = LayerMask.Full, Exposure = 1, Opacity = 0.5 }));

        int fullG = G(full, 20, 5, 5), halfG = G(half, 20, 5, 5);
        // +1 EV doubles linear light: sRGB 118 (~18 %) → ~36 % → ~163.
        Assert.InRange(fullG, 158, 168);
        Assert.Equal(fullG, G(full, 20, 0, 0));
        Assert.InRange(halfG, (baseG + fullG) / 2 - 1, (baseG + fullG) / 2 + 1);
    }

    [Fact]
    public void PaintedStroke_OnlyChangesThePaintedArea()
    {
        var image = Grey(200, 100);
        int baseG = G(Render(image, ConversionSettings.DefaultDigital), 200, 0, 0);
        var mask = LayerMask.Empty.WithStroke(MiddleStroke());
        var buf = Render(image, WithLayer(new AdjustmentLayer { Mask = mask, Exposure = -1 }));

        Assert.True(G(buf, 200, 100, 50) < baseG - 20);   // on the stroke: darker
        Assert.Equal(baseG, G(buf, 200, 100, 5));         // far above it: untouched
        Assert.Equal(baseG, G(buf, 200, 5, 50));          // before its start (radius 20 px): untouched
    }

    [Fact]
    public void Eraser_RemovesWhatWasPainted()
    {
        var mask = LayerMask.Full.WithStroke(MiddleStroke(erase: true));
        var values = mask.Rasterize(200, 100, new PixelRect(0, 0, 200, 100), 0, false);
        Assert.Equal(0f, values[50 * 200 + 100], 3);
        Assert.Equal(1f, values[5 * 200 + 100], 3);

        var halfErased = LayerMask.Full.WithStroke(MiddleStroke(erase: true, flow: 0.5))
            .Rasterize(200, 100, new PixelRect(0, 0, 200, 100), 0, false);
        Assert.Equal(0.5f, halfErased[50 * 200 + 100], 3);
    }

    [Fact]
    public void InvertedMask_IsTheComplement()
    {
        var mask = LayerMask.Empty.WithStroke(MiddleStroke());
        var inverted = new LayerMask { Strokes = mask.Strokes, Inverted = true };
        var area = new PixelRect(0, 0, 200, 100);
        var a = mask.Rasterize(200, 100, area, 0, false);
        var b = inverted.Rasterize(200, 100, area, 0, false);
        for (int i = 0; i < a.Length; i += 37) Assert.Equal(1f, a[i] + b[i], 4);
    }

    [Fact]
    public void Mask_IsTheSameAtEveryScale()
    {
        var mask = LayerMask.Empty.WithStroke(MiddleStroke());
        var big = mask.Rasterize(400, 200, new PixelRect(0, 0, 400, 200), 0, false);
        var small = mask.Rasterize(100, 50, new PixelRect(0, 0, 100, 50), 0, false);
        // Same normalized points: (0.5, 0.5) on the stroke, (0.5, 0.3) at its soft edge, (0.5, 0.1) outside.
        foreach (var (nx, ny) in new[] { (0.5, 0.5), (0.5, 0.42), (0.5, 0.1) })
        {
            float vb = big[(int)(ny * 200) * 400 + (int)(nx * 400)];
            float vs = small[(int)(ny * 50) * 100 + (int)(nx * 100)];
            Assert.Equal(vb, vs, 1);
        }
    }

    [Fact]
    public void CroppedRender_LinesUpWithTheWholeFrame()
    {
        // The zoomed view renders a part of the image: the mask must land on the same pixels.
        var image = Grey(200, 100);
        var settings = WithLayer(new AdjustmentLayer { Mask = LayerMask.Empty.WithStroke(MiddleStroke()), Exposure = -1 });
        var whole = Render(image, settings);
        var part = image.Crop(new PixelRect(80, 30, 60, 40));
        var partBuf = Render(part, settings);
        for (int y = 0; y < 40; y += 3)
            for (int x = 0; x < 60; x += 3)
                Assert.Equal(G(whole, 200, 80 + x, 30 + y), G(partBuf, 60, x, y));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(180, true)]
    [InlineData(270, true)]
    public void MaskFollowsRotation(int rotation, bool flip)
    {
        // Paint in source coordinates near the top-left corner; after orienting, the mask must sit where that
        // corner of the picture went.
        var stroke = new BrushStroke { Size = 0.05, Hardness = 0.9, Points = [0.1, 0.1, 0.12, 0.1] };
        var mask = LayerMask.Empty.WithStroke(stroke);
        bool swap = rotation is 90 or 270;
        int w = swap ? 100 : 200, h = swap ? 200 : 100;
        var values = mask.Rasterize(w, h, new PixelRect(0, 0, w, h), rotation, flip);
        var (u, v) = LayerMask.SourceToOriented(0.11, 0.1, rotation, flip);
        Assert.True(values[(int)(v * h) * w + (int)(u * w)] > 0.9f);
        var (fu, fv) = LayerMask.SourceToOriented(0.9, 0.9, rotation, flip);
        Assert.Equal(0f, values[(int)(fv * h) * w + (int)(fu * w)]);
    }

    [Theory]
    [InlineData(0, false)] [InlineData(90, false)] [InlineData(180, false)] [InlineData(270, false)]
    [InlineData(0, true)] [InlineData(90, true)] [InlineData(180, true)] [InlineData(270, true)]
    public void OrientedAndSourceCoordinates_AreInverse(int rotation, bool flip)
    {
        var (u, v) = LayerMask.SourceToOriented(0.2, 0.7, rotation, flip);
        var (s, t) = LayerMask.OrientedToSource(u, v, rotation, flip);
        Assert.Equal(0.2, s, 9);
        Assert.Equal(0.7, t, 9);
    }

    [Fact]
    public void SourceToOriented_MatchesOrient()
    {
        // A single bright pixel at source (1, 0) of a 4×2 image; find it after orienting.
        var data = new ushort[4 * 2 * 3];
        data[1 * 3] = 65535;
        var src = new RgbImage16(4, 2, data, TransferFunction.Srgb);
        foreach (var (rot, flip) in new[] { (90, false), (180, false), (270, true), (0, true) })
        {
            var o = src.Orient(rot, flip);
            int idx = Array.FindIndex(Enumerable.Range(0, o.Width * o.Height).ToArray(), i => o.Data[i * 3] == 65535);
            var (u, v) = LayerMask.SourceToOriented(1.5 / 4, 0.5 / 2, rot, flip);
            Assert.Equal(idx % o.Width, (int)(u * o.Width));
            Assert.Equal(idx / o.Width, (int)(v * o.Height));
        }
    }

    [Fact]
    public void Layers_SurviveJson()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            Layers =
            [
                new AdjustmentLayer
                {
                    Name = "Himmel", Opacity = 0.7, Exposure = -0.5, Saturation = 1.2,
                    Mask = new LayerMask { Inverted = true }.WithStroke(MiddleStroke()),
                },
                new AdjustmentLayer { Name = "Ansikte", Enabled = false, Mask = LayerMask.Full, Shadows = 0.3 },
            ],
            MaskLayer = 0,
        };
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var json = System.Text.Json.JsonSerializer.Serialize(s, options);
        var back = System.Text.Json.JsonSerializer.Deserialize<ConversionSettings>(json, options)!;
        Assert.Equal(s with { MaskLayer = null }, back);
        Assert.Equal(LayerStack.Empty, System.Text.Json.JsonSerializer.Deserialize<ConversionSettings>("{}")!.Layers);
    }

    [Fact]
    public void LayersGroupSwitchedOff_HasNoEffect()
    {
        var s = WithLayer(new AdjustmentLayer { Mask = LayerMask.Full, Exposure = 1 }).WithEnabled(Adjustment.LayersGroup, false);
        Assert.Null(LayerCompositor.Create(s.Effective()));
    }

    private static BrushStroke Copy(BrushStroke s) =>
        new() { Erase = s.Erase, Size = s.Size, Hardness = s.Hardness, Flow = s.Flow, Points = [.. s.Points] };

    [Fact]
    public void CachedMask_EqualsAFreshOne()
    {
        // Painting: a mask is built on the cached raster of its earlier strokes. It must equal one drawn from scratch.
        var a = new BrushStroke { Size = 0.08, Hardness = 0.3, Flow = 0.6, Points = [0.1, 0.2, 0.5, 0.6, 0.9, 0.3] };
        var b = new BrushStroke { Size = 0.04, Erase = true, Flow = 0.8, Points = [0.2, 0.5, 0.8, 0.5] };
        var c = new BrushStroke { Size = 0.12, Hardness = 0.7, Flow = 0.5, Points = [0.6, 0.1, 0.6, 0.9] };
        // Large enough to be cached (small areas are not).
        var area = new PixelRect(0, 0, 731, 491);
        new LayerMask { Strokes = [a, b] }.Rasterize(731, 491, area, 90, true);              // cached
        var incremental = new LayerMask { Strokes = [a, b, c] }.Rasterize(731, 491, area, 90, true);
        var fresh = new LayerMask { Strokes = [Copy(a), Copy(b), Copy(c)] }.Rasterize(731, 491, area, 90, true);
        Assert.Equal(fresh, incremental);
    }

    [Fact]
    public void LayersOnACachedBackground_EqualAFullRender()
    {
        var image = Grey(120, 80, 90);
        var settings = WithLayer(new AdjustmentLayer
        {
            Mask = LayerMask.Empty.WithStroke(MiddleStroke()), Exposure = 0.7, Saturation = 0.5, Temperature = 0.3,
        }) with { Contrast = 1.2 };
        var renderer = new NegativeRenderer(image.Transfer, NegativeConverter.Analyze(image, settings), settings);
        var area = new PixelRect(0, 0, 120, 80);
        var full = new byte[120 * 80 * 4];
        renderer.RenderBgra(image, area, full, 120 * 4);
        var composite = new byte[120 * 80 * 4];
        NegativeRenderer.CompositeBgra(image, area, renderer.RenderBackground(image, area), renderer.Layers, composite, 120 * 4);
        Assert.Equal(full, composite);
    }

    [Fact]
    public void LayersWithSharpening_LineUpWithoutIt()
    {
        // With sharpening the layers go on band by band after the filter; on a flat image the result must match.
        var image = Grey(200, 900);
        var layer = new AdjustmentLayer { Mask = LayerMask.Empty.WithStroke(MiddleStroke()), Exposure = -1 };
        var plain = Render(image, WithLayer(layer));
        var sharpened = Render(image, WithLayer(layer) with { Sharpening = 1 });
        for (int y = 0; y < 900; y += 7)
            for (int x = 0; x < 200; x += 7)
                Assert.InRange(G(sharpened, 200, x, y) - G(plain, 200, x, y), -1, 1);
    }

    [Fact]
    public void PartialComposite_MatchesAFullOneInsideThePart()
    {
        // While painting only the area around the brush is redone over the previous result.
        var image = Grey(160, 100, 100);
        var before = WithLayer(new AdjustmentLayer { Mask = LayerMask.Empty.WithStroke(MiddleStroke()), Exposure = 1 });
        var stroke2 = new BrushStroke { Size = 0.05, Points = [0.3, 0.2, 0.35, 0.25] };
        var after = WithLayer(new AdjustmentLayer { Mask = LayerMask.Empty.WithStroke(MiddleStroke()).WithStroke(stroke2), Exposure = 1 });
        var renderer = new NegativeRenderer(image.Transfer, NegativeConverter.Analyze(image, before), before);
        var area = new PixelRect(0, 0, 160, 100);
        var background = renderer.RenderBackground(image, area);

        var incremental = new byte[160 * 100 * 4];
        NegativeRenderer.CompositeBgra(image, area, background, renderer.Layers, incremental, 160 * 4);
        // The new stroke reaches at most 0.05 × 160 = 8 px around its points (x 48..56, y 20..25).
        NegativeRenderer.CompositeBgra(image, area, background, renderer.WithLayers(after).Layers, incremental, 160 * 4,
            new PixelRect(36, 8, 34, 30));
        var full = new byte[160 * 100 * 4];
        NegativeRenderer.CompositeBgra(image, area, background, renderer.WithLayers(after).Layers, full, 160 * 4);
        Assert.Equal(full, incremental);
    }
}
