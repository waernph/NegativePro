using System.Text.Json;
using System.Text.Json.Serialization;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class AdjustmentToggleTests
{
    private static readonly ConversionSettings Edited = ConversionSettings.Default with
    {
        Exposure = 0.7, Contrast = 1.4, Highlights = -0.3, Shadows = 0.4, BlackClipPercent = 1, WhiteClipPercent = 2,
        Temperature = 0.2, Tint = -0.1, Saturation = 1.3, Balance = new Rgb(0.01, 0, -0.02),
        Curves = CurveSet.Identity.With(0, new ToneCurve([new(0, 0.1), new(1, 1)]))
                                  .With(2, new ToneCurve([new(0, 0), new(0.5, 0.6), new(1, 1)])),
    };

    [Fact]
    public void Nothing_disabled_means_settings_act_as_they_are()
    {
        Assert.Same(Edited, Edited.Effective());
    }

    [Fact]
    public void Single_adjustment_off_uses_its_neutral_value_and_keeps_the_stored_one()
    {
        var s = Edited.WithEnabled(Adjustment.Contrast, false);
        var e = s.Effective();
        Assert.Equal(1.0, e.Contrast);
        Assert.Equal(0.7, e.Exposure);
        Assert.Equal(1.4, s.Contrast);                         // value kept for when it is switched on again
        Assert.Equal(Edited, s.WithEnabled(Adjustment.Contrast, true));
    }

    [Fact]
    public void Group_off_neutralises_the_whole_group_only()
    {
        var tone = Edited.WithEnabled(Adjustment.ToneGroup, false).Effective();
        Assert.Equal((0.0, 1.0, 0.0, 0.0, 0.1, 0.1),
                     (tone.Exposure, tone.Contrast, tone.Highlights, tone.Shadows, tone.BlackClipPercent, tone.WhiteClipPercent));
        Assert.Equal(1.3, tone.Saturation);

        var colour = Edited.WithEnabled(Adjustment.ColourGroup, false).Effective();
        Assert.Equal((0.0, 0.0, 1.0, Rgb.Zero), (colour.Temperature, colour.Tint, colour.Saturation, colour.Balance));
        Assert.Equal(0.7, colour.Exposure);

        Assert.True(Edited.WithEnabled(Adjustment.CurvesGroup, false).Effective().Curves.IsIdentity);
    }

    [Fact]
    public void Single_curve_channel_off()
    {
        var e = Edited.WithEnabled(Adjustment.CurveLuminance, false).Effective();
        Assert.True(e.Curves.Luminance.IsIdentity);
        Assert.Equal(Edited.Curves.Green, e.Curves.Green);
    }

    [Fact]
    public void Switched_off_adjustment_does_not_change_the_render()
    {
        var image = SyntheticNegative.Create(90, 60);
        var plain = ConversionSettings.Default;
        var off = (plain with { Exposure = 1.5, Saturation = 0.2 })
            .WithEnabled(Adjustment.Exposure, false).WithEnabled(Adjustment.ColourGroup, false);
        var a = NegativeConverter.Render16(image, NegativeConverter.Analyze(image, plain), plain);
        var b = NegativeConverter.Render16(image, NegativeConverter.Analyze(image, off), off);
        Assert.Equal(a.Data, b.Data);
    }

    [Fact]
    public void Disabled_flags_survive_json()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var s = Edited.WithEnabled(Adjustment.Contrast | Adjustment.CurvesGroup, false);
        var json = JsonSerializer.Serialize(s, options);
        Assert.Contains("Contrast, CurvesGroup", json);
        Assert.Equal(s, JsonSerializer.Deserialize<ConversionSettings>(json, options));
    }
}
