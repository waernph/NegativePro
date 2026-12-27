using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NegativePro.Core.Processing;

namespace NegativePro.App.Services;

/// <summary>
/// The reference charts to choose from: the built-in ones, plus manufacturers' reference files the user has
/// imported (copied into the app's data folder, so they stay available for every catalog).
/// </summary>
public static class ChartLibrary
{
    private static readonly string[] Extensions = [".txt", ".cgats", ".cie", ".it8", ".ti1", ".ti2", ".ti3"];

    public static string Folder => Path.Combine(AppPreferences.Folder, "charts");

    /// <summary>Built-in charts first, then imported ones by name. Files that can't be read are reported, not fatal.</summary>
    public static (List<ChartDefinition> Charts, List<string> Problems) Load()
    {
        var charts = new List<ChartDefinition>(ChartDefinition.BuiltIn);
        var problems = new List<string>();
        if (!Directory.Exists(Folder)) return (charts, problems);
        var imported = new List<ChartDefinition>();
        foreach (var file in Directory.EnumerateFiles(Folder).Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
        {
            try { imported.Add(Read(file)); }
            catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or UnauthorizedAccessException)
            {
                problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
        charts.AddRange(imported.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase));
        return (charts, problems);
    }

    /// <summary>Checks the file, then copies it into the library. Throws with a readable message if it isn't usable.</summary>
    public static ChartDefinition Import(string path)
    {
        Read(path);   // validate before copying
        Directory.CreateDirectory(Folder);
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!Extensions.Contains(ext)) ext = ".txt";
        var target = Path.Combine(Folder, name + ext);
        for (int n = 2; File.Exists(target) && !SameFile(target, path); n++)
            target = Path.Combine(Folder, $"{name} ({n}){ext}");
        if (!SameFile(target, path)) File.Copy(path, target);
        return Read(target);
    }

    private static ChartDefinition Read(string file) =>
        ChartDefinition.FromCgats(File.ReadAllText(file), "file:" + Path.GetFileName(file), Path.GetFileNameWithoutExtension(file));

    private static bool SameFile(string a, string b) =>
        File.Exists(a) && File.Exists(b) && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
}
