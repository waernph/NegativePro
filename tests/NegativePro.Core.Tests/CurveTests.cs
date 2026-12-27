using System.Text.Json;
using System.Text.Json.Serialization;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class CurveTests
{
    [Fact]
    public void Identity_curve_returns_input()
    {
        foreach (var x in new[] { 0, 0.1, 0.5, 0.93, 1 })
            Assert.Equal(x, ToneCurve.Identity.Evaluate(x), 6);
        Assert.True(ToneCurve.Identity.IsIdentity);
    }

    [Fact]
    public void Curve_passes_through_its_points_and_stays_monotone()
    {
        var curve = new ToneCurve([new(0, 0), new(0.25, 0.15), new(0.5, 0.5), new(0.75, 0.85), new(1, 1)]);
        Assert.Equal(0.15, curve.Evaluate(0.25), 6);
        Assert.Equal(0.85, curve.Evaluate(0.75), 6);
        double prev = -1;
        for (int i = 0; i <= 1000; i++)
        {
            double y = curve.Evaluate(i / 1000.0);
            Assert.True(y >= prev - 1e-12, $"not monotone at {i}");
            prev = y;
        }
    }

    [Fact]
    public void Points_are_sorted_clamped_and_kept_apart()
    {
        var curve = new ToneCurve([new(1.2, 1), new(0.5, -0.3), new(0, 0), new(0.501, 0.9)]);
        Assert.Equal([new(0, 0), new(0.5, 0), new(1, 1)], curve.Points);
    }

    [Fact]
    public void Add_move_and_remove_points()
    {
        var (curve, index) = ToneCurve.Identity.AddPoint(0.5, 0.5);
        Assert.Equal(1, index);
        curve = curve.MovePoint(1, 0.99, 0.7);          // can't pass the end point
        Assert.True(curve.Points[1].X <= 1 - ToneCurve.MinGap + 1e-9);
        Assert.Equal(0.7, curve.Points[1].Y);
        Assert.Equal(curve, curve.RemovePoint(0));      // end points stay
        Assert.True(curve.RemovePoint(1).IsIdentity);
    }

    [Fact]
    public void Curves_survive_json_round_trip()
    {
        var settings = ConversionSettings.Default with
        {
            Curves = CurveSet.Identity.With(0, new ToneCurve([new(0, 0.05), new(0.5, 0.6), new(1, 1)]))
        };
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var back = JsonSerializer.Deserialize<ConversionSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(settings.Curves, back.Curves);
        Assert.Equal(settings, back);

        var old = JsonSerializer.Deserialize<ConversionSettings>("{\"Exposure\":0.5}", options)!;
        Assert.True(old.Curves.IsIdentity);
    }

    [Fact]
    public void Channel_curve_changes_only_that_channel_and_luminance_curve_keeps_hue()
    {
        var image = SyntheticNegative.Create(120, 80);
        var levels = NegativeConverter.Analyze(image, ConversionSettings.Default);
        var plain = NegativeConverter.Render16(image, levels, ConversionSettings.Default);

        var redUp = ConversionSettings.Default with
        {
            Curves = CurveSet.Identity.With(1, new ToneCurve([new(0, 0), new(0.5, 0.7), new(1, 1)]))
        };
        var red = NegativeConverter.Render16(image, levels, redUp);
        double dr = 0, dg = 0, db = 0;
        for (int i = 0; i < plain.Data.Length; i += 3)
        {
            dr += red.Data[i] - plain.Data[i];
            dg += Math.Abs(red.Data[i + 1] - plain.Data[i + 1]);
            db += Math.Abs(red.Data[i + 2] - plain.Data[i + 2]);
        }
        Assert.True(dr > 0);
        Assert.Equal(0, dg);
        Assert.Equal(0, db);

        var brighter = ConversionSettings.Default with
        {
            Curves = CurveSet.Identity.With(0, new ToneCurve([new(0, 0), new(0.4, 0.5), new(1, 1)]))
        };
        var lum = NegativeConverter.Render16(image, levels, brighter);
        int checkedPixels = 0;
        for (int i = 0; i < plain.Data.Length; i += 3)
        {
            double r0 = plain.Data[i], g0 = plain.Data[i + 1], b0 = plain.Data[i + 2];
            double r1 = lum.Data[i], g1 = lum.Data[i + 1], b1 = lum.Data[i + 2];
            if (Math.Max(r1, Math.Max(g1, b1)) > 64000 || Math.Min(r0, Math.Min(g0, b0)) < 8000) continue; // clipped / near black
            Assert.True(r1 + g1 + b1 > r0 + g0 + b0);
            // Same channel ratios = same hue and saturation.
            Assert.Equal(r0 / g0, r1 / g1, 2);
            Assert.Equal(b0 / g0, b1 / g1, 2);
            checkedPixels++;
        }
        Assert.True(checkedPixels > 100);
    }
}
