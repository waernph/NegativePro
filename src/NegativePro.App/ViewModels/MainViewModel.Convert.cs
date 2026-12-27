using System.Linq;
using CommunityToolkit.Mvvm.Input;

namespace NegativePro.App.ViewModels;

/// <summary>
/// Imported images start as negatives (shown as scanned, orange mask and all); the user converts them
/// when ready, typically after picking the film base on the negative.
/// </summary>
public partial class MainViewModel
{
    private bool _shownConverted;

    /// <summary>The selected frame has been converted: the adjustment groups apply.</summary>
    public bool IsSelectedConverted => SelectedFrame?.IsConverted == true;

    /// <summary>The selected frame is still a negative (show the convert button and badge).</summary>
    public bool ShowsNegative => SelectedFrame is { IsConverted: false };

    public bool ShowOriginalBadge => ShowOriginal && IsSelectedConverted;

    public bool HasUnconverted => VisibleFrames.Any(f => !f.IsConverted);

    private void RaiseConversionState()
    {
        _shownConverted = IsSelectedConverted;
        OnPropertyChanged(nameof(IsSelectedConverted));
        OnPropertyChanged(nameof(ShowsNegative));
        OnPropertyChanged(nameof(HasUnconverted));
        OnPropertyChanged(nameof(ShowOriginalBadge));
        OnPropertyChanged(nameof(ToolHint));
    }

    /// <summary>Converts the selected negative (K).</summary>
    [RelayCommand]
    private void Convert()
    {
        if (SelectedFrame is not { IsConverted: false } frame) return;
        ShowOriginal = false;
        frame.IsConverted = true;
        Status = $"{frame.Name} konverterad.";
    }

    /// <summary>Converts every visible negative; their thumbnails are re-rendered in the background.</summary>
    [RelayCommand]
    private void ConvertAll()
    {
        var negatives = VisibleFrames.Where(f => !f.IsConverted).ToList();
        if (negatives.Count == 0) return;
        ShowOriginal = false;
        foreach (var f in negatives)
        {
            f.IsConverted = true;
            if (f != SelectedFrame)
            {
                f.Thumbnail = null;          // the thumbnail worker renders the converted version
                f.ThumbnailFailed = false;
            }
        }
        OnPropertyChanged(nameof(HasUnconverted));
        StartThumbnailWorker();
        Status = $"{negatives.Count} negativ konverterade.";
    }

    /// <summary>Back to the negative (settings are kept, so converting again gives the same result).</summary>
    [RelayCommand]
    private void RevertToNegative()
    {
        if (SelectedFrame is not { IsConverted: true } frame) return;
        frame.IsConverted = false;
        Status = $"{frame.Name} visas som negativ igen. Inställningarna finns kvar.";
    }
}
