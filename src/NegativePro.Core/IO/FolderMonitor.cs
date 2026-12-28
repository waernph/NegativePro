namespace NegativePro.Core.IO;

/// <summary>An image file in a watched folder. Two equal values a moment apart mean it is not being written to.</summary>
public sealed record FoundFile(string Path, long Length, DateTime Modified);

/// <summary>
/// Notices changes in a set of folders (not their subfolders). Only a hint that it is time to <see cref="Scan"/>:
/// file systems may drop or never send notifications (e.g. network drives).
/// </summary>
public sealed class FolderMonitor : IDisposable
{
    private readonly Dictionary<string, FileSystemWatcher> _watchers = [];

    /// <summary>Raised on a worker thread, often several times for one file.</summary>
    public event Action? Changed;

    /// <summary>Watches exactly these folders. Call again to pick up a folder that was missing (disconnected drive).</summary>
    public void SetFolders(IEnumerable<string> folders)
    {
        var wanted = folders.Where(Directory.Exists).ToHashSet();
        foreach (var gone in _watchers.Keys.Where(f => !wanted.Contains(f)).ToList()) Drop(gone);
        foreach (var folder in wanted)
        {
            // A watcher that failed (its folder was removed and came back) has switched itself off.
            if (_watchers.TryGetValue(folder, out var old))
            {
                if (old.EnableRaisingEvents) continue;
                Drop(folder);
            }
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
                watcher.Created += OnChange;
                watcher.Changed += OnChange;
                watcher.Renamed += OnChange;
                watcher.Error += (sender, _) =>
                {
                    // Lost events are made up for by a scan; a lost folder needs a new watcher.
                    if (!Directory.Exists(folder)) ((FileSystemWatcher)sender).EnableRaisingEvents = false;
                    Changed?.Invoke();
                };
                watcher.EnableRaisingEvents = true;
                _watchers[folder] = watcher;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // Cannot be watched (e.g. too many watchers): scanning on demand still works.
                watcher?.Dispose();
            }
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (e.Name is { } name && IsImage(name)) Changed?.Invoke();
    }

    private void Drop(string folder)
    {
        _watchers[folder].Dispose();
        _watchers.Remove(folder);
    }

    public void Dispose()
    {
        foreach (var folder in _watchers.Keys.ToList()) Drop(folder);
    }

    /// <summary>Supported image files directly in the folders, by name. Folders that cannot be read are skipped.</summary>
    public static IReadOnlyList<FoundFile> Scan(IEnumerable<string> folders)
    {
        var found = new List<FoundFile>();
        foreach (var folder in folders)
        {
            try
            {
                found.AddRange(new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => IsImage(f.Name))
                    .Select(f => new FoundFile(f.FullName, f.Length, f.LastWriteTimeUtc))
                    .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>The files of <paramref name="now"/> that are complete: unchanged since <paramref name="before"/>, not
    /// empty and not locked by the program writing them.</summary>
    public static IReadOnlyList<FoundFile> Settled(IEnumerable<FoundFile> before, IEnumerable<FoundFile> now)
    {
        var earlier = before.ToHashSet();
        return now.Where(f => f.Length > 0 && earlier.Contains(f) && CanRead(f.Path)).ToList();
    }

    private static bool CanRead(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Dot files are hidden: temporary files, and the "._name" companions macOS writes to memory cards.
    private static bool IsImage(string name) => !name.StartsWith('.') && ImageLoader.IsSupported(name);
}
