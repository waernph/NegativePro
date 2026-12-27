using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.App.Services;

namespace NegativePro.App.ViewModels;

/// <summary>
/// The main window: two workspaces side by side, each with its own catalog and state. Negativ converts film,
/// Foto is for ordinary digital photos. Only the active one is shown; the other keeps its place.
/// </summary>
public partial class ShellViewModel : ViewModelBase
{
    public ShellViewModel() : this(null) { }

    public ShellViewModel(IDialogService? dialogs)
    {
        Negative = new MainViewModel(dialogs, Workspace.Negative);
        Photo = new MainViewModel(dialogs, Workspace.Photo);
        Negative.PropertyChanged += OnWorkspacePropertyChanged;
        Photo.PropertyChanged += OnWorkspacePropertyChanged;
    }

    public MainViewModel Negative { get; }
    public MainViewModel Photo { get; }

    /// <summary>0 = Negativ, 1 = Foto (bound to the workspace tabs).</summary>
    [ObservableProperty] public partial int ActiveIndex { get; set; }

    public MainViewModel Active => ActiveIndex == 1 ? Photo : Negative;
    public Workspace ActiveWorkspace
    {
        get => Active.Workspace;
        set => ActiveIndex = value == Workspace.Photo ? 1 : 0;
    }

    public bool IsNegativeActive => ActiveIndex != 1;
    public bool IsPhotoActive => ActiveIndex == 1;

    public string WindowTitle => Active.WindowTitle;

    partial void OnActiveIndexChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 1);
        if (clamped != value) { ActiveIndex = clamped; return; }
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(ActiveWorkspace));
        OnPropertyChanged(nameof(IsNegativeActive));
        OnPropertyChanged(nameof(IsPhotoActive));
        OnPropertyChanged(nameof(WindowTitle));
        var prefs = AppPreferences.Load();
        prefs.Workspace = ActiveWorkspace.ToString();
        prefs.Save();
    }

    [RelayCommand]
    private void ShowNegative() => ActiveIndex = 0;

    [RelayCommand]
    private void ShowPhoto() => ActiveIndex = 1;

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.WindowTitle) && sender == Active)
            OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>Saves both catalogs (on exit).</summary>
    public void SaveAll()
    {
        Negative.SaveAll();
        Photo.SaveAll();
    }
}
