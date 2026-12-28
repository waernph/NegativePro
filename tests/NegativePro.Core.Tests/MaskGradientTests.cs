using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

/// <summary>Linear, radial and elliptical gradients in layer masks.</summary>
public class MaskGradientTests
{
    private const int W = 200, H = 100;

    private static BrushStroke New(MaskShape shape, double x0, double y0, double x1, double y1, bool constrain = false,
                                   double hardness = 0, bool erase = false, double flow = 1) =>
        MaskGradient.Create(shape, (x0, y0), (x1, y1), W, H, constrain, hardness, flow, erase);

    private static float[] Raster(BrushStroke s) =>
        LayerMask.Empty.WithStroke(s).Rasterize(W, H, new PixelRect(0, 0, W, H), 0, false);

    private static float At(float[] mask, int x, int y) => mask[y * W + x];

    private static double Distance(double[] p, int i, int j) =>
        Math.Sqrt(Math.Pow((p[2 * i] - p[2 * j]) * W, 2) + Math.Pow((p[2 * i + 1] - p[2 * j + 1]) * H, 2));

    [Fact]
    public void Linear_fades_from_start_to_end_and_covers_the_whole_width()
    {
        var m = Raster(New(MaskShape.Linear, 0.5, 0.2, 0.5, 0.8));
        Assert.Equal(1f, At(m, 0, 5));
        Assert.Equal(1f, At(m, 199, 19));
        Assert.InRange(At(m, 100, 50), 0.45f, 0.55f);
        Assert.Equal(0f, At(m, 30, 85));
        for (int y = 1; y < H; y++) Assert.True(At(m, 10, y) <= At(m, 10, y - 1));
    }

    [Fact]
    public void Diagonal_linear_gradient_is_perpendicular_in_pixels()
    {
        // Direction (1, 1) in pixels: points on the same anti-diagonal have the same value.
        var m = Raster(New(MaskShape.Linear, 0.25, 0.1, 0.55, 0.7));
        Assert.Equal(At(m, 80, 40), At(m, 90, 30), 4);
        Assert.InRange(At(m, 80, 40), 0.1f, 0.9f);
    }

    [Fact]
    public void Radial_is_a_circle_in_pixels()
    {
        var m = Raster(New(MaskShape.Radial, 0.5, 0.5, 0.65, 0.5, hardness: 0.5));   // radius 30 px
        Assert.Equal(1f, At(m, 100, 50));
        Assert.Equal(1f, At(m, 110, 50));
        Assert.Equal(At(m, 122, 50), At(m, 100, 72), 4);
        Assert.InRange(At(m, 122, 50), 0.05f, 0.95f);
        Assert.Equal(0f, At(m, 131, 50));
        Assert.Equal(0f, At(m, 100, 81));
    }

    [Fact]
    public void Ellipse_has_its_own_width_and_height_and_can_be_turned()
    {
        var e = New(MaskShape.Elliptical, 0.5, 0.5, 0.7, 0.6, hardness: 0.99);   // 40 × 10 px
        var m = Raster(e);
        Assert.Equal(1f, At(m, 135, 50));
        Assert.Equal(0f, At(m, 100, 65));

        // Drag the first axis straight down: the ellipse stands up, with the other axis unchanged.
        var turned = MaskGradient.MoveHandle(e, 1, 0.5, 0.9, W, H, false);
        m = Raster(turned);
        Assert.Equal(1f, At(m, 100, 85));
        Assert.Equal(0f, At(m, 135, 50));
        Assert.Equal(10, Distance(turned.Points, 0, 2), 6);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void Ellipse_axes_stay_perpendicular(int handle)
    {
        var p = MaskGradient.MoveHandle(New(MaskShape.Elliptical, 0.5, 0.5, 0.7, 0.8), handle, 0.62, 0.31, W, H, false).Points;
        double dot = (p[2] - p[0]) * W * (p[4] - p[0]) * W + (p[3] - p[1]) * H * (p[5] - p[1]) * H;
        Assert.Equal(0, dot, 6);
    }

    [Fact]
    public void Constrain_keeps_the_ellipse_angle_and_snaps_a_linear_gradient()
    {
        var e = MaskGradient.MoveHandle(New(MaskShape.Elliptical, 0.5, 0.5, 0.7, 0.6), 1, 0.8, 0.9, W, H, true).Points;
        Assert.Equal(0.5, e[3], 9);
        Assert.Equal(0.8, e[2], 9);
        var l = New(MaskShape.Linear, 0.5, 0.2, 0.52, 0.8, constrain: true).Points;
        Assert.Equal(0.5, l[2], 9);
    }

    [Fact]
    public void Moving_the_centre_keeps_the_shape()
    {
        foreach (var (shape, handle) in new[] { (MaskShape.Linear, 2), (MaskShape.Radial, 0), (MaskShape.Elliptical, 0) })
        {
            var g = New(shape, 0.3, 0.3, 0.5, 0.5);
            var moved = MaskGradient.MoveHandle(g, handle, 0.7, 0.6, W, H, false);
            double dx = moved.Points[0] - g.Points[0], dy = moved.Points[1] - g.Points[1];
            for (int i = 0; i < g.Points.Length; i += 2)
            {
                Assert.Equal(g.Points[i] + dx, moved.Points[i], 9);
                Assert.Equal(g.Points[i + 1] + dy, moved.Points[i + 1], 9);
            }
        }
    }

    [Fact]
    public void Collapsed_handles_never_give_a_degenerate_shape()
    {
        foreach (var shape in new[] { MaskShape.Linear, MaskShape.Radial, MaskShape.Elliptical })
        {
            var g = New(shape, 0.5, 0.5, 0.5, 0.5);
            foreach (bool constrain in new[] { false, true })
            {
                var moved = MaskGradient.MoveHandle(g, 1, 0.5, 0.5, W, H, constrain);
                Assert.All(moved.Points, p => Assert.True(double.IsFinite(p)));
                Assert.True(Distance(moved.Points, 0, 1) > 1);
            }
        }
    }

    [Fact]
    public void Gradients_combine_with_strokes_in_order_and_can_erase()
    {
        var area = new PixelRect(0, 0, W, H);
        var erased = LayerMask.Full.WithStroke(New(MaskShape.Radial, 0.5, 0.5, 0.65, 0.5, hardness: 0.5, erase: true, flow: 0.5))
            .Rasterize(W, H, area, 0, false);
        Assert.Equal(0.5f, At(erased, 100, 50), 3);
        Assert.Equal(1f, At(erased, 5, 5));

        var eraser = new BrushStroke { Size = 0.1, Hardness = 0.9, Erase = true, Points = [0.5, 0.1] };
        var m = LayerMask.Empty.WithStroke(New(MaskShape.Linear, 0.5, 0.5, 0.5, 0.9)).WithStroke(eraser).Rasterize(W, H, area, 0, false);
        Assert.Equal(0f, At(m, 100, 10), 3);
        Assert.Equal(1f, At(m, 20, 10), 3);
    }

    [Theory]
    [InlineData(90, false)] [InlineData(180, true)] [InlineData(270, true)] [InlineData(0, true)]
    public void Gradients_follow_rotation(int rotation, bool flip)
    {
        foreach (var shape in new[] { MaskShape.Linear, MaskShape.Radial, MaskShape.Elliptical })
        {
            var mask = LayerMask.Empty.WithStroke(New(shape, 0.3, 0.4, 0.5, 0.6));
            var plain = mask.Rasterize(W, H, new PixelRect(0, 0, W, H), 0, false);
            bool swap = rotation is 90 or 270;
            int w = swap ? H : W, h = swap ? W : H;
            var turned = mask.Rasterize(w, h, new PixelRect(0, 0, w, h), rotation, flip);
            for (int y = 0; y < H; y += 7)
                for (int x = 0; x < W; x += 7)
                {
                    var (u, v) = LayerMask.SourceToOriented((x + 0.5) / W, (y + 0.5) / H, rotation, flip);
                    Assert.Equal(At(plain, x, y), turned[(int)(v * h) * w + (int)(u * w)], 3);
                }
        }
    }

    [Fact]
    public void A_part_of_the_frame_matches_the_whole()
    {
        foreach (var shape in new[] { MaskShape.Linear, MaskShape.Radial, MaskShape.Elliptical })
        {
            var mask = LayerMask.Empty.WithStroke(New(shape, 0.5, 0.5, 0.8, 0.7));
            var whole = mask.Rasterize(W, H, new PixelRect(0, 0, W, H), 0, false);
            var part = mask.Rasterize(W, H, 60, 20, new PixelRect(10, 5, 70, 50), 0, false);   // starts at (70, 25)
            for (int y = 0; y < 50; y++)
                for (int x = 0; x < 70; x++)
                    Assert.Equal(At(whole, 70 + x, 25 + y), part[y * 70 + x], 5);
        }
    }

    [Fact]
    public void Gradients_survive_json_and_old_strokes_are_brush_strokes()
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var g = New(MaskShape.Elliptical, 0.5, 0.5, 0.7, 0.6, hardness: 0.3, erase: true);
        Assert.Equal(g, System.Text.Json.JsonSerializer.Deserialize<BrushStroke>(System.Text.Json.JsonSerializer.Serialize(g, options), options));
        Assert.Equal(MaskShape.Brush, System.Text.Json.JsonSerializer.Deserialize<BrushStroke>("""{"Size":0.1,"Points":[0.1,0.2]}""", options)!.Shape);
    }
}
