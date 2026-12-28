using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

public enum FilmKind
{
    Color,
    BlackAndWhite,
    /// <summary>Slide/positive film: no inversion, only levels and colour.</summary>
    Positive,
    /// <summary>Ordinary digital photo (the Foto workspace): camera white balance, no inversion and no auto
    /// levels; exposure, contrast and colour act on the scene-referred linear values.</summary>
    Digital,
}

/// <summary>How a digital photo is developed before the user's own adjustments.</summary>
public enum PhotoLook
{
    /// <summary>The values as they are. Right for finished pictures (JPEG); a RAW file looks dark and flat.</summary>
    Neutral,
    /// <summary>The tone curve of a camera (see <see cref="CameraCurve"/>), for RAW files.</summary>
    Standard,
}

/// <summary>How the pixel values of a non-RAW input file relate to light.</summary>
public enum InputEncoding
{
    /// <summary>Trust the file (sRGB unless it is tagged as linear). RAW files are always decoded correctly.</summary>
    Auto,
    /// <summary>Gamma-encoded (sRGB), e.g. ordinary scanner output.</summary>
    Srgb,
    /// <summary>Linear light, e.g. VueScan "raw file" TIFFs.</summary>
    Linear,
}

/// <summary>Adjustments (and groups of them) that can be switched off without losing their values.</summary>
[Flags]
public enum Adjustment
{
    None = 0,
    Exposure = 1 << 0,
    Contrast = 1 << 1,
    Highlights = 1 << 2,
    Shadows = 1 << 3,
    BlackClip = 1 << 4,
    WhiteClip = 1 << 5,
    Temperature = 1 << 6,
    Tint = 1 << 7,
    Saturation = 1 << 8,
    GreyPoint = 1 << 9,
    CurveLuminance = 1 << 10,
    CurveRed = 1 << 11,
    CurveGreen = 1 << 12,
    CurveBlue = 1 << 13,
    Sharpening = 1 << 14,
    NoiseReduction = 1 << 15,
    ColourNoiseReduction = 1 << 16,
    BlackPoint = 1 << 17,
    WhitePoint = 1 << 18,
    ToneGroup = 1 << 20,
    CurvesGroup = 1 << 21,
    ColourGroup = 1 << 22,
    DetailGroup = 1 << 23,
    ColourBalanceGroup = 1 << 24,
    SelectiveColourGroup = 1 << 25,
    LayersGroup = 1 << 26,
    GrainGroup = 1 << 27,
}

public readonly record struct Rgb(double R, double G, double B)
{
    public static readonly Rgb Zero = new(0, 0, 0);
    public double this[int channel] => channel switch { 0 => R, 1 => G, 2 => B, _ => throw new ArgumentOutOfRangeException(nameof(channel)) };
    public override string ToString() => $"({R:0.####}, {G:0.####}, {B:0.####})";
}

/// <summary>Per-channel density range found by analysing a frame. Can be locked and reused for a whole roll.</summary>
public sealed record FilmLevels(Rgb Base, Rgb DMin, Rgb DMax);

/// <summary>All user-adjustable parameters for converting one frame. Immutable; use <c>with</c> to change.</summary>
public sealed record ConversionSettings
{
    public FilmKind Kind { get; init; } = FilmKind.Color;

    /// <summary>Override of how TIFF/JPEG/PNG input is encoded. Ignored for camera RAW files.</summary>
    public InputEncoding Input { get; init; } = InputEncoding.Auto;

    /// <summary>Basic development of a digital photo. Neutral unless set, so photos edited before this existed look the same.</summary>
    public PhotoLook Look { get; init; }

    /// <summary>Turn RAW files upright as the camera recorded, before <see cref="Rotation"/>. Off in settings from
    /// before this existed (they may have been turned by hand).</summary>
    public bool AutoRotate { get; init; }

    /// <summary>Clockwise rotation in degrees (0, 90, 180, 270).</summary>
    public int Rotation { get; init; }
    public bool FlipHorizontal { get; init; }

    /// <summary>Crop in normalized coordinates of the oriented image.</summary>
    public NormalizedRect Crop { get; init; } = NormalizedRect.Full;

    /// <summary>Linear RGB of unexposed film base (orange mask). Null = estimate automatically.</summary>
    public Rgb? FilmBase { get; init; }

    /// <summary>Percent of pixels allowed to clip to black / white when auto-levelling.</summary>
    public double BlackClipPercent { get; init; } = 0.1;
    public double WhiteClipPercent { get; init; } = 0.1;

    /// <summary>When set, these levels are used instead of auto-analysis (keeps a roll consistent).</summary>
    public FilmLevels? LockedLevels { get; init; }

    public double Exposure { get; init; }          // EV
    public double Contrast { get; init; } = 1.0;    // 0.5 .. 2
    public double Temperature { get; init; }       // -1 .. 1 (positive = warmer)
    public double Tint { get; init; }              // -1 .. 1 (positive = magenta)
    public double Saturation { get; init; } = 1.0; // 0 .. 2
    public double Shadows { get; init; }           // -1 .. 1 (positive = lift shadows)
    public double Highlights { get; init; }        // -1 .. 1 (positive = brighter highlights, negative = recover)

    /// <summary>Levels on the display values (0..1): this value and below become black … Below 0 it lifts black
    /// instead (−0.1 → black becomes 0.1).</summary>
    public double BlackPoint { get; init; }        // MinBlackPoint .. 0.5
    /// <summary>… and this value and above white; the tones between are stretched. Above 1 it lowers white
    /// instead (1.1 → white becomes 0.9).</summary>
    public double WhitePoint { get; init; } = 1;   // 0.5 .. MaxWhitePoint

    public const double MinBlackPoint = -100 / 255.0, MaxWhitePoint = 355 / 255.0;

    /// <summary>Per-channel offset in normalized log space, set by the grey-point picker.</summary>
    public Rgb Balance { get; init; } = Rgb.Zero;

    /// <summary>Luminance and R/G/B curves, applied last on the display (sRGB) values.</summary>
    public CurveSet Curves { get; init; } = CurveSet.Identity;

    /// <summary>Unsharp-mask amount (0 = off .. 3) and radius in full-resolution pixels.</summary>
    public double Sharpening { get; init; }
    public double SharpenRadius { get; init; } = 1.0;

    /// <summary>Luminance (grain) and colour noise reduction, 0 = off .. 1.</summary>
    public double NoiseReduction { get; init; }
    public double ColourNoiseReduction { get; init; }

    /// <summary>Added film grain: amount (0 = off .. 1), grain size in full-resolution pixels
    /// (<see cref="FilmGrain.MinSize"/> .. <see cref="FilmGrain.MaxSize"/>) and colour (0 = monochrome .. 1).</summary>
    public double GrainAmount { get; init; }
    public double GrainSize { get; init; } = 2;
    public double GrainColour { get; init; }

    /// <summary>Three-way colour balance (shadows, midtones, highlights), on the display values.</summary>
    public ColorBalance ColourBalance { get; init; } = ColorBalance.Neutral;

    /// <summary>Selected hue ranges and their hue/saturation/lightness adjustment.</summary>
    public ColorRangeSet SelectiveColour { get; init; } = ColorRangeSet.Empty;

    /// <summary>Preview only: show which pixels range number N selects (everything else grey). Never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? MaskRange { get; init; }

    /// <summary>Adjustment layers on top of the background, bottom first (painted masks, local adjustments).</summary>
    public LayerStack Layers { get; init; } = LayerStack.Empty;

    /// <summary>Preview only: show layer number N's mask as a red overlay. Never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? MaskLayer { get; init; }

    /// <summary>Adjustments switched off: their values are kept but have no effect.</summary>
    public Adjustment Disabled { get; init; }

    /// <summary>Name of the film profile last applied (for display; the values themselves live in the settings).</summary>
    public string? Profile { get; init; }

    /// <summary>Measured film characterisation (from colour charts), part of a film profile. Colour negatives only.</summary>
    public FilmCalibration? Calibration { get; init; }

    public bool IsEnabled(Adjustment adjustment) => (Disabled & adjustment) == 0;

    public ConversionSettings WithEnabled(Adjustment adjustment, bool enabled) =>
        this with { Disabled = enabled ? Disabled & ~adjustment : Disabled | adjustment };

    /// <summary>The settings as they act on the image: every switched-off adjustment at its neutral value.</summary>
    public ConversionSettings Effective()
    {
        if (Disabled == Adjustment.None) return this;
        bool On(Adjustment a, Adjustment group) => IsEnabled(a) && IsEnabled(group);
        var d = Default;
        var curves = IsEnabled(Adjustment.CurvesGroup)
            ? new CurveSet
            {
                Luminance = IsEnabled(Adjustment.CurveLuminance) ? Curves.Luminance : ToneCurve.Identity,
                Red = IsEnabled(Adjustment.CurveRed) ? Curves.Red : ToneCurve.Identity,
                Green = IsEnabled(Adjustment.CurveGreen) ? Curves.Green : ToneCurve.Identity,
                Blue = IsEnabled(Adjustment.CurveBlue) ? Curves.Blue : ToneCurve.Identity,
            }
            : CurveSet.Identity;
        return this with
        {
            Exposure = On(Adjustment.Exposure, Adjustment.ToneGroup) ? Exposure : d.Exposure,
            Contrast = On(Adjustment.Contrast, Adjustment.ToneGroup) ? Contrast : d.Contrast,
            Highlights = On(Adjustment.Highlights, Adjustment.ToneGroup) ? Highlights : d.Highlights,
            Shadows = On(Adjustment.Shadows, Adjustment.ToneGroup) ? Shadows : d.Shadows,
            BlackPoint = On(Adjustment.BlackPoint, Adjustment.ToneGroup) ? BlackPoint : d.BlackPoint,
            WhitePoint = On(Adjustment.WhitePoint, Adjustment.ToneGroup) ? WhitePoint : d.WhitePoint,
            BlackClipPercent = On(Adjustment.BlackClip, Adjustment.ToneGroup) ? BlackClipPercent : d.BlackClipPercent,
            WhiteClipPercent = On(Adjustment.WhiteClip, Adjustment.ToneGroup) ? WhiteClipPercent : d.WhiteClipPercent,
            Temperature = On(Adjustment.Temperature, Adjustment.ColourGroup) ? Temperature : d.Temperature,
            Tint = On(Adjustment.Tint, Adjustment.ColourGroup) ? Tint : d.Tint,
            Saturation = On(Adjustment.Saturation, Adjustment.ColourGroup) ? Saturation : d.Saturation,
            Balance = On(Adjustment.GreyPoint, Adjustment.ColourGroup) ? Balance : d.Balance,
            Curves = curves,
            Sharpening = On(Adjustment.Sharpening, Adjustment.DetailGroup) ? Sharpening : d.Sharpening,
            NoiseReduction = On(Adjustment.NoiseReduction, Adjustment.DetailGroup) ? NoiseReduction : d.NoiseReduction,
            ColourNoiseReduction = On(Adjustment.ColourNoiseReduction, Adjustment.DetailGroup) ? ColourNoiseReduction : d.ColourNoiseReduction,
            ColourBalance = IsEnabled(Adjustment.ColourBalanceGroup) ? ColourBalance : d.ColourBalance,
            SelectiveColour = IsEnabled(Adjustment.SelectiveColourGroup) ? SelectiveColour : d.SelectiveColour,
            GrainAmount = IsEnabled(Adjustment.GrainGroup) ? GrainAmount : d.GrainAmount,
            Layers = IsEnabled(Adjustment.LayersGroup) ? Layers : d.Layers,
            Disabled = Adjustment.None,
        };
    }

    public static ConversionSettings Default { get; } = new();

    /// <summary>Starting point for an ordinary digital photo.</summary>
    public static ConversionSettings DefaultDigital { get; } = new() { Kind = FilmKind.Digital };

    /// <summary>Starting point for a digital photo from a camera RAW file.</summary>
    public static ConversionSettings DefaultRawPhoto { get; } = new() { Kind = FilmKind.Digital, Look = PhotoLook.Standard, AutoRotate = true };

    /// <summary>Settings that change the prepared source image; used to know when it must be rebuilt.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public (int, bool, InputEncoding, bool) SourceKey => (((Rotation % 360) + 360) % 360, FlipHorizontal, Input, AutoRotate);
}
