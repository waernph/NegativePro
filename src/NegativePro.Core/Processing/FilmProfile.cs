using System.Text.Json;
using System.Text.Json.Serialization;

namespace NegativePro.Core.Processing;

/// <summary>
/// The look of a film stock: tone, colour, curves and detail. Applying a profile keeps everything that belongs
/// to the individual frame or roll (film base, crop, rotation, exposure, grey point, input encoding).
/// </summary>
public sealed record FilmProfile
{
    public required string Name { get; init; }
    public double Contrast { get; init; } = 1.0;
    public double Highlights { get; init; }
    public double Shadows { get; init; }
    public double Temperature { get; init; }
    public double Tint { get; init; }
    public double Saturation { get; init; } = 1.0;
    public double BlackClipPercent { get; init; } = 0.1;
    public double WhiteClipPercent { get; init; } = 0.1;
    public CurveSet Curves { get; init; } = CurveSet.Identity;
    public double Sharpening { get; init; }
    public double SharpenRadius { get; init; } = 1.0;
    public double NoiseReduction { get; init; }
    public double ColourNoiseReduction { get; init; }

    /// <summary>Measured from colour charts; null for a profile that is only a look.</summary>
    public FilmCalibration? Calibration { get; init; }

    /// <summary>The look of <paramref name="settings"/> as a profile.</summary>
    public static FilmProfile From(string name, ConversionSettings settings) => new()
    {
        Name = name,
        Contrast = settings.Contrast,
        Highlights = settings.Highlights,
        Shadows = settings.Shadows,
        Temperature = settings.Temperature,
        Tint = settings.Tint,
        Saturation = settings.Saturation,
        BlackClipPercent = settings.BlackClipPercent,
        WhiteClipPercent = settings.WhiteClipPercent,
        Curves = settings.Curves,
        Sharpening = settings.Sharpening,
        SharpenRadius = settings.SharpenRadius,
        NoiseReduction = settings.NoiseReduction,
        ColourNoiseReduction = settings.ColourNoiseReduction,
        Calibration = settings.Calibration,
    };

    /// <summary>The frame's settings with this profile's look (the adjustments it covers are switched back on).</summary>
    public ConversionSettings ApplyTo(ConversionSettings settings) => settings with
    {
        Profile = Name,
        Contrast = Contrast,
        Highlights = Highlights,
        Shadows = Shadows,
        Temperature = Temperature,
        Tint = Tint,
        Saturation = Saturation,
        BlackClipPercent = BlackClipPercent,
        WhiteClipPercent = WhiteClipPercent,
        Curves = Curves,
        Sharpening = Sharpening,
        SharpenRadius = SharpenRadius,
        NoiseReduction = NoiseReduction,
        ColourNoiseReduction = ColourNoiseReduction,
        Calibration = Calibration,
        LockedLevels = null,   // levels depend on the calibration
        Disabled = Adjustment.None,
    };
}

/// <summary>The film profiles of a catalog, kept in <c>profiles.json</c> next to <c>catalog.json</c>.</summary>
public sealed class FilmProfileStore
{
    public const string FileName = "profiles.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly List<FilmProfile> _profiles;

    private FilmProfileStore(string path, List<FilmProfile> profiles)
    {
        FilePath = path;
        _profiles = profiles;
    }

    public string FilePath { get; }

    /// <summary>Sorted by name.</summary>
    public IReadOnlyList<FilmProfile> Profiles => _profiles;

    public static FilmProfileStore Open(string folder)
    {
        var path = Path.Combine(folder, FileName);
        var list = File.Exists(path)
            ? JsonSerializer.Deserialize<List<FilmProfile>>(File.ReadAllText(path), Json) ?? []
            : [];
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new FilmProfileStore(path, list);
    }

    public FilmProfile? Find(string? name) =>
        name is null ? null : _profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Adds the profile, replacing one with the same name, and saves.</summary>
    public void Put(FilmProfile profile)
    {
        _profiles.RemoveAll(p => string.Equals(p.Name, profile.Name, StringComparison.CurrentCultureIgnoreCase));
        _profiles.Add(profile);
        _profiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        Save();
    }

    public void Remove(string name)
    {
        if (_profiles.RemoveAll(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase)) > 0) Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_profiles, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
