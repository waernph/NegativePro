using System.Text.Json;
using System.Text.Json.Serialization;
using ImageMagick;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.IO;

/// <summary>One imported image: a reference to the file (never a copy) and its settings.</summary>
public sealed class CatalogEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Absolute path to the original file, wherever it lives.</summary>
    public required string Path { get; set; }

    public DateTimeOffset Added { get; init; } = DateTimeOffset.Now;

    /// <summary>The user's settings; null while the frame is untouched.</summary>
    public ConversionSettings? Settings { get; set; }

    /// <summary>0 = no rating, otherwise 1–5 stars.</summary>
    public int Rating { get; set; }

    public bool IsFavorite { get; set; }

    /// <summary>Where a photographed colour chart is in the (oriented) image, for film calibration.</summary>
    public NormalizedRect? ChartArea { get; set; }

    /// <summary>Which reference chart <see cref="ChartArea"/> marks; null = the ColorChecker Classic.</summary>
    public string? ChartId { get; set; }

    /// <summary>False = still shown as the negative (imported, not yet converted). Null in catalogs from before
    /// this existed: then an image with settings counts as converted.</summary>
    public bool? Converted { get; set; }

    [JsonIgnore]
    public bool IsConverted => Converted ?? Settings is not null;
}

/// <summary>
/// A catalog folder: <c>catalog.json</c> (imported files and their settings) and <c>thumbs/</c> (small JPEG previews).
/// The images themselves stay where they are. Not thread-safe except for the thumbnail methods.
/// </summary>
public sealed class Catalog
{
    public const string FileName = "catalog.json";
    private const string ThumbFolderName = "thumbs";
    private const int ThumbnailQuality = 85;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly List<CatalogEntry> _entries;

    private Catalog(string folder, CatalogData data)
    {
        Folder = folder;
        _entries = data.Entries ?? [];
        SelectedId = data.SelectedId;
    }

    /// <summary>Default location: a "NegativePro" folder in the user's Pictures folder.</summary>
    public static string DefaultFolder => System.IO.Path.Combine(PicturesFolder, "NegativePro");

    /// <summary>Default catalog of the Foto workspace (ordinary digital photos), next to the negatives' catalog.</summary>
    public static string DefaultPhotoFolder => System.IO.Path.Combine(PicturesFolder, "NegativePro Foto");

    private static string PicturesFolder
    {
        get
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            return string.IsNullOrEmpty(pictures)
                ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures")
                : pictures;
        }
    }

    public string Folder { get; }
    public string Name => System.IO.Path.GetFileName(Folder.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
    public string FilePath => System.IO.Path.Combine(Folder, FileName);
    public IReadOnlyList<CatalogEntry> Entries => _entries;

    /// <summary>The frame that was selected when the catalog was last saved.</summary>
    public Guid? SelectedId { get; set; }

    public static bool Exists(string folder) => File.Exists(System.IO.Path.Combine(folder, FileName));

    /// <summary>Opens the catalog in <paramref name="folder"/>, creating an empty one if there is none.</summary>
    public static Catalog Open(string folder)
    {
        folder = System.IO.Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var file = System.IO.Path.Combine(folder, FileName);
        CatalogData data = new();
        if (File.Exists(file))
        {
            data = JsonSerializer.Deserialize<CatalogData>(File.ReadAllText(file), Json)
                   ?? throw new InvalidDataException($"{file} är tom eller skadad.");
        }
        var catalog = new Catalog(folder, data);
        if (!File.Exists(file)) catalog.Save();
        return catalog;
    }

    public CatalogEntry? Find(string path) =>
        _entries.FirstOrDefault(e => string.Equals(e.Path, System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    public CatalogEntry? Find(Guid id) => _entries.FirstOrDefault(e => e.Id == id);

    /// <summary>Adds a file (or returns the existing entry for it).</summary>
    public CatalogEntry Add(string path, ConversionSettings? settings = null)
    {
        path = System.IO.Path.GetFullPath(path);
        if (Find(path) is { } existing) return existing;
        var entry = new CatalogEntry { Path = path, Settings = settings, Converted = false };
        _entries.Add(entry);
        return entry;
    }

    /// <summary>Removes the reference and its thumbnail. The image file itself is never touched.</summary>
    public void Remove(Guid id)
    {
        _entries.RemoveAll(e => e.Id == id);
        if (SelectedId == id) SelectedId = null;
        try { File.Delete(ThumbnailPath(id)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Writes catalog.json atomically (a crash never leaves a half-written catalog).</summary>
    public void Save()
    {
        var data = new CatalogData { Version = 1, SelectedId = SelectedId, Entries = _entries };
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public string ThumbnailPath(Guid id) => System.IO.Path.Combine(Folder, ThumbFolderName, $"{id:N}.jpg");

    /// <summary>Saves a BGRA8888 buffer as the entry's thumbnail JPEG. Safe to call from any thread.</summary>
    public void SaveThumbnail(Guid id, byte[] bgra, int width, int height)
    {
        var path = ThumbnailPath(id);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        using var image = new MagickImage();
        image.ReadPixels(bgra, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.BGRA));
        image.Alpha(AlphaAction.Off);
        image.Quality = ThumbnailQuality;
        var tmp = path + ".tmp";
        image.Write(tmp, MagickFormat.Jpeg);
        File.Move(tmp, path, overwrite: true);
    }

    private sealed class CatalogData
    {
        public int Version { get; set; } = 1;
        public Guid? SelectedId { get; set; }
        public List<CatalogEntry>? Entries { get; set; }
    }
}
