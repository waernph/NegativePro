using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NegativePro.App.ViewModels;

namespace NegativePro.App.Views;

public partial class ProfileManagerWindow : Window
{
    public ProfileManagerWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ProfileManagerViewModel vm) vm.PickReferenceFile = PickReferenceFileAsync;
        };
    }

    private async Task<string?> PickReferenceFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Välj kartans referensfil",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Referensdata (CGATS)") { Patterns = ["*.txt", "*.cgats", "*.cie", "*.it8", "*.ti1", "*.ti2", "*.ti3"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}