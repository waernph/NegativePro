using System.Globalization;
using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>
/// A photographed reference chart: its grid of patches and their true colours. Built in (ColorChecker Classic,
/// Kodak Q-13/Q-14) or read from the manufacturer's reference file (CGATS text, as shipped with most charts).
/// </summary>
public sealed class ChartDefinition
{
    /// <summary>Below this many coloured (non-grey) patches the chart only calibrates the tone curves.</summary>
    private const int MinColourPatches = 6;

    public ChartDefinition(string id, string name, string description, int columns, int rows, double[][] referenceLinear)
    {
        if (columns * rows != referenceLinear.Length)
            throw new ArgumentException($"{columns}×{rows} rutor men {referenceLinear.Length} referensvärden.");
        Id = id;
        Name = name;
        Description = description;
        Columns = columns;
        Rows = rows;
        ReferenceLinear = referenceLinear;

        // Neutral patches (low chroma), lightest first.
        Greys = Enumerable.Range(0, referenceLinear.Length)
            .Select(i => (Index: i, Lab: ColorScience.LinearSrgbToLab(referenceLinear[i])))
            .Where(p => Math.Sqrt(p.Lab.A * p.Lab.A + p.Lab.B * p.Lab.B) < 4 && p.Lab.L > 1)
            .OrderByDescending(p => p.Lab.L)
            .Select(p => p.Index)
            .ToArray();
        if (Greys.Length < 3)
            throw new ArgumentException("Kartan behöver minst tre neutrala grårutor för att kurvorna ska kunna mätas.");
        IsGreyOnly = referenceLinear.Length - Greys.Length < MinColourPatches;
    }

    /// <summary>Stable identifier: "builtin:…" or the imported file name.</summary>
    public string Id { get; }
    public string Name { get; }
    public string Description { get; }

    /// <summary>Patches across and down, with the chart in its reading orientation (as in the reference data).</summary>
    public int Columns { get; }
    public int Rows { get; }
    public int PatchCount => Columns * Rows;

    /// <summary>Linear sRGB (D65) reference of each patch, row by row.</summary>
    public double[][] ReferenceLinear { get; }

    /// <summary>Neutral patches, white → black.</summary>
    public int[] Greys { get; }

    /// <summary>Only greys (a step wedge): calibrates tone curves, not colour.</summary>
    public bool IsGreyOnly { get; }

    public override string ToString() => Name;

    #region Built-in charts

    public static ChartDefinition ColorCheckerClassic { get; } = new(
        "builtin:colorchecker-classic",
        "Calibrite/X-Rite ColorChecker Classic (24)",
        "24 rutor, 6 × 4. Gäller även ColorChecker Passport, Mini och Nano (samma rutor).",
        6, 4,
        [.. new (byte R, byte G, byte B)[]
        {
            (115, 82, 68), (194, 150, 130), (98, 122, 157), (87, 108, 67), (133, 128, 177), (103, 189, 170),
            (214, 126, 44), (80, 91, 166), (193, 90, 99), (94, 60, 108), (157, 188, 64), (224, 163, 46),
            (56, 61, 150), (70, 148, 73), (175, 54, 60), (231, 199, 31), (187, 86, 149), (8, 133, 161),
            (243, 243, 242), (200, 200, 200), (160, 160, 160), (122, 122, 121), (85, 85, 85), (52, 52, 52),
        }.Select(p => new[] { Srgb8(p.R), Srgb8(p.G), Srgb8(p.B) })]);

    /// <summary>Kodak Q-13 (and the longer Q-14): 20 grey steps, nominal density 0.05 + 0.10 per step.</summary>
    public static ChartDefinition KodakGreyScale { get; } = new(
        "builtin:kodak-q13",
        "Kodak Q-13 / Q-14 gråskala (20 steg)",
        "20 grå steg i en rad (densitet 0,05–1,95). Bara grått: kalibrerar kurvorna, inte färgerna.",
        20, 1,
        [.. Enumerable.Range(0, 20).Select(i => { double y = Math.Pow(10, -(0.05 + 0.10 * i)); return new[] { y, y, y }; })]);

    public static IReadOnlyList<ChartDefinition> BuiltIn { get; } = [ColorCheckerClassic, KodakGreyScale];

    private static double Srgb8(byte v) => ColorMath.ToLinear(v / 255.0, TransferFunction.Srgb);

    #endregion

    #region Reference files (CGATS)

    /// <summary>
    /// Reads a CGATS reference file (e.g. CGATS.17 / IT8 text from Calibrite, X-Rite or Datacolor) with Lab,
    /// XYZ or RGB values per patch. The grid comes from the sample ids (A1 … D6: letters and numbers), from
    /// LGOROWLENGTH, or from the number of patches.
    /// </summary>
    public static ChartDefinition FromCgats(string text, string id, string fallbackName)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        string? Keyword(string key) => lines.FirstOrDefault(l => l.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase) || l.StartsWith(key + "\t", StringComparison.OrdinalIgnoreCase)) is { } l
            ? l[key.Length..].Trim().Trim('"') : null;

        int fmtStart = lines.FindIndex(l => l.Equals("BEGIN_DATA_FORMAT", StringComparison.OrdinalIgnoreCase));
        int fmtEnd = lines.FindIndex(l => l.Equals("END_DATA_FORMAT", StringComparison.OrdinalIgnoreCase));
        int dataStart = lines.FindIndex(l => l.Equals("BEGIN_DATA", StringComparison.OrdinalIgnoreCase));
        int dataEnd = lines.FindIndex(l => l.Equals("END_DATA", StringComparison.OrdinalIgnoreCase));
        if (fmtStart < 0 || fmtEnd < fmtStart || dataStart < 0 || dataEnd < dataStart)
            throw new FormatException("Filen ser inte ut som en CGATS-referensfil (BEGIN_DATA_FORMAT / BEGIN_DATA saknas).");

        var fields = string.Join(' ', lines.Skip(fmtStart + 1).Take(fmtEnd - fmtStart - 1))
            .Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(f => f.ToUpperInvariant()).ToList();
        int Field(params string[] names) => names.Select(n => fields.IndexOf(n)).FirstOrDefault(i => i >= 0, -1);
        int idField = Field("SAMPLE_ID", "SAMPLE_NAME", "SAMPLE_LOC");
        int[] lab = [Field("LAB_L"), Field("LAB_A"), Field("LAB_B")];
        int[] xyz = [Field("XYZ_X"), Field("XYZ_Y"), Field("XYZ_Z")];
        int[] rgb = [Field("RGB_R"), Field("RGB_G"), Field("RGB_B")];
        bool useLab = lab.All(i => i >= 0), useXyz = !useLab && xyz.All(i => i >= 0), useRgb = !useLab && !useXyz && rgb.All(i => i >= 0);
        if (!useLab && !useXyz && !useRgb)
            throw new FormatException("Filen saknar referensvärden (LAB_L/LAB_A/LAB_B, XYZ_X/Y/Z eller RGB_R/G/B).");

        var rows = new List<(string Id, double[] Values)>();
        foreach (var line in lines.Skip(dataStart + 1).Take(dataEnd - dataStart - 1))
        {
            var parts = SplitRow(line);
            if (parts.Count < fields.Count) continue;
            double V(int i) => double.Parse(parts[i].Replace(',', '.'), CultureInfo.InvariantCulture);
            var sid = idField >= 0 ? parts[idField].Trim('"') : (rows.Count + 1).ToString(CultureInfo.InvariantCulture);
            rows.Add((sid, useLab ? [V(lab[0]), V(lab[1]), V(lab[2])] : useXyz ? [V(xyz[0]), V(xyz[1]), V(xyz[2])] : [V(rgb[0]), V(rgb[1]), V(rgb[2])]));
        }
        if (rows.Count < 3) throw new FormatException("Filen innehåller för få rutor.");

        double rgbScale = useRgb && rows.Max(r => r.Values.Max()) > 1.5 ? 255 : 1;
        double xyzScale = useXyz && rows.Max(r => r.Values[1]) > 1.5 ? 100 : 1;
        double[] ToLinear(double[] v) =>
            useLab ? ColorScience.LabD50ToLinearSrgb(v[0], v[1], v[2])
            : useXyz ? ColorScience.XyzD50ToLinearSrgb(v[0] / xyzScale, v[1] / xyzScale, v[2] / xyzScale)
            : [Srgb(v[0] / rgbScale), Srgb(v[1] / rgbScale), Srgb(v[2] / rgbScale)];

        var (columns, gridRows, order) = Layout(rows.Select(r => r.Id).ToList(), Keyword("LGOROWLENGTH"));
        var reference = new double[columns * gridRows][];
        for (int i = 0; i < rows.Count; i++) reference[order[i]] = ToLinear(rows[i].Values);
        if (reference.Any(r => r is null)) throw new FormatException("Rutornas id:n ger inget fullständigt rutnät.");

        var name = Keyword("DESCRIPTOR") is { Length: > 0 } d ? d : fallbackName;
        var chart = new ChartDefinition(id, name, "", columns, gridRows, reference);
        return new ChartDefinition(id, name,
            $"{chart.PatchCount} rutor, {columns} × {gridRows}, {chart.Greys.Length} grå (från referensfil)."
            + (chart.IsGreyOnly ? " Bara grått: kalibrerar kurvorna, inte färgerna." : ""),
            columns, gridRows, reference);

        static double Srgb(double v) => ColorMath.ToLinear(Math.Clamp(v, 0, 1), TransferFunction.Srgb);
    }

    private static List<string> SplitRow(string line)
    {
        var parts = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            int start = i;
            if (line[i] == '"') { i = line.IndexOf('"', i + 1); i = i < 0 ? line.Length : i + 1; }
            else while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            parts.Add(line[start..i]);
        }
        return parts;
    }

    /// <summary>Grid size and each sample's position (row-major) from the ids, or from the row length.</summary>
    private static (int Columns, int Rows, int[] Order) Layout(List<string> ids, string? rowLength)
    {
        // Letter + number ids (A1, B12 …): letters = rows, numbers = columns. If that is the other way round on
        // the real chart, it is a transposition, which the orientation search finds anyway.
        var parsed = ids.Select(id => System.Text.RegularExpressions.Regex.Match(id, "^([A-Za-z]+)(\\d+)$")).ToList();
        if (parsed.All(m => m.Success))
        {
            var letters = parsed.Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().OrderBy(s => s.Length).ThenBy(s => s, StringComparer.Ordinal).ToList();
            var numbers = parsed.Select(m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)).Distinct().Order().ToList();
            if (letters.Count * numbers.Count == ids.Count)
                return (numbers.Count, letters.Count, [.. parsed.Select(m =>
                    letters.IndexOf(m.Groups[1].Value.ToUpperInvariant()) * numbers.Count + numbers.IndexOf(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))]);
        }
        int n = ids.Count;
        int cols = int.TryParse(rowLength, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) && r > 0 && n % r == 0
            ? r
            : Enumerable.Range(1, n).Where(c => n % c == 0 && c >= n / c).OrderBy(c => Math.Abs((double)c / (n / c) - 1.5)).First();
        return (cols, n / cols, [.. Enumerable.Range(0, n)]);
    }

    #endregion
}

/// <summary>Colour conversions for reference data (sRGB primaries, D65; Lab files are usually D50).</summary>
public static class ColorScience
{
    public static (double L, double A, double B) LinearSrgbToLab(double[] rgb)
    {
        double x = 0.4124 * rgb[0] + 0.3576 * rgb[1] + 0.1805 * rgb[2];
        double y = 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
        double z = 0.0193 * rgb[0] + 0.1192 * rgb[1] + 0.9505 * rgb[2];
        double fx = F(x / 0.95047), fy = F(y), fz = F(z / 1.08883);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));

        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
    }

    public static double[] LabD50ToLinearSrgb(double l, double a, double b)
    {
        double fy = (l + 16) / 116, fx = fy + a / 500, fz = fy - b / 200;
        static double Inv(double f) => f * f * f > 0.008856 ? f * f * f : (f - 16.0 / 116) / 7.787;
        return XyzD50ToLinearSrgb(0.96422 * Inv(fx), Inv(fy), 0.82521 * Inv(fz));
    }

    /// <summary>XYZ (D50, Y of white = 1) → linear sRGB via Bradford adaptation to D65.</summary>
    public static double[] XyzD50ToLinearSrgb(double x, double y, double z)
    {
        double x65 = 0.9555766 * x - 0.0230393 * y + 0.0631636 * z;
        double y65 = -0.0282895 * x + 1.0099416 * y + 0.0210077 * z;
        double z65 = 0.0122982 * x - 0.0204830 * y + 1.3299098 * z;
        return
        [
            3.2404542 * x65 - 1.5371385 * y65 - 0.4985314 * z65,
            -0.9692660 * x65 + 1.8760108 * y65 + 0.0415560 * z65,
            0.0556434 * x65 - 0.2040259 * y65 + 1.0572252 * z65,
        ];
    }
}
