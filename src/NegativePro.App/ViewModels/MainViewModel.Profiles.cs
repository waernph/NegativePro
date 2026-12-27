using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>
/// Film profiles in the main window: choose one (or none) for the frame, or for all frames shown.
/// Profiles are made and removed in the profile manager dialog.
/// </summary>
public partial class MainViewModel
{
    public const string NoProfile = "Ingen profil";

    private FilmProfileStore? _profiles;

    /// <summary>"Ingen profil" followed by the profile names.</summary>
    public ObservableCollection<string> ProfileChoices { get; } = [NoProfile];

    /// <summary>The selected frame's profile (or <see cref="NoProfile"/>); choosing applies it.</summary>
    [ObservableProperty]
    public partial string? SelectedProfileChoice { get; set; } = NoProfile;

    internal FilmProfileStore? ProfileStore => _profiles;

    private void OpenProfiles(string folder)
    {
        try { _profiles = FilmProfileStore.Open(folder); }
        catch (Exception ex)
        {
            _profiles = null;
            Status = $"Kunde inte läsa filmprofilerna: {ex.Message}";
        }
        RefreshProfileNames();
    }

    /// <summary>Rebuilds the menu after profiles were added or removed (keeps the current choice when it still exists).</summary>
    internal void RefreshProfileNames()
    {
        _suppressSettingSync = true;
        try
        {
            ProfileChoices.Clear();
            ProfileChoices.Add(NoProfile);
            foreach (var p in _profiles?.Profiles ?? []) ProfileChoices.Add(p.Name);
            SelectedProfileChoice = ChoiceFor(SelectedFrame?.Settings);
        }
        finally { _suppressSettingSync = false; }
    }

    private string ChoiceFor(ConversionSettings? settings) =>
        settings?.Profile is { } name && _profiles?.Find(name) is { } p ? p.Name : NoProfile;

    /// <summary>The settings with the profile applied; <c>null</c> = no profile (the look goes back to neutral).</summary>
    private static ConversionSettings WithProfile(ConversionSettings settings, FilmProfile? profile) =>
        profile?.ApplyTo(settings) ?? new FilmProfile { Name = "" }.ApplyTo(settings) with { Profile = null, Calibration = null };

    partial void OnSelectedProfileChoiceChanged(string? value)
    {
        if (_suppressSettingSync || SelectedFrame is null || value is null) return;
        var profile = value == NoProfile ? null : _profiles?.Find(value);
        if (profile is null && value != NoProfile) return;
        if (profile is null && SelectedFrame.Settings.Profile is null && SelectedFrame.Settings.Calibration is null) return;
        SetSettings(WithProfile(SelectedFrame.Settings, profile));
        Status = profile is null
            ? $"Ingen filmprofil på {SelectedFrame.Name}: ton, färg och kurvor är tillbaka på standard."
            : $"Filmprofilen {profile.Name} används på {SelectedFrame.Name}.";
    }

    /// <summary>Applies the chosen profile (or none) to every frame shown in the film strip.</summary>
    [RelayCommand]
    private void ApplyProfileToAll()
    {
        var choice = SelectedProfileChoice ?? NoProfile;
        var profile = choice == NoProfile ? null : _profiles?.Find(choice);
        if (profile is null && choice != NoProfile) return;
        foreach (var f in VisibleFrames)
        {
            f.Settings = WithProfile(f.Settings, profile);
            f.IsEdited = true;
            if (f != SelectedFrame && f.IsConverted)
            {
                f.Thumbnail = null;      // re-rendered by the thumbnail worker
                f.ThumbnailFailed = false;
            }
        }
        if (SelectedFrame is not null) SetSettings(SelectedFrame.Settings);
        StartThumbnailWorker();
        ScheduleCatalogSave();
        var what = profile is null ? "Ingen filmprofil" : $"Filmprofilen {profile.Name}";
        Status = $"{what} på {VisibleFrames.Count} bild(er){(IsFiltered ? " (de som visas)" : "")}.";
    }

    [RelayCommand]
    private async Task OpenProfileManager()
    {
        if (_dialogs is null || _profiles is null || IsPhotoWorkspace) return;
        await _dialogs.ShowProfileManagerAsync(new ProfileManagerViewModel(this));
        RefreshProfileNames();
    }

    // --- Used by the profile manager ---

    internal ConversionSettings? SelectedFrameSettings => SelectedFrame?.Settings;
    internal string? SelectedFrameName => SelectedFrame?.Name;
    internal IReadOnlyList<FrameItem> AllFrames => Frames;
    internal void MarkCatalogChanged() => ScheduleCatalogSave();

    /// <summary>The selected frame now carries the profile it was saved from.</summary>
    internal void TagSelectedFrame(string profileName)
    {
        if (SelectedFrame is null) return;
        SelectedFrame.Settings = SelectedFrame.Settings with { Profile = profileName };
        SelectedFrame.IsEdited = true;
        ScheduleCatalogSave();
    }
}
