using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NegativePro.App.ViewModels;

/// <summary>Star ratings, favourite marks and the film-strip filter.</summary>
public partial class MainViewModel
{
    /// <summary>The frames shown in the film strip: <see cref="Frames"/> that pass the filter, in the same order.</summary>
    public ObservableCollection<FrameItem> VisibleFrames { get; } = [];

    public IReadOnlyList<string> RatingFilters { get; } =
        ["Alla betyg", "★ eller mer", "★★ eller mer", "★★★ eller mer", "★★★★ eller mer", "★★★★★", "Utan betyg"];

    private const int UnratedFilter = 6;

    /// <summary>Index into <see cref="RatingFilters"/>.</summary>
    [ObservableProperty] public partial int RatingFilterIndex { get; set; }

    [ObservableProperty] public partial bool FavoritesOnly { get; set; }

    public bool IsFiltered => RatingFilterIndex != 0 || FavoritesOnly;

    public bool NoFrameMatches => IsFiltered && VisibleFrames.Count == 0 && Frames.Count > 0;

    public string FilterSummary => IsFiltered ? $"Visar {VisibleFrames.Count} av {Frames.Count}" : Frames.Count == 1 ? "1 bild" : $"{Frames.Count} bilder";

    partial void OnRatingFilterIndexChanged(int value) => RefreshFilter();
    partial void OnFavoritesOnlyChanged(bool value) => RefreshFilter();

    private bool Matches(FrameItem f) =>
        (!FavoritesOnly || f.IsFavorite) &&
        RatingFilterIndex switch
        {
            0 => true,
            UnratedFilter => f.Rating == 0,
            var min => f.Rating >= min,
        };

    /// <summary>Brings <see cref="VisibleFrames"/> in line with the filter without disturbing the selection
    /// more than necessary: if the selected frame is filtered out, the nearest visible one is selected first.</summary>
    private void RefreshFilter()
    {
        var target = Frames.Where(Matches).ToList();
        var keep = target.ToHashSet();

        if (SelectedFrame is { } selected && !keep.Contains(selected))
        {
            int index = Frames.IndexOf(selected);
            SelectedFrame = target.FirstOrDefault(f => Frames.IndexOf(f) > index) ?? target.LastOrDefault();
        }

        for (int i = VisibleFrames.Count - 1; i >= 0; i--)
            if (!keep.Contains(VisibleFrames[i])) VisibleFrames.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
            if (i >= VisibleFrames.Count || VisibleFrames[i] != target[i]) VisibleFrames.Insert(i, target[i]);

        if (SelectedFrame is null && target.Count > 0) SelectedFrame = target[0];
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(FilterSummary));
        OnPropertyChanged(nameof(NoFrameMatches));
    }

    [RelayCommand]
    private void ClearFilter()
    {
        FavoritesOnly = false;
        RatingFilterIndex = 0;
    }

    /// <summary>Keyboard 0–5: sets the selected frame's rating (0 clears it).</summary>
    [RelayCommand]
    private void SetRating(string? stars)
    {
        if (SelectedFrame is { } frame && int.TryParse(stars, out var n)) frame.Rating = n;
    }

    [RelayCommand]
    private void ToggleFavorite()
    {
        if (SelectedFrame is { } frame) frame.IsFavorite = !frame.IsFavorite;
    }

    /// <summary>Hooks a frame's rating/favourite changes up to saving and filtering.</summary>
    private void Track(FrameItem frame) => frame.MarkChanged += OnFrameMarkChanged;

    private void OnFrameMarkChanged(FrameItem frame)
    {
        ScheduleCatalogSave();
        if (frame == SelectedFrame && frame.IsConverted != _shownConverted)
        {
            RaiseConversionState();
            RequestRender();
            return;
        }
        if (frame == SelectedFrame)
            Status = $"{frame.Name}: {(frame.Rating == 0 ? "inget betyg" : new string('★', frame.Rating))}{(frame.IsFavorite ? "  ·  ♥ favorit" : "")}";
        if (IsFiltered) RefreshFilter();
    }
}
