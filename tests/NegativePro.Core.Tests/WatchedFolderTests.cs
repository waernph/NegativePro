using NegativePro.Core.IO;

namespace NegativePro.Core.Tests;

public sealed class WatchedFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negpro-watch-" + Guid.NewGuid().ToString("N"));
    private readonly string _photos;

    public WatchedFolderTests() => Directory.CreateDirectory(_photos = Path.Combine(_dir, "photos"));

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string content = "x")
    {
        var path = Path.Combine(_photos, name);
        File.WriteAllText(path, content);
        return path;
    }

    private Catalog Open() => Catalog.Open(Path.Combine(_dir, "catalog"));

    private IReadOnlyList<string> New(Catalog c) => c.NotImported(FolderMonitor.Scan(c.WatchedFolders));

    [Fact]
    public void Scan_finds_supported_visible_files_in_the_folder_itself()
    {
        var b = Write("b.JPG");
        var a = Write("a.cr3");
        Write("notes.txt");
        Write("._a.cr3");
        Directory.CreateDirectory(Path.Combine(_photos, "sub"));
        Write(Path.Combine("sub", "c.jpg"));
        Assert.Equal([a, b], FolderMonitor.Scan([_photos, Path.Combine(_dir, "missing")]).Select(f => f.Path));
    }

    [Fact]
    public void Watched_folders_are_saved_and_only_new_files_are_reported()
    {
        var catalog = Open();
        catalog.Add(Write("a.jpg"));
        Assert.True(catalog.Watch(_photos + Path.DirectorySeparatorChar));
        Assert.False(catalog.Watch(_photos));
        catalog.Save();

        var b = Write("b.jpg");
        Assert.Equal([b], New(Open()));
    }

    [Fact]
    public void Removed_and_exported_files_do_not_come_back()
    {
        var catalog = Open();
        catalog.Watch(_photos);
        var a = Write("a.jpg");
        catalog.Remove(catalog.Add(a).Id);
        catalog.Ignore(Write("a_2.tif"));
        Assert.Empty(New(catalog));
        catalog.Save();
        catalog = Open();
        Assert.Empty(New(catalog));

        // Importing by hand still works, and removing the watch forgets the rest.
        catalog.Add(a);
        Assert.Contains(catalog.Entries, e => e.Path == a);
        catalog.Unwatch(_photos);
        Assert.Empty(catalog.WatchedFolders);
        catalog.Watch(_photos);
        Assert.Single(New(catalog));
    }

    [Fact]
    public void Files_still_being_written_are_not_settled()
    {
        var done = Write("done.jpg");
        var growing = Write("growing.jpg");
        Write("empty.jpg", "");
        var before = FolderMonitor.Scan([_photos]);
        File.AppendAllText(growing, "more");
        Write("later.jpg");
        Assert.Equal([done], FolderMonitor.Settled(before, FolderMonitor.Scan([_photos])).Select(f => f.Path));
    }

    [Fact]
    public void Monitor_notices_new_images_and_renames_but_not_other_files()
    {
        using var monitor = new FolderMonitor();
        using var changed = new AutoResetEvent(false);
        monitor.Changed += () => changed.Set();
        monitor.SetFolders([_photos, Path.Combine(_dir, "missing")]);

        var temp = Write("a.part");
        Assert.False(changed.WaitOne(300));
        File.Move(temp, Path.Combine(_photos, "a.jpg"));
        Assert.True(changed.WaitOne(5000));

        monitor.SetFolders([]);
        Thread.Sleep(100);
        changed.Reset();
        Write("b.jpg");
        Assert.False(changed.WaitOne(300));
    }
}
