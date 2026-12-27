using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public sealed class FilmProfileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negpro-profiles-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly CurveSet SomeCurves = CurveSet.Identity.With(0, new ToneCurve([new(0, 0.05), new(0.5, 0.6), new(1, 1)]));

    [Fact]
    public void Applying_a_profile_keeps_what_belongs_to_the_frame()
    {
        var frame = ConversionSettings.Default with
        {
            FilmBase = new Rgb(0.9, 0.4, 0.2), Crop = new NormalizedRect(0.1, 0.1, 0.8, 0.8), Rotation = 90,
            Exposure = 0.7, Balance = new Rgb(0.05, 0, -0.05), Saturation = 0.5, Disabled = Adjustment.Saturation,
        };
        var profile = new FilmProfile { Name = "Ektar 100", Saturation = 1.1, Highlights = -0.5, Curves = SomeCurves };

        var applied = profile.ApplyTo(frame);

        Assert.Equal((frame.FilmBase, frame.Crop, frame.Rotation, frame.Exposure, frame.Balance),
                     (applied.FilmBase, applied.Crop, applied.Rotation, applied.Exposure, applied.Balance));
        Assert.Equal((1.1, -0.5, "Ektar 100", Adjustment.None), (applied.Saturation, applied.Highlights, applied.Profile, applied.Disabled));
        Assert.Equal(SomeCurves, applied.Curves);
    }

    [Fact]
    public void A_profile_made_from_settings_reproduces_their_look()
    {
        var look = ConversionSettings.Default with { Contrast = 1.2, Shadows = 0.3, Temperature = -0.2, Curves = SomeCurves, Sharpening = 0.4 };
        var back = FilmProfile.From("x", look).ApplyTo(ConversionSettings.Default);
        Assert.Equal(look with { Profile = "x" }, back);
    }

    [Fact]
    public void Profiles_are_saved_sorted_and_replaced_by_name()
    {
        var store = FilmProfileStore.Open(_dir);
        store.Put(new FilmProfile { Name = "Portra 400", Saturation = 0.9 });
        store.Put(new FilmProfile { Name = "Ektar 100", Curves = SomeCurves });
        store.Put(new FilmProfile { Name = "portra 400", Saturation = 1.05 });

        var reopened = FilmProfileStore.Open(_dir);
        Assert.Equal(["Ektar 100", "portra 400"], reopened.Profiles.Select(p => p.Name));
        Assert.Equal(SomeCurves, reopened.Find("EKTAR 100")!.Curves);
        Assert.Equal(1.05, reopened.Find("Portra 400")!.Saturation);

        reopened.Remove("Ektar 100");
        Assert.Single(FilmProfileStore.Open(_dir).Profiles);
    }
}
