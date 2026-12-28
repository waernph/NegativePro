using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.App.Services;
using NegativePro.Core.Imaging;
using PixelRect = NegativePro.Core.Imaging.PixelRect;
using NegativePro.Core.IO;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const int PreviewCacheSize = 6;
    private const int ThumbnailSize = 320;

    private readonly IDialogService? _dialogs;

    // Decoded, downscaled (unoriented) previews, most recently used last.
    private readonly LinkedList<(FrameItem Frame, RgbImage16 Image)> _previewCache = new();

    private RgbImage16? _source;          // current frame, downscaled, unoriented
    private RgbImage16? _full;            // current frame, full resolution, unoriented (for zoom/loupe)
    private RgbImage16? _fullPrepared;    // render thread only
    private (int, bool, InputEncoding, bool) _fullPreparedKey;
    private RgbImage16? _fullPreparedSource;
    private RgbImage16? _oriented;        // current frame, oriented (render thread only + picking)
    private (int, bool, InputEncoding, bool) _orientedKey;
    private FilmLevels? _levels;          // last analysis result
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _exportCts;
    private bool _renderRunning, _renderPending, _suppressSettingSync;
    private byte[] _bgra = [];

    public MainViewModel() : this(null) { }

    public MainViewModel(IDialogService? dialogs, Workspace workspace = Workspace.Negative)
    {
        _dialogs = dialogs;
        Workspace = workspace;
        _monitor.Changed += OnWatchedFolderChanged;
        if (IsPhotoWorkspace) Status = "Importera digitala bilder (RAW, TIFF, JPEG) för att börja.";
    }

    /// <summary>Which part of the app this is: negatives to convert, or ordinary digital photos.</summary>
    public Workspace Workspace { get; }
    public bool IsNegativeWorkspace => Workspace == Workspace.Negative;
    public bool IsPhotoWorkspace => Workspace == Workspace.Photo;

    /// <summary>Settings of a frame that has none of its own yet.</summary>
    private ConversionSettings DefaultSettings => IsPhotoWorkspace ? ConversionSettings.DefaultDigital : ConversionSettings.Default;

    /// <summary>As <see cref="DefaultSettings"/>, for a certain file: RAW photos are developed and turned upright.</summary>
    private ConversionSettings DefaultsFor(string path) =>
        IsPhotoWorkspace && ImageLoader.IsRaw(path) ? ConversionSettings.DefaultRawPhoto : DefaultSettings;

    /// <summary>The image kind files are decoded for (camera white balance for digital photos).</summary>
    private FilmKind DecodeKind => IsPhotoWorkspace ? FilmKind.Digital : FilmKind.Color;

    public string EmptyHint => IsPhotoWorkspace ? "Importera dina bilder (Ctrl+O)" : "Importera dina negativ (Ctrl+O)";

    public ObservableCollection<FrameItem> Frames { get; } = [];

    public IReadOnlyList<string> ExportFormats { get; } = ["TIFF 16-bit", "JPEG", "PNG 16-bit"];

    public IReadOnlyList<string> InputEncodings { get; } = ["Auto", "Gamma (sRGB)", "Linjär (VueScan råfil)"];

    [ObservableProperty] public partial FrameItem? SelectedFrame { get; set; }
    [ObservableProperty] public partial WriteableBitmap? Preview { get; set; }
    [ObservableProperty] public partial int PreviewVersion { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "Öppna CR3-filer eller en mapp för att börja.";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial bool IsExporting { get; set; }
    [ObservableProperty] public partial int ExportFormatIndex { get; set; }
    [ObservableProperty] public partial ToolMode Tool { get; set; }

    /// <summary>Show the input file as it is (orange negative), e.g. to pick the film base.</summary>
    [ObservableProperty] public partial bool ShowOriginal { get; set; }

    // --- Adjustments (mirrors SelectedFrame.Settings) ---
    [ObservableProperty] public partial double Exposure { get; set; }
    [ObservableProperty] public partial double Contrast { get; set; } = 1;
    [ObservableProperty] public partial double Temperature { get; set; }
    [ObservableProperty] public partial double Tint { get; set; }
    [ObservableProperty] public partial double Saturation { get; set; } = 1;
    [ObservableProperty] public partial double Shadows { get; set; }
    [ObservableProperty] public partial double Highlights { get; set; }
    /// <summary>Black and white point in display levels 0..255 (stored as 0..1).</summary>
    [ObservableProperty] public partial double BlackPoint { get; set; }
    [ObservableProperty] public partial double WhitePoint { get; set; } = 255;
    [ObservableProperty] public partial int[][]? Histogram { get; set; }

    // --- Scopes: 0 = histogram, 1 = waveform, 2 = vectorscope (only the shown one is computed) ---
    public IReadOnlyList<string> ScopeNames { get; } = ["Histogram", "Waveform", "Vektorscope"];
    [ObservableProperty] public partial int ScopeIndex { get; set; }
    [ObservableProperty] public partial int[][]? Waveform { get; set; }
    [ObservableProperty] public partial int[]? Vectorscope { get; set; }
    public bool ShowHistogram => ScopeIndex == 0;
    public bool ShowWaveform => ScopeIndex == 1;
    public bool ShowVectorscope => ScopeIndex == 2;

    partial void OnScopeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ShowHistogram));
        OnPropertyChanged(nameof(ShowWaveform));
        OnPropertyChanged(nameof(ShowVectorscope));
        RequestRender();
        SavePreferencesLater();
    }
    [ObservableProperty] public partial double BlackClip { get; set; } = 0.1;
    [ObservableProperty] public partial double WhiteClip { get; set; } = 0.1;
    [ObservableProperty] public partial double Sharpening { get; set; }
    [ObservableProperty] public partial double SharpenRadius { get; set; } = 1.0;
    [ObservableProperty] public partial double NoiseReduction { get; set; }
    [ObservableProperty] public partial double ColourNoiseReduction { get; set; }
    [ObservableProperty] public partial double GrainAmount { get; set; }
    [ObservableProperty] public partial double GrainSize { get; set; } = 2;
    [ObservableProperty] public partial double GrainColour { get; set; }
    [ObservableProperty] public partial FilmKind Kind { get; set; }
    [ObservableProperty] public partial int InputEncodingIndex { get; set; }
    [ObservableProperty] public partial bool LevelsLocked { get; set; }

    public IReadOnlyList<string> Looks { get; } = ["Neutral", "Standard"];
    /// <summary>Basic development of a RAW photo: index into <see cref="Looks"/>, a <see cref="PhotoLook"/>.</summary>
    [ObservableProperty] public partial int LookIndex { get; set; }
    public bool IsRawPhoto => IsPhotoWorkspace && SelectedFrame is { } f && ImageLoader.IsRaw(f.Path);

    [ObservableProperty] public partial NormalizedRect Crop { get; set; } = NormalizedRect.Full;
    [ObservableProperty] public partial string FilmBaseText { get; set; } = "Auto";
    [ObservableProperty] public partial CurveSet Curves { get; set; } = CurveSet.Identity;
    /// <summary>Curve being edited: 0 = luminance, 1 = red, 2 = green, 3 = blue.</summary>
    [ObservableProperty] public partial int CurveChannel { get; set; }

    public bool HasFrames => Frames.Count > 0;
    public bool HasSelection => SelectedFrame is not null;

    public bool IsColor { get => Kind == FilmKind.Color; set { if (value) Kind = FilmKind.Color; } }
    public bool IsBlackAndWhite { get => Kind == FilmKind.BlackAndWhite; set { if (value) Kind = FilmKind.BlackAndWhite; } }
    public bool IsPositive { get => Kind == FilmKind.Positive; set { if (value) Kind = FilmKind.Positive; } }

    public bool IsCropTool { get => Tool == ToolMode.Crop; set => Tool = value ? ToolMode.Crop : ToolMode.None; }
    public bool IsFilmBaseTool { get => Tool == ToolMode.FilmBase; set => Tool = value ? ToolMode.FilmBase : ToolMode.None; }
    public bool IsGreyPointTool { get => Tool == ToolMode.GreyPoint; set => Tool = value ? ToolMode.GreyPoint : ToolMode.None; }

    partial void OnShowOriginalChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowOriginalBadge));
        OnPropertyChanged(nameof(ToolHint));
        RequestRender();
    }

    [RelayCommand]
    private void ToggleOriginal() => ShowOriginal = !ShowOriginal;

    public string ToolHint => Tool switch
    {
        ToolMode.None when SelectedFrame is { IsConverted: false } => "Negativet som det importerats. Välj gärna filmbas, och tryck sedan Konvertera (K).",
        ToolMode.None when ShowOriginal => "Originalfilen utan justeringar – O växlar tillbaka.",
        ToolMode.Crop when IsPhotoWorkspace => "Dra en ruta runt den del av bilden du vill behålla.",
        ToolMode.Crop => "Dra en ruta runt bilden för att beskära (utesluter filmkant från autonivåerna).",
        ToolMode.FilmBase when ShowOriginal || SelectedFrame is { IsConverted: false } => "Dra en ruta över den orange, oexponerade filmkanten.",
        ToolMode.FilmBase => "Dra en ruta över oexponerad film (kanten mellan rutorna). Tips: växla till Original (O) för att se den.",
        ToolMode.Brush when BrushErase => "Sudda i masken · Alt = måla · , . = storlek · Ctrl+Z = ångra · M = mask",
        ToolMode.Brush => "Måla där lagret ska verka · Alt = sudda · , . = storlek · Ctrl+Z = ångra · M = mask",
        ToolMode.LinearGradient => "Dra från full effekt till ingen · Skift = 45°-steg",
        ToolMode.RadialGradient => "Dra från mitten och utåt · Alt = sudda",
        ToolMode.EllipticalGradient => "Dra från mitten och utåt · Skift = cirkel",
        ToolMode.ColourPick => "Klicka eller dra över färgen du vill justera – ett nytt färgområde skapas.",
        ToolMode.GreyPoint when IsPhotoWorkspace => "Klicka eller dra över något som ska vara neutralgrått (sätter vitbalansen).",
        ToolMode.GreyPoint => "Klicka eller dra över något som ska vara neutralgrått.",
        _ => "",
    };

    private ConversionSettings CurrentSettings => SelectedFrame?.Settings ?? DefaultSettings;

    #region Settings sync

    partial void OnToolChanged(ToolMode value)
    {
        OnPropertyChanged(nameof(IsCropTool));
        OnPropertyChanged(nameof(IsFilmBaseTool));
        OnPropertyChanged(nameof(IsGreyPointTool));
        OnPropertyChanged(nameof(IsColourPickTool));
        OnPropertyChanged(nameof(IsBrushTool));
        OnGradientToolChanged();
        OnPropertyChanged(nameof(ToolHint));
    }

    partial void OnKindChanged(FilmKind value)
    {
        OnPropertyChanged(nameof(IsColor));
        OnPropertyChanged(nameof(IsBlackAndWhite));
        OnPropertyChanged(nameof(IsPositive));
        UpdateSettings(s => s with { Kind = value, LockedLevels = null });
        if (!_suppressSettingSync) LevelsLocked = false;
    }

    partial void OnLookIndexChanged(int value)
    {
        if (value >= 0) UpdateSettings(s => s with { Look = (PhotoLook)value });
    }

    partial void OnInputEncodingIndexChanged(int value)
    {
        // Film base and locked levels were measured with the old interpretation of the pixel values.
        UpdateSettings(s => s with { Input = (InputEncoding)Math.Clamp(value, 0, 2), FilmBase = null, LockedLevels = null });
        if (!_suppressSettingSync)
        {
            LevelsLocked = false;
            FilmBaseText = "Auto";
        }
    }

    // Changing a value that is switched off switches it (and its group) back on, so the change is visible.
    partial void OnExposureChanged(double value) => UpdateSettings(s => (s with { Exposure = value }).WithEnabled(Adjustment.Exposure | Adjustment.ToneGroup, true));
    partial void OnContrastChanged(double value) => UpdateSettings(s => (s with { Contrast = value }).WithEnabled(Adjustment.Contrast | Adjustment.ToneGroup, true));
    partial void OnTemperatureChanged(double value) => UpdateSettings(s => (s with { Temperature = value }).WithEnabled(Adjustment.Temperature | Adjustment.ColourGroup, true));
    partial void OnTintChanged(double value) => UpdateSettings(s => (s with { Tint = value }).WithEnabled(Adjustment.Tint | Adjustment.ColourGroup, true));
    partial void OnSaturationChanged(double value) => UpdateSettings(s => (s with { Saturation = value }).WithEnabled(Adjustment.Saturation | Adjustment.ColourGroup, true));
    partial void OnShadowsChanged(double value) => UpdateSettings(s => (s with { Shadows = value }).WithEnabled(Adjustment.Shadows | Adjustment.ToneGroup, true));
    partial void OnHighlightsChanged(double value) => UpdateSettings(s => (s with { Highlights = value }).WithEnabled(Adjustment.Highlights | Adjustment.ToneGroup, true));
    partial void OnBlackPointChanged(double value)
    {
        OnPropertyChanged(nameof(BlackPointText));
        UpdateSettings(s => (s with { BlackPoint = Math.Clamp(value, -100, 127) / 255 }).WithEnabled(Adjustment.BlackPoint | Adjustment.ToneGroup, true));
    }

    partial void OnWhitePointChanged(double value)
    {
        OnPropertyChanged(nameof(WhitePointText));
        UpdateSettings(s => (s with { WhitePoint = Math.Clamp(value, 128, 355) / 255 }).WithEnabled(Adjustment.WhitePoint | Adjustment.ToneGroup, true));
    }

    /// <summary>Below 0 the black point lifts black, above 255 the white point lowers white: say what it becomes.</summary>
    public string BlackPointText => BlackPoint < -0.5
        ? $"Svartpunkt  {BlackPoint:0}  (svart blir {-BlackPoint:0})"
        : $"Svartpunkt  {BlackPoint:0}";

    public string WhitePointText => WhitePoint > 255.5
        ? $"Vitpunkt  {WhitePoint:0}  (vitt blir {510 - WhitePoint:0})"
        : $"Vitpunkt  {WhitePoint:0}";
    partial void OnBlackClipChanged(double value) => UpdateSettings(s => (s with { BlackClipPercent = value }).WithEnabled(Adjustment.BlackClip | Adjustment.ToneGroup, true));
    partial void OnWhiteClipChanged(double value) => UpdateSettings(s => (s with { WhiteClipPercent = value }).WithEnabled(Adjustment.WhiteClip | Adjustment.ToneGroup, true));
    partial void OnSharpeningChanged(double value) => UpdateSettings(s => (s with { Sharpening = value }).WithEnabled(Adjustment.Sharpening | Adjustment.DetailGroup, true));
    partial void OnSharpenRadiusChanged(double value) => UpdateSettings(s => (s with { SharpenRadius = value }).WithEnabled(Adjustment.Sharpening | Adjustment.DetailGroup, true));
    partial void OnNoiseReductionChanged(double value) => UpdateSettings(s => (s with { NoiseReduction = value }).WithEnabled(Adjustment.NoiseReduction | Adjustment.DetailGroup, true));
    partial void OnColourNoiseReductionChanged(double value) => UpdateSettings(s => (s with { ColourNoiseReduction = value }).WithEnabled(Adjustment.ColourNoiseReduction | Adjustment.DetailGroup, true));
    partial void OnGrainAmountChanged(double value) => UpdateSettings(s => (s with { GrainAmount = value }).WithEnabled(Adjustment.GrainGroup, true));
    partial void OnGrainSizeChanged(double value) => UpdateSettings(s => (s with { GrainSize = value }).WithEnabled(Adjustment.GrainGroup, true));
    partial void OnGrainColourChanged(double value) => UpdateSettings(s => (s with { GrainColour = value }).WithEnabled(Adjustment.GrainGroup, true));
    partial void OnCurvesChanged(CurveSet value) => UpdateSettings(s =>
    {
        value ??= CurveSet.Identity;
        var changed = Adjustment.None;
        for (int c = 0; c < 4; c++)
            if (!Equals(value[c], s.Curves[c])) changed |= CurveFlags[c];
        return (s with { Curves = value }).WithEnabled(changed == Adjustment.None ? Adjustment.None : changed | Adjustment.CurvesGroup, true);
    });

    #region On/off (eye) toggles

    private static readonly Adjustment[] CurveFlags =
        [Adjustment.CurveLuminance, Adjustment.CurveRed, Adjustment.CurveGreen, Adjustment.CurveBlue];

    private bool IsOn(Adjustment a) => CurrentSettings.IsEnabled(a);

    private void SetOn(Adjustment a, bool on)
    {
        if (SelectedFrame is null || IsOn(a) == on) return;
        SetSettings(SelectedFrame.Settings.WithEnabled(a, on));
    }

    public bool ToneOn { get => IsOn(Adjustment.ToneGroup); set => SetOn(Adjustment.ToneGroup, value); }
    public bool CurvesOn { get => IsOn(Adjustment.CurvesGroup); set => SetOn(Adjustment.CurvesGroup, value); }
    public bool ColourOn { get => IsOn(Adjustment.ColourGroup); set => SetOn(Adjustment.ColourGroup, value); }
    public bool DetailOn { get => IsOn(Adjustment.DetailGroup); set => SetOn(Adjustment.DetailGroup, value); }
    public bool GrainOn { get => IsOn(Adjustment.GrainGroup); set => SetOn(Adjustment.GrainGroup, value); }
    public bool SharpeningOn { get => IsOn(Adjustment.Sharpening); set => SetOn(Adjustment.Sharpening, value); }
    public bool NoiseReductionOn { get => IsOn(Adjustment.NoiseReduction); set => SetOn(Adjustment.NoiseReduction, value); }
    public bool ColourNoiseReductionOn { get => IsOn(Adjustment.ColourNoiseReduction); set => SetOn(Adjustment.ColourNoiseReduction, value); }
    public bool ExposureOn { get => IsOn(Adjustment.Exposure); set => SetOn(Adjustment.Exposure, value); }
    public bool ContrastOn { get => IsOn(Adjustment.Contrast); set => SetOn(Adjustment.Contrast, value); }
    public bool HighlightsOn { get => IsOn(Adjustment.Highlights); set => SetOn(Adjustment.Highlights, value); }
    public bool ShadowsOn { get => IsOn(Adjustment.Shadows); set => SetOn(Adjustment.Shadows, value); }
    public bool BlackClipOn { get => IsOn(Adjustment.BlackClip); set => SetOn(Adjustment.BlackClip, value); }
    public bool BlackPointOn { get => IsOn(Adjustment.BlackPoint); set => SetOn(Adjustment.BlackPoint, value); }
    public bool WhitePointOn { get => IsOn(Adjustment.WhitePoint); set => SetOn(Adjustment.WhitePoint, value); }
    public bool WhiteClipOn { get => IsOn(Adjustment.WhiteClip); set => SetOn(Adjustment.WhiteClip, value); }
    public bool TemperatureOn { get => IsOn(Adjustment.Temperature); set => SetOn(Adjustment.Temperature, value); }
    public bool TintOn { get => IsOn(Adjustment.Tint); set => SetOn(Adjustment.Tint, value); }
    public bool SaturationOn { get => IsOn(Adjustment.Saturation); set => SetOn(Adjustment.Saturation, value); }
    public bool GreyPointOn { get => IsOn(Adjustment.GreyPoint); set => SetOn(Adjustment.GreyPoint, value); }
    public bool CurveLuminanceOn { get => IsOn(Adjustment.CurveLuminance); set => SetOn(Adjustment.CurveLuminance, value); }
    public bool CurveRedOn { get => IsOn(Adjustment.CurveRed); set => SetOn(Adjustment.CurveRed, value); }
    public bool CurveGreenOn { get => IsOn(Adjustment.CurveGreen); set => SetOn(Adjustment.CurveGreen, value); }
    public bool CurveBlueOn { get => IsOn(Adjustment.CurveBlue); set => SetOn(Adjustment.CurveBlue, value); }

    /// <summary>True when a grey point has been picked (the row is only shown then).</summary>
    public bool HasGreyPoint => CurrentSettings.Balance != Rgb.Zero;

    private static readonly string[] ToggleNames =
    [
        nameof(ToneOn), nameof(CurvesOn), nameof(ColourOn), nameof(ExposureOn), nameof(ContrastOn), nameof(HighlightsOn),
        nameof(ShadowsOn), nameof(BlackClipOn), nameof(WhiteClipOn), nameof(TemperatureOn), nameof(TintOn),
        nameof(SaturationOn), nameof(GreyPointOn), nameof(CurveLuminanceOn), nameof(CurveRedOn), nameof(CurveGreenOn),
        nameof(CurveBlueOn), nameof(HasGreyPoint), nameof(DetailOn), nameof(SharpeningOn), nameof(NoiseReductionOn),
        nameof(ColourNoiseReductionOn), nameof(ColourBalanceOn), nameof(SelectiveColourOn), nameof(LayersOn), nameof(GrainOn), nameof(BlackPointOn), nameof(WhitePointOn),
    ];

    private void RaiseToggles()
    {
        foreach (var name in ToggleNames) OnPropertyChanged(name);
    }

    #endregion

    [RelayCommand]
    private void ResetCurve() => Curves = Curves.With(CurveChannel, ToneCurve.Identity);

    [RelayCommand]
    private void ResetAllCurves() => Curves = CurveSet.Identity;

    partial void OnLevelsLockedChanged(bool value)
    {
        if (_suppressSettingSync) return;
        UpdateSettings(s => s with { LockedLevels = value ? _levels : null });
        Status = value
            ? "Nivåerna är låsta – använd ”Kopiera till alla” för att få samma färgbalans över hela rullen."
            : "Nivåerna räknas automatiskt per bild.";
    }

    private void UpdateSettings(Func<ConversionSettings, ConversionSettings> change)
    {
        if (_suppressSettingSync || SelectedFrame is null) return;
        SelectedFrame.Settings = change(SelectedFrame.Settings);
        SelectedFrame.IsEdited = true;
        ScheduleCatalogSave();
        RaiseToggles();
        RequestRender();
    }

    private void LoadSettingsIntoView(ConversionSettings s)
    {
        _suppressSettingSync = true;
        try
        {
            Exposure = s.Exposure;
            Contrast = s.Contrast;
            Temperature = s.Temperature;
            Tint = s.Tint;
            Saturation = s.Saturation;
            Shadows = s.Shadows;
            Highlights = s.Highlights;
            BlackPoint = Math.Round(s.BlackPoint * 255, 1);
            WhitePoint = Math.Round(s.WhitePoint * 255, 1);
            SelectedProfileChoice = ChoiceFor(s);
            BlackClip = s.BlackClipPercent;
            WhiteClip = s.WhiteClipPercent;
            Sharpening = s.Sharpening;
            SharpenRadius = s.SharpenRadius;
            NoiseReduction = s.NoiseReduction;
            ColourNoiseReduction = s.ColourNoiseReduction;
            GrainAmount = s.GrainAmount;
            GrainSize = s.GrainSize;
            GrainColour = s.GrainColour;
            Kind = s.Kind;
            InputEncodingIndex = (int)s.Input;
            LookIndex = (int)s.Look;
            LevelsLocked = s.LockedLevels is not null;
            Crop = s.Crop;
            Curves = s.Curves ?? CurveSet.Identity;
            LoadGradingIntoView(s);
            LoadLayersIntoView(s);
            RaiseToggles();
            FilmBaseText = s.FilmBase is { } b ? $"R {b.R:0.000}  G {b.G:0.000}  B {b.B:0.000}" : "Auto";
        }
        finally
        {
            _suppressSettingSync = false;
        }
    }

    private void SetSettings(ConversionSettings s)
    {
        if (SelectedFrame is null) return;
        SelectedFrame.Settings = s;
        SelectedFrame.IsEdited = true;
        ScheduleCatalogSave();
        LoadSettingsIntoView(s);
        RequestRender();
    }

    #endregion

    #region Files

    [RelayCommand]
    private async Task OpenFiles()
    {
        if (_dialogs is null) return;
        AddFiles(await _dialogs.PickImageFilesAsync(IsPhotoWorkspace ? "Välj bilder" : "Välj negativ"));
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        if (_dialogs is null) return;
        var folder = await _dialogs.PickFolderAsync(IsPhotoWorkspace ? "Välj mapp med bilder" : "Välj mapp med negativ");
        if (folder is null) return;
        WatchFolder(folder);
    }


    [RelayCommand]
    private void NextFrame() => Step(1);

    [RelayCommand]
    private void PreviousFrame() => Step(-1);

    private void Step(int delta)
    {
        if (VisibleFrames.Count == 0) return;
        int i = SelectedFrame is null ? 0 : VisibleFrames.IndexOf(SelectedFrame) + delta;
        SelectedFrame = VisibleFrames[Math.Clamp(i, 0, VisibleFrames.Count - 1)];
    }

    partial void OnSelectedFrameChanging(FrameItem? oldValue, FrameItem? newValue)
    {
        if (oldValue is not null) SaveFrame(oldValue);

        // Roll workflow: an untouched frame inherits the previous frame's look (but not its crop or grey point).
        // Digital photos are independent of each other and start from their own defaults.
        if (IsNegativeWorkspace && oldValue is not null && newValue is { IsEdited: false })
        {
            newValue.Settings = oldValue.Settings with { Crop = NormalizedRect.Full };
        }
    }

    partial void OnSelectedFrameChanged(FrameItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsRawPhoto));
        RaiseConversionState();

        Tool = ToolMode.None;
        _source = null;
        _full = null;
        _oriented = null;
        _levels = null;
        ResetDetail();
        if (value is null)
        {
            Preview = null;
            Histogram = null;
            return;
        }
        LoadSettingsIntoView(value.Settings);
        _ = LoadFrameAsync(value);
    }

    private async Task LoadFrameAsync(FrameItem frame)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();

        // Show a cached preview immediately; the full-resolution image (for zoom/loupe) follows.
        var cached = _previewCache.FirstOrDefault(e => e.Frame == frame);
        if (cached.Image is not null)
        {
            _previewCache.Remove(cached);
            _previewCache.AddLast(cached);
            _source = cached.Image;
            RequestRender();
        }

        IsBusy = true;
        Status = cached.Image is null ? $"Läser in {frame.Name} …" : $"{frame.Name}  ·  laddar full upplösning …";
        try
        {
            var full = await Task.Run(() => ImageLoader.Load(frame.Path, DecodeKind, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || SelectedFrame != frame) return;

            if (_source is null)
            {
                var preview = await Task.Run(() => full.Downscale(NegativePipeline.AnalysisSize), cts.Token);
                if (cts.IsCancellationRequested || SelectedFrame != frame) return;
                _previewCache.AddLast((frame, preview));
                while (_previewCache.Count > PreviewCacheSize) _previewCache.RemoveFirst();
                _source = preview;
            }

            _full = full;
            Status = $"{frame.Name}  ·  {full.Width}×{full.Height}";
            RequestRender();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (SelectedFrame != frame) return;
            if (!File.Exists(frame.Path))
            {
                frame.IsMissing = true;
                Status = $"Filen hittas inte: {frame.Path} (flyttad, omdöpt eller på en frånkopplad disk).";
            }
            else Status = $"Kunde inte läsa {frame.Name}: {ex.Message}";
        }
        finally
        {
            if (_loadCts == cts) IsBusy = false;
        }
    }


    #endregion

    #region Rendering

    // While a mask is painted, renders only redo the area around the brush (union of the moves since the last
    // render); any other change asks for a full render.
    private NormalizedRect? _paintDirty;       // set by Paint just before its settings change
    private NormalizedRect? _dirtySinceRender;
    private bool _fullRenderNeeded = true;
    private readonly LayeredRender _previewLayers = new();
    private bool _bgraHoldsComposite;          // _bgra holds _previewLayers' last result (render thread only)

    private async void RequestRender()
    {
        if (_paintDirty is { } paint)
        {
            _dirtySinceRender = LayeredRender.Union(_dirtySinceRender, paint);
            _paintDirty = null;
        }
        else _fullRenderNeeded = true;

        if (_source is null) return;
        if (_renderRunning)
        {
            _renderPending = true;
            return;
        }

        _renderRunning = true;
        try
        {
            do
            {
                _renderPending = false;
                var frame = SelectedFrame;
                var source = _source;
                var full = _full;
                var settings = CurrentSettings;
                bool original = ShowOriginal || frame is { IsConverted: false };
                bool converted = frame?.IsConverted == true;
                int scope = ScopeIndex;
                int? mask = ShowRangeMask && HasSelectedRange ? SelectedRangeIndex : null;
                int? maskLayer = MaskLayerForPreview;
                if (frame is null || source is null) break;
                NormalizedRect? dirty = _fullRenderNeeded ? null : _dirtySinceRender;
                _fullRenderNeeded = false;
                _dirtySinceRender = null;
                // During a brush stroke or gradient drag: no thumbnail or scopes (they follow when the stroke ends).
                bool painting = _stroke is not null || _gradientDrag is { Active: true };

                var result = await Task.Run(() => RenderPreview(source, full, settings, original, scope, converted, mask, maskLayer, dirty, painting));
                if (frame != SelectedFrame || source != _source) continue;

                _levels = result.Levels;
                PublishDetailSource(new DetailSource(result.Renderer, result.Preview, result.Full, result.DisplaySettings, result.Levels), dirty);
                ShowPreview(result.Width, result.Height);
                if (result.Thumbnail is not null)
                {
                    frame.Thumbnail = result.Thumbnail;
                    frame.PendingThumbnail = result.ThumbnailPixels;
                }
                if (result.Histogram is not null) Histogram = result.Histogram;
                if (result.Waveform is not null) Waveform = result.Waveform;
                if (result.Vectorscope is not null) Vectorscope = result.Vectorscope;
            } while (_renderPending);
        }
        catch (Exception ex)
        {
            Status = $"Fel vid rendering: {ex.Message}";
        }
        finally
        {
            _renderRunning = false;
        }
    }

    private sealed record RenderResult(int Width, int Height, FilmLevels Levels, WriteableBitmap? Thumbnail,
        (byte[] Bgra, int Width, int Height)? ThumbnailPixels, int[][]? Histogram, int[][]? Waveform, int[]? Vectorscope,
        NegativeRenderer Renderer, RgbImage16 Preview, RgbImage16? Full, ConversionSettings? DisplaySettings);

    /// <summary>Runs on a worker thread. Only one render runs at a time, so the shared buffers are safe.</summary>
    private RenderResult RenderPreview(RgbImage16 source, RgbImage16? full, ConversionSettings settings, bool original, int scope,
        bool frameConverted, int? maskRange = null, int? maskLayer = null, NormalizedRect? dirty = null, bool painting = false)
    {
        if (_oriented is null || _orientedKey != settings.SourceKey || !ReferenceEquals(_orientedSource, source))
        {
            _oriented = NegativePipeline.PrepareSource(source, settings);
            _orientedKey = settings.SourceKey;
            _orientedSource = source;
        }
        var image = _oriented;

        if (full is null)
        {
            _fullPrepared = _fullPreparedSource = null;
        }
        else if (_fullPrepared is null || _fullPreparedKey != settings.SourceKey || !ReferenceEquals(_fullPreparedSource, full))
        {
            _fullPrepared = NegativePipeline.PrepareSource(full, settings);
            _fullPreparedKey = settings.SourceKey;
            _fullPreparedSource = full;
        }

        var levels = NegativeConverter.Analyze(image, settings);
        int stride = image.Width * 4;
        if (_bgra.Length != stride * image.Height) { _bgra = new byte[stride * image.Height]; _bgraHoldsComposite = false; }
        var whole = new PixelRect(0, 0, image.Width, image.Height);
        var cropArea = settings.Crop.ToPixels(image.Width, image.Height);
        // The "show selection/mask" overlays are for the preview (and zoom/loupe) only, never thumbnail or scopes.
        bool overlay = maskRange is not null || maskLayer is not null;
        var displaySettings = overlay ? settings with { MaskRange = maskRange, MaskLayer = maskLayer } : settings;

        NegativeRenderer renderer;
        NegativeRenderer? converted = null;
        int[][]? histogram = null, waveform = null;
        int[]? vectorscope = null;
        if (original)
        {
            renderer = NegativeRenderer.Original(image.Transfer);
            renderer.RenderBgra(image, whole, _bgra, stride);
            _bgraHoldsComposite = false;
        }
        else
        {
            if (overlay && !painting)
            {
                // Scopes describe the real picture: measure the render without the overlay first.
                converted = _previewLayers.Render(image, whole, levels, settings, _bgra, stride, null);
                (histogram, waveform, vectorscope) = MeasureScopes(stride, cropArea, scope);
                dirty = null;
            }
            renderer = _previewLayers.Render(image, whole, levels, displaySettings, _bgra, stride, _bgraHoldsComposite ? dirty : null);
            _bgraHoldsComposite = true;
            if (!overlay) converted = renderer;
        }
        if (!painting && histogram is null) (histogram, waveform, vectorscope) = MeasureScopes(stride, cropArea, scope);

        // The film strip shows the converted frame (or the negative until it has been converted).
        WriteableBitmap? thumb = null;
        (byte[], int, int)? thumbPixels = null;
        if (!painting)
        {
            var thumbSource = image.Crop(cropArea).Downscale(ThumbnailSize);
            var thumbBuffer = new byte[thumbSource.Width * thumbSource.Height * 4];
            var thumbRenderer = frameConverted
                ? converted ?? new NegativeRenderer(image.Transfer, levels, settings)
                : NegativeRenderer.Original(image.Transfer);
            thumbRenderer.RenderBgra(thumbSource, new PixelRect(0, 0, thumbSource.Width, thumbSource.Height), thumbBuffer, thumbSource.Width * 4);
            thumb = CreateBitmap(thumbSource.Width, thumbSource.Height, thumbBuffer);
            thumbPixels = (thumbBuffer, thumbSource.Width, thumbSource.Height);
        }

        return new RenderResult(image.Width, image.Height, levels, thumb, thumbPixels,
            histogram, waveform, vectorscope, renderer, image, _fullPrepared, original ? null : displaySettings);
    }

    private (int[][], int[][]?, int[]?) MeasureScopes(int stride, PixelRect cropArea, int scope) =>
        (NegativeConverter.HistogramBgra(_bgra, stride, cropArea),   // always: the curve editor shows it too
         scope == 1 ? Scopes.Waveform(_bgra, stride, cropArea) : null,
         scope == 2 ? Scopes.Vectorscope(_bgra, stride, cropArea) : null);

    private RgbImage16? _orientedSource;

    private void ShowPreview(int width, int height)
    {
        if (Preview is null || Preview.PixelSize.Width != width || Preview.PixelSize.Height != height)
        {
            Preview = CreateBitmap(width, height, _bgra);
        }
        else
        {
            CopyInto(Preview, _bgra, width, height);
        }
        PreviewVersion++;
    }

    internal static WriteableBitmap CreateBitmap(int width, int height, byte[] bgra)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        CopyInto(bitmap, bgra, width, height);
        return bitmap;
    }

    internal static void CopyInto(WriteableBitmap bitmap, byte[] bgra, int width, int height)
    {
        using var fb = bitmap.Lock();
        int rowBytes = width * 4;
        for (int y = 0; y < height; y++)
            Marshal.Copy(bgra, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
    }

    #endregion

    #region Tools

    /// <summary>Called by the preview when the user has dragged/clicked a rectangle with the active tool.</summary>
    [RelayCommand]
    private void ApplySelection(NormalizedRect rect)
    {
        if (SelectedFrame is null || _oriented is null) return;
        var s = SelectedFrame.Settings;
        switch (Tool)
        {
            case ToolMode.Crop when rect.Width > 0.02 && rect.Height > 0.02:
                SetSettings(s with { Crop = rect, LockedLevels = LevelsLocked ? s.LockedLevels : null });
                Status = "Beskärning satt – autonivåerna räknas nu bara inom rutan.";
                break;

            case ToolMode.FilmBase:
                var filmBase = NegativeConverter.MeasureFilmBase(_oriented, rect);
                SetSettings(s with { FilmBase = filmBase, LockedLevels = null });
                Status = $"Filmbas uppmätt: {filmBase}";
                break;

            case ToolMode.GreyPoint when _levels is not null:
                var neutral = s with { Balance = Rgb.Zero, Temperature = 0, Tint = 0 };
                var balance = NegativeConverter.ComputeNeutralBalance(_oriented, _levels, neutral, rect);
                SetSettings((neutral with { Balance = balance }).WithEnabled(
                    Adjustment.GreyPoint | Adjustment.Temperature | Adjustment.Tint | Adjustment.ColourGroup, true));
                Status = "Gråpunkt satt.";
                break;

            case ToolMode.ColourPick:
                PickColourRange(rect);
                break;
        }
        Tool = ToolMode.None;
    }

    [RelayCommand]
    private void RotateLeft() => Rotate(-90);

    [RelayCommand]
    private void RotateRight() => Rotate(90);

    private void Rotate(int delta)
    {
        var s = CurrentSettings;
        SetSettings(s with { Rotation = (((s.Rotation + delta) % 360) + 360) % 360, Crop = NormalizedRect.Full });
    }

    [RelayCommand]
    private void Flip() => SetSettings(CurrentSettings with { FlipHorizontal = !CurrentSettings.FlipHorizontal, Crop = NormalizedRect.Full });

    [RelayCommand]
    private void ResetCrop() => SetSettings(CurrentSettings with { Crop = NormalizedRect.Full });

    [RelayCommand]
    private void AutoFilmBase() => SetSettings(CurrentSettings with { FilmBase = null, LockedLevels = null });

    /// <summary>The reset dot under a slider: puts that one setting back to its default.</summary>
    [RelayCommand]
    private void ResetSetting(string? name)
    {
        var d = DefaultSettings;
        switch (name)
        {
            case nameof(Exposure): Exposure = d.Exposure; break;
            case nameof(Contrast): Contrast = d.Contrast; break;
            case nameof(Highlights): Highlights = d.Highlights; break;
            case nameof(Shadows): Shadows = d.Shadows; break;
            case nameof(BlackPoint): BlackPoint = d.BlackPoint * 255; break;
            case nameof(WhitePoint): WhitePoint = d.WhitePoint * 255; break;
            case nameof(BlackClip): BlackClip = d.BlackClipPercent; break;
            case nameof(WhiteClip): WhiteClip = d.WhiteClipPercent; break;
            case nameof(Temperature): Temperature = d.Temperature; break;
            case nameof(Tint): Tint = d.Tint; break;
            case nameof(Saturation): Saturation = d.Saturation; break;
            case nameof(Sharpening): Sharpening = d.Sharpening; break;
            case nameof(SharpenRadius): SharpenRadius = d.SharpenRadius; break;
            case nameof(NoiseReduction): NoiseReduction = d.NoiseReduction; break;
            case nameof(ColourNoiseReduction): ColourNoiseReduction = d.ColourNoiseReduction; break;
            case nameof(GrainAmount): GrainAmount = d.GrainAmount; break;
            case nameof(GrainSize): GrainSize = d.GrainSize; break;
            case nameof(GrainColour): GrainColour = d.GrainColour; break;
            case nameof(RangeHueShift): RangeHueShift = 0; break;
            case nameof(RangeSaturation): RangeSaturation = 0; break;
            case nameof(RangeLightness): RangeLightness = 0; break;
        }
    }
    [RelayCommand]
    private void ResetColour() => SetSettings(CurrentSettings with { Balance = Rgb.Zero, Temperature = 0, Tint = 0 });

    [RelayCommand]
    private void ResetAdjustments() => SetSettings(CurrentSettings with
    {
        Exposure = 0, Contrast = 1, Temperature = 0, Tint = 0, Saturation = 1, Shadows = 0, Highlights = 0,
        BlackPoint = 0, WhitePoint = 1, BlackClipPercent = 0.1, WhiteClipPercent = 0.1, Balance = Rgb.Zero, Curves = CurveSet.Identity, Disabled = Adjustment.None,
        Sharpening = 0, SharpenRadius = 1.0, NoiseReduction = 0, ColourNoiseReduction = 0,
        GrainAmount = 0, GrainSize = 2, GrainColour = 0,
        Look = SelectedFrame is { } frame ? DefaultsFor(frame.Path).Look : PhotoLook.Neutral,
        ColourBalance = ColorBalance.Neutral, SelectiveColour = [],
    });

    /// <summary>Copies the current look to every frame in the roll, keeping each frame's own crop.</summary>
    [RelayCommand]
    private void CopyToAll()
    {
        if (SelectedFrame is null) return;
        var source = SelectedFrame.Settings;
        foreach (var f in VisibleFrames.Where(f => f != SelectedFrame))
        {
            // Crop and painted layers belong to each picture; everything else is copied.
            var old = f.Settings;
            var copy = source with { Crop = f.IsEdited ? old.Crop : NormalizedRect.Full, Layers = old.Layers, AutoRotate = old.AutoRotate };
            // A finished JPEG must not be developed like a RAW file, nor the other way round.
            if (ImageLoader.IsRaw(f.Path) != ImageLoader.IsRaw(SelectedFrame.Path)) copy = copy with { Look = old.Look };
            // One turned by the camera's mark and one by hand: the rotations do not mean the same.
            if (old.AutoRotate != source.AutoRotate) copy = copy with { Rotation = old.Rotation, FlipHorizontal = old.FlipHorizontal };
            f.Settings = copy;
            f.IsEdited = true;
        }
        Status = $"Inställningarna kopierade till {VisibleFrames.Count - 1} bild(er){(IsFiltered ? " (de som visas)" : "")}.";
        ScheduleCatalogSave();
    }

    #endregion

    #region Export

    private ExportFormat SelectedFormat => ExportFormatIndex switch
    {
        1 => ExportFormat.Jpeg,
        2 => ExportFormat.Png16,
        _ => ExportFormat.Tiff16,
    };

    [RelayCommand]
    private Task ExportCurrent() =>
        SelectedFrame is null ? Task.CompletedTask : ExportAsync([SelectedFrame]);

    /// <summary>Unconverted frames are still negatives: they are left out of exports.</summary>
    private int _skippedUnconverted;

    [RelayCommand]
    private Task ExportAll() => ExportAsync(VisibleFrames.ToList());

    [RelayCommand]
    private void CancelExport() => _exportCts?.Cancel();

    private async Task ExportAsync(IReadOnlyList<FrameItem> frames)
    {
        if (_dialogs is null || IsExporting) return;
        _skippedUnconverted = frames.Count(f => !f.IsConverted);
        frames = frames.Where(f => f.IsConverted).ToList();
        if (frames.Count == 0)
        {
            Status = "Inget att exportera: bilderna är inte konverterade än (tryck Konvertera eller K).";
            return;
        }
        var folder = await _dialogs.PickFolderAsync(IsPhotoWorkspace ? "Välj mapp för de exporterade bilderna" : "Välj mapp för positiven", frames[0].Folder);
        if (folder is null) return;

        SaveAll();
        _exportCts = new CancellationTokenSource();
        IsExporting = true;
        ProgressValue = 0;
        var progress = new Progress<ExportProgress>(p =>
        {
            ProgressValue = p.Total == 0 ? 0 : 100.0 * p.Completed / p.Total;
            if (p.Completed < p.Total) Status = $"Exporterar {p.Completed + 1}/{p.Total}: {p.CurrentFile}";
        });

        var saved = new List<string>();
        try
        {
            var jobs = frames.Select(f => new ExportJob(f.Path, f.Settings)).ToList();
            var written = await NegativePipeline.ConvertManyAsync(jobs, folder, SelectedFormat, progress, _exportCts.Token, saved);
            Status = $"Klart! {written.Count} bild(er) sparade i {folder}"
                     + (_skippedUnconverted > 0 ? $" ({_skippedUnconverted} okonverterade hoppades över)" : "");
        }
        catch (OperationCanceledException)
        {
            Status = "Exporten avbröts.";
        }
        catch (Exception ex)
        {
            Status = $"Exporten misslyckades: {ex.Message}";
        }
        finally
        {
            // An export into a watched folder must not come back as a new image.
            foreach (var path in saved) _catalog?.Ignore(path);
            if (saved.Count > 0) ScheduleCatalogSave();
            IsExporting = false;
            _exportCts.Dispose();
            _exportCts = null;
        }
    }

    #endregion
}
