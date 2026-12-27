using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class ColorGradingTests
{
    private static (float R, float G, float B) Apply(ConversionSettings s, float r, float g, float b)
    {
        var grading = ColorGrading.Create(s) ?? throw new InvalidOperationException("No grading");
        grading.Apply(ref r, ref g, ref b);
        return (r, g, b);
    }

    [Fact]
    public void NeutralSettings_CreateNoGrading()
    {
        Assert.Null(ColorGrading.Create(ConversionSettings.DefaultDigital));
        Assert.Null(ColorGrading.Create(ConversionSettings.DefaultDigital with { SelectiveColour = [new ColorRange { Hue = 30 }] }));
    }

    [Fact]
    public void HslRoundTrip()
    {
        foreach (var (r, g, b) in new[] { (0.9, 0.2, 0.1), (0.1, 0.6, 0.3), (0.2, 0.3, 0.95), (0.5, 0.5, 0.5) })
        {
            var (h, s, l) = ColorGrading.RgbToHsl(r, g, b);
            var (r2, g2, b2) = ColorGrading.HslToRgb(h, s, l);
            Assert.Equal(r, r2, 6); Assert.Equal(g, g2, 6); Assert.Equal(b, b2, 6);
        }
    }

    [Fact]
    public void ShadowWheel_TintsShadows_LeavesHighlightsAndBlack()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            ColourBalance = new ColorBalance { Shadows = new ColorWheel { Hue = 225, Amount = 1 } },   // blue
        };
        var dark = Apply(s, 0.2f, 0.2f, 0.2f);
        Assert.True(dark.B > dark.R + 0.05, $"Shadows should turn blue: {dark}");
        var light = Apply(s, 0.95f, 0.95f, 0.95f);
        Assert.InRange(light.B - light.R, -0.01, 0.01);
        var black = Apply(s, 0f, 0f, 0f);
        Assert.Equal(0f, black.B, 3);
    }

    [Fact]
    public void HighlightWheel_TintsHighlights()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            ColourBalance = new ColorBalance { Highlights = new ColorWheel { Hue = 40, Amount = 1 } },  // warm
        };
        var light = Apply(s, 0.8f, 0.8f, 0.8f);
        Assert.True(light.R > light.B + 0.05, $"Highlights should turn warm: {light}");
        var dark = Apply(s, 0.1f, 0.1f, 0.1f);
        Assert.InRange(dark.R - dark.B, -0.02, 0.02);
    }

    [Fact]
    public void SelectiveColour_ChangesOnlyTheSelectedHue()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            SelectiveColour = [new ColorRange { Hue = 120, Saturation = -1 }],   // greens → grey
        };
        var green = Apply(s, 0.2f, 0.7f, 0.2f);
        Assert.InRange(Math.Max(green.R, Math.Max(green.G, green.B)) - Math.Min(green.R, Math.Min(green.G, green.B)), 0, 0.01);
        var red = Apply(s, 0.8f, 0.2f, 0.15f);
        Assert.Equal((0.8f, 0.2f, 0.15f), red);
        var grey = Apply(s, 0.5f, 0.5f, 0.5f);
        Assert.Equal((0.5f, 0.5f, 0.5f), grey);
    }

    [Fact]
    public void SelectiveColour_HueShiftAndLightness()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            SelectiveColour = [new ColorRange { Hue = 0, HueShift = 30, Lightness = 1 }],
        };
        var (r, g, b) = Apply(s, 0.8f, 0.1f, 0.1f);
        var (h, _, l) = ColorGrading.RgbToHsl(r, g, b);
        Assert.InRange(h, 25, 35);         // red → orange
        Assert.True(l > 0.45 + 0.1);       // lighter (was 0.45)
    }

    [Fact]
    public void RangeWeight_FadesOutAndWrapsAround()
    {
        var range = new ColorRange { Hue = 350, Width = 20, Smoothness = 20 };
        Assert.Equal(1, range.Weight(358, 1), 6);      // within the full-strength width
        Assert.InRange(range.Weight(5, 1), 0.5, 1);    // fall-off continues across 0°
        Assert.InRange(range.Weight(15, 1), 0.01, 0.99); // in the fall-off
        Assert.Equal(0, range.Weight(40, 1));
        Assert.Equal(0, range.Weight(350, 0));          // grey has no hue
    }

    [Fact]
    public void Mask_GreysOutOtherColours()
    {
        var s = ConversionSettings.DefaultDigital with { SelectiveColour = [new ColorRange { Hue = 120 }], MaskRange = 0 };
        var red = Apply(s, 0.8f, 0.2f, 0.15f);
        Assert.InRange(red.R - red.B, -0.001, 0.001);
        var green = Apply(s, 0.2f, 0.7f, 0.2f);
        Assert.Equal(0.2f, green.R, 4); Assert.Equal(0.7f, green.G, 4); Assert.Equal(0.2f, green.B, 4);
    }

    [Fact]
    public void SwitchedOff_GroupsHaveNoEffect()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            ColourBalance = new ColorBalance { Midtones = new ColorWheel { Hue = 0, Amount = 1 } },
            SelectiveColour = [new ColorRange { Hue = 0, Saturation = 1 }],
        };
        var off = s.WithEnabled(Adjustment.ColourBalanceGroup | Adjustment.SelectiveColourGroup, false).Effective();
        Assert.Null(ColorGrading.Create(off));
    }

    [Fact]
    public void Grading_SurvivesJson()
    {
        var s = ConversionSettings.DefaultDigital with
        {
            ColourBalance = new ColorBalance { Highlights = new ColorWheel { Hue = 40, Amount = 0.3, Lightness = -0.1 } },
            SelectiveColour = [new ColorRange { Hue = 30, Width = 40, Saturation = 0.5 }, new ColorRange { Hue = 220, HueShift = -10 }],
            MaskRange = 1,
        };
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var back = System.Text.Json.JsonSerializer.Deserialize<ConversionSettings>(System.Text.Json.JsonSerializer.Serialize(s, options), options)!;
        Assert.Equal(s with { MaskRange = null }, back);   // the preview mask is never saved
        Assert.Equal(2, back.SelectiveColour.Count);
    }

    [Theory]
    [InlineData("[]", 0)]
    [InlineData("null", 0)]
    [InlineData("{\"Ranges\":[]}", 0)]
    [InlineData("{\"Ranges\":[{\"Hue\":30}]}", 1)]
    [InlineData("[{\"Hue\":30},{\"Hue\":200}]", 2)]
    public void ColourRanges_ReadAllStoredForms(string json, int count)
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<ConversionSettings>($"{{\"SelectiveColour\":{json}}}")!;
        Assert.NotNull(settings.SelectiveColour);
        Assert.Equal(count, settings.SelectiveColour.Count);
    }

    [Fact]
    public void ColourRanges_AreWrittenAsArray()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new ColorRangeSet([new ColorRange { Hue = 30 }]));
        Assert.StartsWith("[", json);
    }
}
