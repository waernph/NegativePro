using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.App.Services;
using NegativePro.Core.Imaging;
using NegativePro.Core.IO;
using NegativePro.Core.Processing;
using PixelRect = NegativePro.Core.Imaging.PixelRect;

namespace NegativePro.App.ViewModels;

/// <summary>The catalog: which files are imported, their settings and thumbnails (see <see cref="Catalog"/>).</summary>
public partial class MainViewModel
{
    private Catalog? _catalog;
    private bool _saveScheduled, _thumbWorkerRunning;

    [ObservableProperty] public partial string WindowTitle { get; set; } = "NegativePro";

    public string CatalogFolder => _catalog?.Folder ?? "";

    // --- Film strip thumbnail size and panel widths ---
    public const double MinThumbnailHeight = 60, MaxThumbnailHeight = 220;
    // Item padding (2 × 6) plus list border/scrollbar.
    private const double ThumbnailAspect = 1.5, StripChrome = 44;
    public const double MinStripWidth = 150, MaxStripWidth = 900, DefaultStripWidth = 280;
    public const double MinPanelWidth = 260, MaxPanelWidth = 800;
    private bool _prefsSaveScheduled;

    /// <summary>Height of each thumbnail in the film strip (device-independent pixels).</summary>
    [ObservableProperty] public partial double ThumbnailHeight { get; set; } = 130;

    public double ThumbnailWidth => Math.Round(ThumbnailHeight * ThumbnailAspect);

    /// <summary>Width of the film strip, set by dragging its edge. Small thumbnails wrap into several columns.</summary>
    [ObservableProperty] public partial double StripWidth { get; set; } = DefaultStripWidth;

    /// <summary>Width of the adjustments panel, set by dragging its edge.</summary>
    [ObservableProperty] public partial double PanelWidth { get; set; } = 320;

    /// <summary>The Foto workspace starts wider so the colour wheels get room.</summary>
    public double DefaultPanelWidth => IsPhotoWorkspace ? 400 : 320;

    partial void OnThumbnailHeightChanged(double value)
    {
        var clamped = Math.Clamp(Math.Round(value), MinThumbnailHeight, MaxThumbnailHeight);
        if (clamped != value) { ThumbnailHeight = clamped; return; }
        OnPropertyChanged(nameof(ThumbnailWidth));
        // A thumbnail larger than the strip widens the strip.
        if (ThumbnailWidth + StripChrome > StripWidth) StripWidth = ThumbnailWidth + StripChrome;
        SavePreferencesLater();
    }

    partial void OnStripWidthChanged(double value)
    {
        var clamped = Math.Clamp(Math.Round(value), MinStripWidth, MaxStripWidth);
        if (clamped != value) { StripWidth = clamped; return; }
        // A strip narrower than the thumbnails shrinks them to fit.
        if (ThumbnailWidth + StripChrome > value)
            ThumbnailHeight = Math.Max(MinThumbnailHeight, Math.Floor((value - StripChrome) / ThumbnailAspect));
        SavePreferencesLater();
    }

    partial void OnPanelWidthChanged(double value)
    {
        var clamped = Math.Clamp(Math.Round(value), MinPanelWidth, MaxPanelWidth);
        if (clamped != value) { PanelWidth = clamped; return; }
        SavePreferencesLater();
    }

    public void ResetStripWidth() => StripWidth = Math.Max(DefaultStripWidth, ThumbnailWidth + StripChrome);

    public void ResetPanelWidth() => PanelWidth = DefaultPanelWidth;

    /// <summary>Restores the panel widths saved for this workspace.</summary>
    public void LoadLayout(AppPreferences prefs)
    {
        var layout = IsPhotoWorkspace ? prefs.PhotoLayout : prefs.NegativeLayout;
        PanelWidth = layout?.PanelWidth ?? DefaultPanelWidth;
        if (layout?.StripWidth is { } strip) StripWidth = strip;
    }

    /// <summary>Writes the view preferences (thumbnail size, chosen scope, panel widths) shortly after they change.</summary>
    private async void SavePreferencesLater()
    {
        if (_prefsSaveScheduled) return;
        _prefsSaveScheduled = true;
        await Task.Delay(800);
        _prefsSaveScheduled = false;
        var prefs = AppPreferences.Load();
        prefs.ThumbnailHeight = ThumbnailHeight;
        prefs.ScopeIndex = ScopeIndex;
        var layout = new PanelLayout { StripWidth = StripWidth, PanelWidth = PanelWidth };
        if (IsPhotoWorkspace) prefs.PhotoLayout = layout; else prefs.NegativeLayout = layout;
        prefs.Save();
    }

    /// <summary>Opens (or creates) the catalog in <paramref name="folder"/> and shows its images.</summary>
    public bool OpenCatalog(string folder)
    {
        Catalog catalog;
        try
        {
            catalog = Catalog.Open(folder);
        }
        catch (Exception ex)
        {
            Status = $"Kunde inte öppna katalogen {folder}: {ex.Message}";
            return false;
        }

        SaveAll();
        _previewCache.Clear();
        SelectedFrame = null;
        VisibleFrames.Clear();
        Frames.Clear();

        _catalog = catalog;
        OpenProfiles(catalog.Folder);
        foreach (var entry in catalog.Entries)
        {
            var frame = new FrameItem(entry, DefaultsFor(entry.Path));
            Track(frame);
            Frames.Add(frame);
        }
        RefreshFilter();
        OnPropertyChanged(nameof(HasFrames));
        OnPropertyChanged(nameof(CatalogFolder));
        WindowTitle = $"NegativePro – {(IsPhotoWorkspace ? "Foto" : "Negativ")} – {catalog.Name}";
        Status = Frames.Count == 0
            ? $"Katalogen {catalog.Folder} är tom. Importera {(IsPhotoWorkspace ? "bilder" : "negativ")} med Öppna filer eller Öppna mapp."
            : $"Katalog {catalog.Name}: {Frames.Count} bild(er).";

        SelectedFrame = VisibleFrames.FirstOrDefault(f => f.Id == catalog.SelectedId) ?? VisibleFrames.FirstOrDefault();
        _ = LoadThumbnailsAndCheckFilesAsync(catalog, Frames.ToList());
        ShowWatchedFolders();
        if (HasWatchedFolders) _ = ScanWatchedFoldersAsync(manual: false);   // what came while the app was closed
        return true;
    }

    [RelayCommand]
    private async Task ChooseCatalog()
    {
        if (_dialogs is null) return;
        var folder = await _dialogs.PickFolderAsync("Välj eller skapa en katalogmapp", _catalog?.Folder);
        if (folder is null) return;
        bool isNew = !Catalog.Exists(folder);
        if (!OpenCatalog(folder)) return;
        var prefs = AppPreferences.Load();
        if (IsPhotoWorkspace) prefs.PhotoCatalogFolder = _catalog!.Folder;
        else prefs.CatalogFolder = _catalog!.Folder;
        prefs.Save();
        if (isNew) Status = $"Ny katalog skapad i {_catalog.Folder}.";
    }

    /// <summary>Adds files to the catalog (references only). Settings in old sidecar files are picked up.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        if (_catalog is null) return;
        var added = AddToCatalog(paths);
        if (added.Count == 0)
        {
            Status = "Inga nya filer som stöds (CR3, CR2, DNG, TIFF, JPEG, PNG …), eller så finns de redan i katalogen.";
            return;
        }
        ShowImported(added);
        Status = $"{added.Count} bild(er) importerade till katalogen {_catalog.Name}.";
    }

    /// <summary>Saves and shows images the user just imported, and selects the first.</summary>
    private void ShowImported(IReadOnlyList<FrameItem> added)
    {
        SaveCatalogNow();
        // Show the new images even if a filter was hiding them.
        if (IsFiltered) ClearFilter(); else RefreshFilter();
        SelectedFrame = added[0];
        StartThumbnailWorker();
    }

    /// <summary>Adds the files that are new and supported; the caller shows and saves them.</summary>
    private List<FrameItem> AddToCatalog(IEnumerable<string> paths)
    {
        if (_catalog is null) return [];
        var existing = Frames.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<FrameItem>();
        foreach (var path in paths.Where(ImageLoader.IsSupported).Select(Path.GetFullPath).Where(existing.Add))
        {
            // Old .negpro.json sidecars belong to negatives; digital photos are imported ready to edit.
            var entry = _catalog.Add(path, IsPhotoWorkspace ? null : SidecarStore.TryLoad(path));
            if (IsPhotoWorkspace) entry.Converted = true;
            var frame = new FrameItem(entry, DefaultsFor(entry.Path));
            Track(frame);
            Frames.Add(frame);
            added.Add(frame);
        }
        OnPropertyChanged(nameof(HasFrames));
        return added;
    }

    [RelayCommand]
    private void RemoveFrame()
    {
        if (SelectedFrame is not { } frame || _catalog is null) return;
        int index = VisibleFrames.IndexOf(frame);
        _previewCache.Remove(_previewCache.FirstOrDefault(e => e.Frame == frame));
        var next = VisibleFrames.Where(f => f != frame).ElementAtOrDefault(Math.Max(0, index));
        next ??= VisibleFrames.LastOrDefault(f => f != frame);
        SelectedFrame = next;
        frame.MarkChanged -= OnFrameMarkChanged;
        Frames.Remove(frame);
        _catalog.Remove(frame.Id);
        SaveCatalogNow();
        RefreshFilter();
        OnPropertyChanged(nameof(HasFrames));
        Status = $"{frame.Name} togs bort från katalogen (filen ligger kvar på disken).";
    }

    /// <summary>Stores a frame's settings in the catalog and writes its latest thumbnail in the background.</summary>
    private void SaveFrame(FrameItem frame)
    {
        if (_catalog is not { } catalog) return;
        frame.Store();
        if (frame.PendingThumbnail is { } t)
        {
            frame.PendingThumbnail = null;
            _ = Task.Run(() => TrySaveThumbnail(catalog, frame.Id, t.Bgra, t.Width, t.Height));
        }
        ScheduleCatalogSave();
    }

    /// <summary>Saves everything now (on exit, before export, when switching catalog).</summary>
    public void SaveAll()
    {
        if (_catalog is not { } catalog) return;
        foreach (var f in Frames)
        {
            f.Store();
            if (f.PendingThumbnail is { } t)
            {
                f.PendingThumbnail = null;
                TrySaveThumbnail(catalog, f.Id, t.Bgra, t.Width, t.Height);
            }
        }
        SaveCatalogNow();
    }

    private void SaveCatalogNow()
    {
        if (_catalog is null) return;
        _catalog.SelectedId = SelectedFrame?.Id;
        try
        {
            _catalog.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Kunde inte spara katalogen: {ex.Message}";
        }
    }

    /// <summary>Coalesces frequent changes (slider drags) into one write a moment later.</summary>
    private async void ScheduleCatalogSave()
    {
        if (_saveScheduled) return;
        _saveScheduled = true;
        await Task.Delay(1000);
        // Not in the middle of a brush stroke (saving runs on the UI thread and would make the brush stutter).
        while (_stroke is not null) await Task.Delay(300);
        _saveScheduled = false;
        foreach (var f in Frames) f.Store();
        SaveCatalogNow();
    }

    private static void TrySaveThumbnail(Catalog catalog, Guid id, byte[] bgra, int width, int height)
    {
        try { catalog.SaveThumbnail(id, bgra, width, height); }
        catch (Exception) { /* a missing thumbnail is regenerated next time */ }
    }

    /// <summary>Shows stored thumbnails, marks files that can't be found, then renders missing thumbnails.</summary>
    private async Task LoadThumbnailsAndCheckFilesAsync(Catalog catalog, List<FrameItem> frames)
    {
        bool outdated = IsPhotoWorkspace && catalog.SavedVersion < Catalog.CurrentVersion;
        foreach (var frame in frames)
        {
            var (thumb, missing) = await Task.Run(() =>
            {
                bool exists = File.Exists(frame.Path);
                var path = catalog.ThumbnailPath(frame.Id);
                // Thumbnails of untouched RAW photos from before the camera look: render them again.
                if (outdated && !frame.IsEdited && ImageLoader.IsRaw(frame.Path) && exists) return ((Bitmap?)null, false);
                Bitmap? bitmap = null;
                try { if (File.Exists(path)) bitmap = new Bitmap(path); }
                catch (Exception) { }
                return (bitmap, !exists);
            });
            if (_catalog != catalog) return;
            frame.IsMissing = missing;
            if (thumb is not null && frame.Thumbnail is null) frame.Thumbnail = thumb;
        }
        StartThumbnailWorker();
    }

    /// <summary>Renders thumbnails for frames that have none yet, one at a time in the background.</summary>
    private async void StartThumbnailWorker()
    {
        if (_thumbWorkerRunning) return;
        _thumbWorkerRunning = true;
        try
        {
            while (_catalog is { } catalog
                   && Frames.FirstOrDefault(f => f.Thumbnail is null && !f.IsMissing && !f.ThumbnailFailed) is { } frame)
            {
                var settings = frame.Settings;
                bool converted = frame.IsConverted;
                try
                {
                    var kind = DecodeKind;
                    var (bgra, w, h) = await Task.Run(() => RenderThumbnail(frame.Path, settings, converted, kind));
                    if (_catalog != catalog || !Frames.Contains(frame)) continue;
                    if (frame.Thumbnail is null) frame.Thumbnail = CreateBitmap(w, h, bgra);
                    await Task.Run(() => TrySaveThumbnail(catalog, frame.Id, bgra, w, h));
                }
                catch (Exception)
                {
                    frame.ThumbnailFailed = true;
                    if (!File.Exists(frame.Path)) frame.IsMissing = true;
                }
            }
        }
        finally
        {
            _thumbWorkerRunning = false;
        }
    }

    private static (byte[] Bgra, int Width, int Height) RenderThumbnail(string path, ConversionSettings settings, bool converted,
        FilmKind decodeKind)
    {
        var decoded = ImageLoader.Load(path, decodeKind).Downscale(NegativePipeline.AnalysisSize);
        var image = NegativePipeline.PrepareSource(decoded, settings);
        var levels = NegativeConverter.Analyze(image, settings);
        var renderer = converted ? new NegativeRenderer(image.Transfer, levels, settings) : NegativeRenderer.Original(image.Transfer);
        var small = image.Crop(settings.Crop.ToPixels(image.Width, image.Height)).Downscale(ThumbnailSize);
        var buffer = new byte[small.Width * small.Height * 4];
        renderer.RenderBgra(small, new PixelRect(0, 0, small.Width, small.Height), buffer, small.Width * 4);
        return (buffer, small.Width, small.Height);
    }
}
