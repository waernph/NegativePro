using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NegativePro.App.Services;
using NegativePro.App.ViewModels;
using NegativePro.Core.IO;

namespace NegativePro.App.Views;

public partial class MainWindow : Window, IDialogService
{
    private static readonly IEnumerable<string> Extensions =
        ImageLoader.RawExtensions.Concat(ImageLoader.RasterExtensions).Order();

    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, _) => (DataContext as ShellViewModel)?.SaveAll();
        // Tunnel so zoom shortcuts work even when a slider or list has focus.
        AddHandler(KeyDownEvent, OnZoomKeys, RoutingStrategies.Tunnel);
    }

    private WorkspaceView ActiveView => (DataContext as ShellViewModel)?.IsPhotoActive == true ? PhotoView : NegativeView;

    private void OnZoomKeys(object? sender, KeyEventArgs e)
    {
        // Ctrl+Alt+1/2 switch workspace (window key bindings); only plain Ctrl is zoom.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        var view = ActiveView;
        switch (e.Key)
        {
            case Key.D0 or Key.NumPad0: view.ZoomToFit(); break;
            case Key.D1 or Key.NumPad1: view.ZoomToActualPixels(); break;
            case Key.OemPlus or Key.Add: view.ZoomBy(1.25); break;
            case Key.OemMinus or Key.Subtract: view.ZoomBy(1 / 1.25); break;
            default: return;
        }
        e.Handled = true;
    }

    public async Task<IReadOnlyList<string>> PickImageFilesAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("RAW och bilder")
                {
                    // Both cases: pattern matching is case-sensitive on Linux (and in some macOS pickers).
                    Patterns = Extensions.SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() }).ToList(),
                },
                FilePickerFileTypes.All,
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public Task ShowProfileManagerAsync(ProfileManagerViewModel viewModel) =>
        new ProfileManagerWindow { DataContext = viewModel }.ShowDialog(this);

    public async Task<string?> PickFolderAsync(string title, string? suggestedStart = null)
    {
        IStorageFolder? start = suggestedStart is null ? null : await StorageProvider.TryGetFolderFromPathAsync(suggestedStart);
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
