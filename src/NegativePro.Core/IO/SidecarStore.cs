using System.Text.Json;
using System.Text.Json.Serialization;
using NegativePro.Core.Processing;

namespace NegativePro.Core.IO;

/// <summary>Stores per-frame settings next to the source file as "&lt;name&gt;.negpro.json".</summary>
public static class SidecarStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string PathFor(string imagePath) => imagePath + ".negpro.json";

    public static ConversionSettings? TryLoad(string imagePath)
    {
        var path = PathFor(imagePath);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ConversionSettings>(File.ReadAllText(path), Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Save(string imagePath, ConversionSettings settings) =>
        File.WriteAllText(PathFor(imagePath), JsonSerializer.Serialize(settings, Options));
}
