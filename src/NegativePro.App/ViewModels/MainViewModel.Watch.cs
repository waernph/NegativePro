using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.IO;

namespace NegativePro.App.ViewModels;

/// <summary>Watched folders: new images in them are added to the catalog by themselves, or with Uppdatera (F5).</summary>
public partial class MainViewModel
{
    private readonly FolderMonitor _monitor = new();
    private bool _scanRunning, _scanPending, _scanManual;

    /// <summary>Time a new file must stay unchanged before it is imported (it may still be copied from a card).</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);

    /// <summary>Give up on files that never settle; the next change or Uppdatera tries again.</summary>
    private const int MaxSettleRounds = 60;

    public ObservableCollection<string> WatchedFolders { get; } = [];
    public bool HasWatchedFolders => WatchedFolders.Count > 0;
    public string WatchSummary => WatchedFolders.Count == 1 ? "Bevakar 1 mapp" : $"Bevakar {WatchedFolders.Count} mappar";

    private void ShowWatchedFolders()
    {
        WatchedFolders.Clear();
        foreach (var folder in _catalog?.WatchedFolders ?? []) WatchedFolders.Add(folder);
        _monitor.SetFolders(WatchedFolders);
        OnPropertyChanged(nameof(HasWatchedFolders));
        OnPropertyChanged(nameof(WatchSummary));
    }

    /// <summary>Imports the images in a folder and keeps watching it for new ones.</summary>
    public void WatchFolder(string folder)
    {
        if (_catalog is null) return;
        if (_catalog.Watch(folder))
        {
            ShowWatchedFolders();
            SaveCatalogNow();
            // What is there already is shown at once; files still being written follow from the scan.
            var ready = FolderMonitor.Scan([folder]).Where(f => f.Length > 0 && DateTime.UtcNow - f.Modified > TimeSpan.FromSeconds(5));
            var added = AddToCatalog(_catalog.NotImported(ready));
            if (added.Count > 0) ShowImported(added);
            Status = $"{added.Count} bild(er) importerade. Mappen {Path.GetFileName(folder.TrimEnd('/', '\\'))} bevakas: nya bilder läggs till automatiskt.";
            _ = ScanWatchedFoldersAsync(manual: false);
        }
        else _ = ScanWatchedFoldersAsync(manual: true);
    }

    /// <summary>Stops watching; the images already imported stay in the catalog.</summary>
    [RelayCommand]
    private void UnwatchFolder(string? folder)
    {
        if (folder is null || _catalog is null) return;
        _catalog.Unwatch(folder);
        ShowWatchedFolders();
        SaveCatalogNow();
        Status = $"{folder} bevakas inte längre. Bilderna ligger kvar i katalogen.";
    }

    [RelayCommand]
    private void RefreshFolders()
    {
        if (!HasWatchedFolders)
        {
            Status = "Inga mappar bevakas. Välj Öppna mapp för att importera och bevaka en.";
            return;
        }
        _monitor.SetFolders(WatchedFolders);   // a drive may have been connected again
        _ = ScanWatchedFoldersAsync(manual: true);
    }

    private void OnWatchedFolderChanged() => Dispatcher.UIThread.Post(() => _ = ScanWatchedFoldersAsync(manual: false));

    /// <summary>Imports new files once they are complete. Runs one at a time; changes meanwhile cause another round.
    /// <paramref name="manual"/>: report the result even when there is nothing new.</summary>
    private async Task ScanWatchedFoldersAsync(bool manual)
    {
        _scanPending = true;
        _scanManual |= manual;
        if (_scanRunning) return;
        _scanRunning = true;
        try
        {
            int added = 0, rounds = 0;
            while (_scanPending && _catalog is { } catalog)
            {
                _scanPending = false;
                // Our own exports are marked as such when the export ends.
                while (IsExporting) await Task.Delay(300);
                var folders = catalog.WatchedFolders.ToList();
                var before = await Task.Run(() => FolderMonitor.Scan(folders));
                if (_catalog != catalog) { _scanPending = true; continue; }
                await RecheckMissingAsync(before);

                var candidates = catalog.NotImported(before);
                if (candidates.Count > 0)
                {
                    await Task.Delay(SettleTime);
                    var now = await Task.Run(() => FolderMonitor.Settled(before, FolderMonitor.Scan(folders)));
                    if (_catalog != catalog || IsExporting) { _scanPending = true; continue; }
                    var settled = catalog.NotImported(now);
                    // Only what is still watched: a folder may have been dropped while waiting.
                    var frames = AddToCatalog(settled.Where(p => catalog.IsWatched(p)));
                    if (frames.Count > 0)
                    {
                        added += frames.Count;
                        // Unlike an import by hand this leaves the selection and the filter alone.
                        RefreshFilter();
                        ScheduleCatalogSave();
                        StartThumbnailWorker();
                        Status = $"{added} ny(a) bild(er) från bevakade mappar{(IsFiltered ? " (filtret kan dölja dem)" : "")}.";
                    }
                    if (settled.Count < candidates.Count && ++rounds < MaxSettleRounds) _scanPending = true;
                }

                if (_scanPending || !_scanManual) continue;
                _scanManual = false;
                var missing = folders.Where(f => !Directory.Exists(f)).ToList();
                if (missing.Count > 0) Status = $"Mappen hittas inte: {string.Join(", ", missing)} (flyttad eller på en frånkopplad disk).";
                else if (added == 0) Status = "Inga nya bilder i de bevakade mapparna.";
            }
        }
        catch (Exception ex)
        {
            Status = $"Kunde inte läsa de bevakade mapparna: {ex.Message}";
        }
        finally
        {
            _scanRunning = false;
        }
    }

    /// <summary>Clears "Filen saknas" for files that are back.</summary>
    private async Task RecheckMissingAsync(IReadOnlyList<FoundFile> found)
    {
        var missing = Frames.Where(f => f.IsMissing).ToList();
        if (missing.Count == 0) return;
        var there = found.Select(f => f.Path).ToHashSet();
        var back = await Task.Run(() => missing.Where(f => there.Contains(f.Path) || File.Exists(f.Path)).ToList());
        foreach (var frame in back)
        {
            frame.IsMissing = false;
            frame.ThumbnailFailed = false;
        }
        if (back.Count > 0) StartThumbnailWorker();
    }
}
