using System;
using System.IO;
using System.Text.Json;

namespace NegativePro.App.Services;

/// <summary>Per-user app preferences (which catalog to open), stored in the user's application data folder.</summary>
public sealed class AppPreferences
{
    /// <summary>Catalog of the negative workspace.</summary>
    public string? CatalogFolder { get; set; }

    /// <summary>Catalog of the Foto workspace (digital photos).</summary>
    public string? PhotoCatalogFolder { get; set; }

    /// <summary>The workspace shown when the app was closed.</summary>
    public string? Workspace { get; set; }

    public double? ThumbnailHeight { get; set; }

    public int? ScopeIndex { get; set; }

    /// <summary>Panel widths of the Negativ workspace.</summary>
    public PanelLayout? NegativeLayout { get; set; }

    /// <summary>Panel widths of the Foto workspace.</summary>
    public PanelLayout? PhotoLayout { get; set; }

    /// <summary>Id of the reference chart last chosen in the profile dialog.</summary>
    public string? ChartId { get; set; }

    /// <summary>The app's own data folder (preferences, imported chart references).</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NegativePro");

    private static string FilePath => Path.Combine(Folder, "preferences.json");

    public static AppPreferences Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Widths of a workspace's side panels.</summary>
public sealed class PanelLayout
{
    public double? StripWidth { get; set; }
    public double? PanelWidth { get; set; }
}
