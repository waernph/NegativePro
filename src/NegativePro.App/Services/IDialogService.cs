using System.Collections.Generic;
using System.Threading.Tasks;

namespace NegativePro.App.Services;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickImageFilesAsync(string title);
    Task<string?> PickFolderAsync(string title, string? suggestedStart = null);
    Task ShowProfileManagerAsync(NegativePro.App.ViewModels.ProfileManagerViewModel viewModel);
}
