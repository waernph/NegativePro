using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.App.Services;
using NegativePro.Core.Imaging;
using NegativePro.Core.IO;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>One row in the profile list.</summary>
public sealed record ProfileInfo(string Name, string Description);

/// <summary>
/// The "Filmprofiler" dialog: lists the catalog's profiles (delete with two clicks) and makes new ones, either
/// from the look of the frame on screen or from photographed colour charts (calibration).
/// </summary>
public partial class ProfileManagerViewModel : ObservableObject
{
    private static readonly NormalizedRect NoChart = new(0, 0, 0, 0);
    private const int ChartPreviewSize = 1600;

    private readonly MainViewModel _main;
    private readonly FilmProfileStore _store;

    public ProfileManagerViewModel(MainViewModel main)
    {
        _main = main;
        _store = main.ProfileStore ?? throw new InvalidOperationException("Ingen katalog är öppen.");
        ChartFrames = [.. main.AllFrames];
        RefreshProfiles();
        CurrentFrameText = main.SelectedFrameName is { } name
            ? $"Sparar ton, färg, kurvor och skärpa från {name} (inte filmbas, beskärning eller exponering)."
            : "Välj en bild i huvudfönstret först.";
        LoadCharts(AppPreferences.Load().ChartId);
        SelectedChartFrame = ChartFrames.FirstOrDefault(f => f.ChartArea is not null) ?? ChartFrames.FirstOrDefault();
    }

    /// <summary>Set by the window: asks the user for a reference file.</summary>
    public Func<Task<string?>>? PickReferenceFile { get; set; }

    /// <summary>Shown under the dialog's tabs: what just happened.</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = "";

    #region Profile list

    public ObservableCollection<ProfileInfo> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    public partial ProfileInfo? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial bool IsDeleteArmed { get; set; }

    private int _armVersion;

    public bool HasNoProfiles => Profiles.Count == 0;

    private void RefreshProfiles(string? select = null)
    {
        var keep = select ?? SelectedProfile?.Name;
        Profiles.Clear();
        foreach (var p in _store.Profiles) Profiles.Add(new ProfileInfo(p.Name, Describe(p)));
        SelectedProfile = Profiles.FirstOrDefault(p => p.Name == keep) ?? Profiles.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoProfiles));
        _main.RefreshProfileNames();
    }

    private static string Describe(FilmProfile p)
    {
        var parts = new List<string>();
        if (p.Calibration is { } cal)
            parts.Add($"Kalibrerad från {cal.Frames} färgkart{(cal.Frames == 1 ? "a" : "or")}" + (cal.Chart is { } chart ? $" ({chart})" : "") + $", ΔE {cal.MeanDeltaE:0.0}");
        var look = new List<string>();
        if (p.Saturation != 1) look.Add($"mättnad {p.Saturation:0.00}");
        if (p.Contrast != 1) look.Add($"kontrast {p.Contrast:0.00}");
        if (p.Highlights != 0 || p.Shadows != 0) look.Add("högdagrar/skuggor");
        if (p.Temperature != 0 || p.Tint != 0) look.Add("färgtemperatur");
        if (!p.Curves.IsIdentity) look.Add("kurvor");
        if (p.Sharpening != 0 || p.NoiseReduction != 0 || p.ColourNoiseReduction != 0) look.Add("skärpa/brus");
        parts.Add(look.Count == 0 ? "Neutralt utseende" : "Utseende: " + string.Join(", ", look));
        return string.Join(" · ", parts);
    }

    partial void OnSelectedProfileChanged(ProfileInfo? value) => IsDeleteArmed = false;

    /// <summary>First click arms the button; a second click within 4 s deletes.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private async Task DeleteProfile()
    {
        if (SelectedProfile is not { } profile) return;
        if (!IsDeleteArmed)
        {
            IsDeleteArmed = true;
            int version = ++_armVersion;
            Message = $"Klicka på Ta bort igen för att ta bort {profile.Name}.";
            await Task.Delay(4000);
            if (version == _armVersion && IsDeleteArmed)
            {
                IsDeleteArmed = false;
                Message = "";
            }
            return;
        }
        IsDeleteArmed = false;
        _armVersion++;
        _store.Remove(profile.Name);
        RefreshProfiles();
        Message = $"{profile.Name} borttagen. Bilder som använder den behåller sina inställningar.";
    }

    private bool HasSelectedProfile() => SelectedProfile is not null;

    #endregion

    #region From the current frame

    public string CurrentFrameText { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveFromFrameCommand))]
    public partial string FrameProfileName { get; set; } = "";

    private bool CanSaveFromFrame() => _main.SelectedFrameSettings is not null && ValidName(FrameProfileName);

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && !string.Equals(name.Trim(), MainViewModel.NoProfile, StringComparison.CurrentCultureIgnoreCase);

    [RelayCommand(CanExecute = nameof(CanSaveFromFrame))]
    private void SaveFromFrame()
    {
        if (_main.SelectedFrameSettings is not { } settings) return;
        var name = FrameProfileName.Trim();
        bool replaced = _store.Find(name) is not null;
        try { _store.Put(FilmProfile.From(name, settings)); }
        catch (Exception ex)
        {
            Message = $"Kunde inte spara profilen: {ex.Message}";
            return;
        }
        _main.TagSelectedFrame(name);
        FrameProfileName = "";
        RefreshProfiles(name);
        Message = replaced ? $"{name} uppdaterad." : $"{name} sparad.";
    }

    #endregion

    #region From colour charts

    public IReadOnlyList<FrameItem> ChartFrames { get; }

    public ObservableCollection<ChartDefinition> Charts { get; } = [];

    [ObservableProperty]
    public partial ChartDefinition SelectedChart { get; set; } = ChartDefinition.ColorCheckerClassic;

    public string ChartDescription => SelectedChart.Description;
    public int ChartColumns => SelectedChart.Columns;
    public int ChartRows => SelectedChart.Rows;

    private void LoadCharts(string? selectId)
    {
        var (charts, problems) = ChartLibrary.Load();
        Charts.Clear();
        foreach (var chart in charts) Charts.Add(chart);
        SelectedChart = Charts.FirstOrDefault(c => c.Id == selectId) ?? Charts[0];
        if (problems.Count > 0) Message = "Kunde inte läsa: " + string.Join("; ", problems);
    }

    partial void OnSelectedChartChanged(ChartDefinition value)
    {
        OnPropertyChanged(nameof(ChartDescription));
        OnPropertyChanged(nameof(ChartColumns));
        OnPropertyChanged(nameof(ChartRows));
        RaiseChartState();
        var prefs = AppPreferences.Load();
        if (prefs.ChartId != value.Id) { prefs.ChartId = value.Id; prefs.Save(); }
    }

    /// <summary>Adds a manufacturer's reference file (CGATS text) to the charts to choose from.</summary>
    [RelayCommand]
    private async Task ImportChart()
    {
        if (PickReferenceFile is null || await PickReferenceFile() is not { } path) return;
        try
        {
            var chart = ChartLibrary.Import(path);
            LoadCharts(chart.Id);
            Message = $"{chart.Name} tillagd: {chart.Description}";
        }
        catch (Exception ex) when (ex is System.IO.IOException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            Message = $"Kunde inte läsa referensfilen: {ex.Message}";
        }
    }

    [ObservableProperty]
    public partial FrameItem? SelectedChartFrame { get; set; }

    [ObservableProperty]
    public partial Bitmap? ChartImage { get; set; }

    [ObservableProperty]
    public partial int ChartImageVersion { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingChartImage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCalibrationCommand))]
    public partial string CalibrationName { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCalibrationCommand))]
    public partial bool IsCalibrating { get; set; }

    /// <summary>The selected frame's marking, when it is for the chosen chart.</summary>
    public NormalizedRect ShownChartArea =>
        SelectedChartFrame is { } f && f.HasChartFor(SelectedChart.Id) ? f.ChartArea!.Value : NoChart;

    public int ChartFrameCount => ChartFrames.Count(f => f.HasChartFor(SelectedChart.Id));

    /// <summary>Frames marked with a different chart than the chosen one (not used now).</summary>
    private int OtherChartCount => ChartFrames.Count(f => f.HasChart && !f.HasChartFor(SelectedChart.Id));

    public string ChartSummary => ChartFrameCount switch
    {
        0 => "Ingen karta markerad än.",
        1 => "Karta markerad i 1 bild. Fler exponeringar (t.ex. −2, 0, +2) ger bättre kurvor.",
        var n => $"Karta markerad i {n} bilder.",
    } + (OtherChartCount switch
    {
        0 => "",
        1 => " (1 bild är markerad för en annan karta och räknas inte.)",
        var o => $" ({o} bilder är markerade för andra kartor och räknas inte.)",
    });

    private RgbImage16? _chartSource;   // oriented negative of the selected frame, for checking a marking
    private Rgb _chartBase;
    private int _loadVersion;

    partial void OnSelectedChartFrameChanged(FrameItem? value)
    {
        RaiseChartState();
        _ = LoadChartImageAsync(value);
    }

    private async Task LoadChartImageAsync(FrameItem? frame)
    {
        int version = ++_loadVersion;
        _chartSource = null;
        ChartImage = null;
        if (frame is null || frame.IsMissing) return;
        IsLoadingChartImage = true;
        try
        {
            var settings = frame.Settings with { Calibration = null, LockedLevels = null };
            var (image, filmBase, bgra) = await Task.Run(() =>
            {
                var img = NegativePipeline.PrepareSource(ImageLoader.Load(frame.Path).Downscale(ChartPreviewSize), settings);
                var b = settings.FilmBase ?? NegativeConverter.Analyze(img, settings).Base;
                var buffer = new byte[img.Width * img.Height * 4];
                NegativeRenderer.Original(img.Transfer).RenderBgra(img, new PixelRect(0, 0, img.Width, img.Height), buffer, img.Width * 4);
                return (img, b, buffer);
            });
            if (version != _loadVersion) return;
            _chartSource = image;
            _chartBase = filmBase;
            ChartImage = MainViewModel.CreateBitmap(image.Width, image.Height, bgra);
            ChartImageVersion++;
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) Message = $"Kunde inte läsa {frame.Name}: {ex.Message}";
        }
        finally
        {
            if (version == _loadVersion) IsLoadingChartImage = false;
        }
    }

    private void RaiseChartState()
    {
        OnPropertyChanged(nameof(ShownChartArea));
        OnPropertyChanged(nameof(ChartFrameCount));
        OnPropertyChanged(nameof(ChartSummary));
        ClearChartCommand.NotifyCanExecuteChanged();
        CreateCalibrationCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The rectangle dragged on the chart image: checked right away so a misplaced one is noticed.</summary>
    [RelayCommand]
    private void MarkChart(NormalizedRect rect)
    {
        if (SelectedChartFrame is not { } frame || _chartSource is null) return;
        if (rect.Width < 0.03 || rect.Height < 0.03)
        {
            Message = "Rutan är för liten. Dra den från hörn till hörn över färgrutorna (utan kartans svarta kant).";
            return;
        }
        var chart = SelectedChart;
        var (sample, orientation) = ColorChecker.Sample(_chartSource, rect, _chartBase, FilmKind.Color, chart);
        // The greys get denser towards white in every channel, or this isn't the chart (or not all of it).
        var greys = chart.Greys;
        bool looksRight = Enumerable.Range(0, 3).All(c =>
            greys.Zip(greys.Skip(1)).Count(p => sample.Density[p.First][c] > sample.Density[p.Second][c]) >= (greys.Length - 1) * 0.75);
        frame.ChartId = chart.Id;
        frame.ChartArea = rect;
        _main.MarkCatalogChanged();
        RaiseChartState();
        Message = looksRight
            ? $"Färgkarta markerad i {frame.Name} ({orientation}). De gröna rutorna ska ligga mitt i varje ruta."
            : $"Markerad i {frame.Name}, men grårutorna ser inte ut som väntat. Är rätt karta vald, och täcker rutan exakt kartans {chart.PatchCount} rutor?";
    }

    private bool CanClearChart() => SelectedChartFrame?.HasChartFor(SelectedChart.Id) == true;

    [RelayCommand(CanExecute = nameof(CanClearChart))]
    private void ClearChart()
    {
        if (SelectedChartFrame is null) return;
        SelectedChartFrame.ChartArea = null;
        _main.MarkCatalogChanged();
        RaiseChartState();
    }

    private bool CanCreateCalibration() => !IsCalibrating && ChartFrameCount > 0 && ValidName(CalibrationName);

    /// <summary>Measures every marked chart and saves a profile with the calibration. A profile with the same
    /// name keeps its look and gets the new calibration.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateCalibration))]
    private async Task CreateCalibration()
    {
        var frames = ChartFrames.Where(f => f.HasChartFor(SelectedChart.Id) && !f.IsMissing).ToList();
        if (frames.Count == 0) return;
        var name = CalibrationName.Trim();
        var chart = SelectedChart;
        IsCalibrating = true;
        Message = $"Mäter {frames.Count} färgkart{(frames.Count == 1 ? "a" : "or")} …";
        try
        {
            // One film base for all (same roll); prefer one the user measured.
            var measuredBase = frames.Select(f => f.Settings.FilmBase).FirstOrDefault(b => b is not null);
            var jobs = frames.Select(f => (f.Path, Settings: f.Settings with { Calibration = null, LockedLevels = null }, Area: f.ChartArea!.Value)).ToList();
            var calibration = await Task.Run(() =>
            {
                var samples = new List<ChartSample>();
                foreach (var (path, settings, area) in jobs)
                {
                    var image = NegativePipeline.PrepareSource(ImageLoader.Load(path).Downscale(NegativePipeline.AnalysisSize), settings);
                    var filmBase = measuredBase ?? NegativeConverter.Analyze(image, settings).Base;
                    samples.Add(ColorChecker.Sample(image, area, filmBase, FilmKind.Color, chart).Sample);
                }
                return ColorChecker.Fit(samples, chart);
            });

            var profile = (_store.Find(name) ?? new FilmProfile { Name = name }) with { Name = name, Calibration = calibration };
            _store.Put(profile);
            CalibrationName = "";
            RefreshProfiles(name);
            Message = $"{name} skapad från {calibration.Frames} färgkart{(calibration.Frames == 1 ? "a" : "or")}. "
                      + $"Färgavvikelse på kartan: ΔE {calibration.MeanDeltaE:0.0} i snitt, {calibration.MaxDeltaE:0.0} som mest"
                      + (calibration.MeanDeltaE <= 3 ? " (bra)." : calibration.MeanDeltaE <= 6 ? " (godtagbart)." : " (högt: kontrollera markeringarna och filmbasen).")
                      + (chart.IsGreyOnly ? " Gråskalan kalibrerar kurvorna; färgerna lämnas som de är." : "")
                      + (measuredBase is null ? " Tips: mät filmbasen för bästa resultat." : "");
        }
        catch (Exception ex)
        {
            Message = $"Kunde inte skapa profilen: {ex.Message}";
        }
        finally
        {
            IsCalibrating = false;
        }
    }

    #endregion
}
