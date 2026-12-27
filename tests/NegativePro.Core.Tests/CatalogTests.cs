using NegativePro.Core.IO;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public sealed class CatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "negpro-catalog-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Open_creates_an_empty_catalog()
    {
        var catalog = Catalog.Open(_dir);
        Assert.Empty(catalog.Entries);
        Assert.True(Catalog.Exists(_dir));
    }

    [Fact]
    public void Entries_and_settings_survive_reopening()
    {
        var catalog = Catalog.Open(_dir);
        var image = Path.Combine(_dir, "..", "film", "frame01.tif");   // need not exist: only a reference
        var settings = ConversionSettings.Default with { Exposure = 0.4, Sharpening = 1 };
        var a = catalog.Add(image, settings);
        var b = catalog.Add(Path.Combine(_dir, "frame02.cr3"));
        catalog.SelectedId = b.Id;
        catalog.Save();

        var reopened = Catalog.Open(_dir);
        Assert.Equal(2, reopened.Entries.Count);
        Assert.Equal(Path.GetFullPath(image), reopened.Entries[0].Path);
        Assert.Equal(settings, reopened.Entries[0].Settings);
        Assert.Null(reopened.Entries[1].Settings);
        Assert.Equal(b.Id, reopened.SelectedId);
        Assert.Equal(a.Id, reopened.Find(image)!.Id);
    }

    [Fact]
    public void Rating_and_favourite_are_saved()
    {
        var catalog = Catalog.Open(_dir);
        var e = catalog.Add(Path.Combine(_dir, "a.tif"));
        e.Rating = 4;
        e.IsFavorite = true;
        catalog.Save();
        var back = Catalog.Open(_dir).Entries.Single();
        Assert.Equal((4, true), (back.Rating, back.IsFavorite));
    }

    [Fact]
    public void New_imports_start_as_negatives_and_conversion_is_saved()
    {
        var catalog = Catalog.Open(_dir);
        var e = catalog.Add(Path.Combine(_dir, "a.tif"), ConversionSettings.Default);
        Assert.False(e.IsConverted);
        e.Converted = true;
        catalog.Save();
        Assert.True(Catalog.Open(_dir).Entries.Single().IsConverted);
    }

    [Fact]
    public void Older_catalogs_count_edited_images_as_converted()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "catalog.json"),
            """{ "Version": 1, "Entries": [ { "Path": "C:\\a.tif", "Settings": {} }, { "Path": "C:\\b.tif" } ] }""");
        var entries = Catalog.Open(_dir).Entries;
        Assert.True(entries[0].IsConverted);
        Assert.False(entries[1].IsConverted);
    }
    [Fact]
    public void Adding_the_same_file_twice_keeps_one_entry()
    {
        var catalog = Catalog.Open(_dir);
        var first = catalog.Add(Path.Combine(_dir, "x.tif"));
        var second = catalog.Add(Path.Combine(_dir, ".", "X.TIF"));
        Assert.Same(first, second);
        Assert.Single(catalog.Entries);
    }

    [Fact]
    public void Thumbnail_is_written_and_removed_with_the_entry()
    {
        var catalog = Catalog.Open(_dir);
        var file = Path.Combine(_dir, "photo.tif");
        File.WriteAllText(file, "not really an image");
        var entry = catalog.Add(file);

        var bgra = new byte[40 * 30 * 4];
        for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 200; bgra[i + 1] = 100; bgra[i + 2] = 50; bgra[i + 3] = 255; }
        catalog.SaveThumbnail(entry.Id, bgra, 40, 30);
        var thumb = catalog.ThumbnailPath(entry.Id);
        Assert.True(File.Exists(thumb));
        using (var img = new ImageMagick.MagickImage(thumb))
            Assert.Equal((40u, 30u), (img.Width, img.Height));

        catalog.Remove(entry.Id);
        Assert.Empty(catalog.Entries);
        Assert.False(File.Exists(thumb));
        Assert.True(File.Exists(file));   // the image itself is never touched
    }
}
