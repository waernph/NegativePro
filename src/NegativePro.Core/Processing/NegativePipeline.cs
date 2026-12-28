using NegativePro.Core.Imaging;
using NegativePro.Core.IO;

namespace NegativePro.Core.Processing;

public sealed record ExportJob(string SourcePath, ConversionSettings Settings);

public sealed record ExportProgress(int Completed, int Total, string CurrentFile);

/// <summary>End-to-end processing of files: decode → orient → analyse → render → save.</summary>
public static class NegativePipeline
{
    /// <summary>Long edge of the image used for analysis. Using the same size for preview and export keeps them identical.</summary>
    public const int AnalysisSize = 2000;

    /// <summary>Applies the input-encoding override and the rotation/flip to a decoded image.</summary>
    public static RgbImage16 PrepareSource(RgbImage16 decoded, ConversionSettings settings)
    {
        // Bt709 means the file came through LibRaw, whose output curve is known; never override it.
        var image = settings.Input == InputEncoding.Auto || decoded.Transfer == TransferFunction.Bt709
            ? decoded
            : decoded.WithTransfer(settings.Input == InputEncoding.Linear ? TransferFunction.Linear : TransferFunction.Srgb);
        return image.Orient(settings.Rotation + (settings.AutoRotate ? image.SourceRotation : 0), settings.FlipHorizontal);
    }

    public static string Convert(string sourcePath, ConversionSettings settings, string outputDirectory,
        ExportFormat format, CancellationToken cancellationToken = default)
    {
        var decoded = ImageLoader.Load(sourcePath, settings.Kind, cancellationToken);
        var oriented = PrepareSource(decoded, settings);
        cancellationToken.ThrowIfCancellationRequested();

        var levels = NegativeConverter.Analyze(oriented.Downscale(AnalysisSize), settings);
        var rendered = NegativeConverter.Render16(oriented, levels, settings);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(outputDirectory);
        var outPath = UniquePath(Path.Combine(outputDirectory,
            Path.GetFileNameWithoutExtension(sourcePath) + ImageExporter.Extension(format)));
        ImageExporter.Save(rendered, outPath, format);
        return outPath;
    }

    /// <param name="written">Gets each saved file as it is done, so they are known even if the export is cancelled or fails.</param>
    public static async Task<IReadOnlyList<string>> ConvertManyAsync(IReadOnlyList<ExportJob> jobs, string outputDirectory,
        ExportFormat format, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default,
        ICollection<string>? written = null)
    {
        var results = new List<string>(jobs.Count);
        for (int i = 0; i < jobs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = jobs[i];
            progress?.Report(new ExportProgress(i, jobs.Count, Path.GetFileName(job.SourcePath)));
            // One file at a time: each 20 MP frame already uses all cores and ~0.5 GB of memory.
            results.Add(await Task.Run(() => Convert(job.SourcePath, job.Settings, outputDirectory, format, cancellationToken), cancellationToken));
            written?.Add(results[^1]);
        }
        progress?.Report(new ExportProgress(jobs.Count, jobs.Count, ""));
        return results;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
