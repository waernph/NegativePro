using System;
using System.IO;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using NegativePro.Core.IO;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>One image (file) in the catalog: a negative, or a digital photo in the Foto workspace.</summary>
public partial class FrameItem : ViewModelBase
{
    public FrameItem(CatalogEntry entry, ConversionSettings? defaults = null)
    {
        Entry = entry;
        Settings = entry.Settings ?? defaults ?? ConversionSettings.Default;
        IsEdited = entry.Settings is not null;
        Rating = entry.Rating;
        IsFavorite = entry.IsFavorite;
        IsConverted = entry.IsConverted;
    }

    /// <summary>A marked colour chart in this frame (for film calibration), or null.</summary>
    public NegativePro.Core.Imaging.NormalizedRect? ChartArea
    {
        get => Entry.ChartArea;
        set
        {
            Entry.ChartArea = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChart));
        }
    }

    public bool HasChart => Entry.ChartArea is not null;

    /// <summary>The chart the marking is for (null = ColorChecker Classic).</summary>
    public string ChartId
    {
        get => Entry.ChartId ?? NegativePro.Core.Processing.ChartDefinition.ColorCheckerClassic.Id;
        set => Entry.ChartId = value;
    }

    public bool HasChartFor(string chartId) => Entry.ChartArea is not null && ChartId == chartId;

    /// <summary>False while the frame is shown as the imported negative; true once the user has converted it.</summary>
    [ObservableProperty]
    public partial bool IsConverted { get; set; }

    partial void OnIsConvertedChanged(bool value)
    {
        Entry.Converted = value;
        MarkChanged?.Invoke(this);
    }

    /// <summary>Raised when the rating or favourite mark changes (so the catalog is saved and the filter re-applied).</summary>
    internal event Action<FrameItem>? MarkChanged;

    /// <summary>0 = no rating, 1–5 stars.</summary>
    [ObservableProperty]
    public partial int Rating { get; set; }

    [ObservableProperty]
    public partial bool IsFavorite { get; set; }

    partial void OnRatingChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 5);
        if (clamped != value) { Rating = clamped; return; }
        Entry.Rating = value;
        MarkChanged?.Invoke(this);
    }

    partial void OnIsFavoriteChanged(bool value)
    {
        Entry.IsFavorite = value;
        MarkChanged?.Invoke(this);
    }

    public CatalogEntry Entry { get; }
    public Guid Id => Entry.Id;
    public string Path => Entry.Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? Directory.GetCurrentDirectory();

    public ConversionSettings Settings { get; set; }

    /// <summary>True once the user (or a sidecar file) has given this frame its own settings.</summary>
    public bool IsEdited { get; set; }

    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; set; }

    /// <summary>The file could not be found at its path (moved, renamed or on a disconnected drive).</summary>
    [ObservableProperty]
    public partial bool IsMissing { get; set; }

    /// <summary>Thumbnail rendering failed (unreadable file); don't retry this session.</summary>
    internal bool ThumbnailFailed { get; set; }

    /// <summary>Latest rendered thumbnail pixels not yet written to the catalog (BGRA).</summary>
    internal (byte[] Bgra, int Width, int Height)? PendingThumbnail { get; set; }

    /// <summary>Copies the in-memory state into the catalog entry.</summary>
    internal void Store() => Entry.Settings = IsEdited ? Settings : null;
}
