using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.Core.Tests;

public class ColorCheckerTests
{
    private static readonly Rgb Base = new(0.85, 0.42, 0.22);
    private static readonly NormalizedRect ChartArea = new(40 / 640.0, 40 / 440.0, 560 / 640.0, 372 / 440.0);

    /// <summary>
    /// A colour negative of the chart, from a simple film model: dye-layer crosstalk, per-channel gamma, toe and
    /// shoulder that differ (so greys drift in colour with exposure: crossover), and the orange mask.
    /// </summary>
    private static RgbImage16 ChartNegative(double stops) => ChartNegative(stops, ColorChecker.Classic, ChartArea);

    private static RgbImage16 ChartNegative(double stops, ChartDefinition chart, NormalizedRect chartArea)
    {
        const int w = 640, h = 440;
        double[,] crosstalk = { { 0.84, 0.13, 0.03 }, { 0.08, 0.83, 0.09 }, { 0.02, 0.16, 0.82 } };
        double[] gamma = [0.55, 0.62, 0.70], toe = [-2.6, -2.5, -2.4], soft = [0.10, 0.20, 0.40], shoulder = [3.0, 3.0, 1.3];
        var data = new ushort[w * h * 3];
        var px = chartArea.ToPixels(w, h);
        var (gc, gr) = ColorChecker.GridFor(chart, px.Width, px.Height);
        var cells = ColorChecker.Cells(px.X, px.Y, px.Width, px.Height, gc, gr);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double[] scene = [0.2, 0.2, 0.2];
                if (x >= px.X && x < px.X + px.Width && y >= px.Y && y < px.Y + px.Height)
                {
                    scene = [0.03, 0.03, 0.03];   // the chart's black frame between patches
                    for (int k = 0; k < chart.PatchCount; k++)
                    {
                        var (cx, cy, cw, ch) = cells[k];
                        if (Math.Abs(x - cx) < cw * 0.4 && Math.Abs(y - cy) < ch * 0.4) scene = chart.ReferenceLinear[k];
                    }
                }
                for (int c = 0; c < 3; c++)
                {
                    double e = (crosstalk[c, 0] * scene[0] + crosstalk[c, 1] * scene[1] + crosstalk[c, 2] * scene[2]) * Math.Pow(2, stops);
                    double logE = Math.Log10(Math.Max(e, 1e-6));
                    double d = gamma[c] * soft[c] * Math.Log(1 + Math.Exp((logE - toe[c]) / soft[c]));
                    d = shoulder[c] * Math.Tanh(d / shoulder[c]) + 0.05;   // blue saturates early: crossover
                    double t = Base[c] * Math.Pow(10, -d);
                    data[(y * w + x) * 3 + c] = (ushort)Math.Round(Math.Clamp(t, 0, 1) * 65535);
                }
            }
        return new RgbImage16(w, h, data, TransferFunction.Linear);
    }

    private static readonly Lazy<RgbImage16[]> Bracket = new(() => [ChartNegative(0), ChartNegative(-2), ChartNegative(2)]);

    [Fact]
    public void The_chart_is_found_in_any_orientation()
    {
        var image = Bracket.Value[0];
        var (upright, name) = ColorChecker.Sample(image, ChartArea, Base, FilmKind.Color);
        Assert.Equal("rätt", name);

        var turned = image.Orient(180, false);
        var area = new NormalizedRect(1 - ChartArea.X - ChartArea.Width, 1 - ChartArea.Y - ChartArea.Height, ChartArea.Width, ChartArea.Height);
        var (rotated, rotatedName) = ColorChecker.Sample(turned, area, Base, FilmKind.Color);
        Assert.Equal("vriden 180°", rotatedName);
        for (int p = 0; p < ColorChecker.PatchCount; p++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(upright.Density[p][c], rotated.Density[p][c], 3);

        var sideways = image.Orient(90, false);
        var sideArea = new NormalizedRect(1 - ChartArea.Y - ChartArea.Height, ChartArea.X, ChartArea.Height, ChartArea.Width);
        var (side, _) = ColorChecker.Sample(sideways, sideArea, Base, FilmKind.Color);
        for (int p = 0; p < ColorChecker.PatchCount; p++)
            Assert.Equal(upright.Density[p][1], side.Density[p][1], 3);
    }

    [Fact]
    public void A_bracketed_chart_gives_accurate_colour()
    {
        var samples = Bracket.Value.Select(img => ColorChecker.Sample(img, ChartArea, Base, FilmKind.Color).Sample).ToList();
        var calibration = ColorChecker.Fit(samples);

        Assert.Equal(3, calibration.Frames);
        Assert.True(calibration.MeanDeltaE < 2.5, $"mean ΔE {calibration.MeanDeltaE}, grey residual {ColorChecker.LastGreyResidual:0.0000}");
        Assert.True(calibration.MaxDeltaE < 7, $"max ΔE {calibration.MaxDeltaE} (mean {calibration.MeanDeltaE}), grey residual {ColorChecker.LastGreyResidual:0.0000}");
        for (int r = 0; r < 3; r++)
            Assert.Equal(1.0, calibration.Matrix[r * 3] + calibration.Matrix[r * 3 + 1] + calibration.Matrix[r * 3 + 2], 9);
        Console.WriteLine($"ΔE mean {calibration.MeanDeltaE}, max {calibration.MaxDeltaE}");
    }

    [Fact]
    public void Calibrated_conversion_keeps_greys_neutral_at_every_exposure()
    {
        var samples = Bracket.Value.Select(img => ColorChecker.Sample(img, ChartArea, Base, FilmKind.Color).Sample).ToList();
        var calibration = ColorChecker.Fit(samples);

        foreach (var image in Bracket.Value)
        {
            double plain = GreySpread(image, ConversionSettings.Default with { FilmBase = Base, Crop = ChartArea });
            double calibrated = GreySpread(image, ConversionSettings.Default with { FilmBase = Base, Crop = ChartArea, Calibration = calibration });
            Console.WriteLine($"grey spread calibrated {calibrated:0.000}, uncalibrated {plain:0.000}");
            Assert.True(calibrated < 0.012, $"grey spread {calibrated:0.000} (uncalibrated {plain:0.000})");
            Assert.True(calibrated < plain, $"calibrated {calibrated:0.000} vs uncalibrated {plain:0.000}");
        }
    }

    /// <summary>Largest R/G/B difference (display values) over the four middle greys, after levels have
    /// been set on the white and black patches only (no auto-balance on the scene).</summary>
    private static double GreySpread(RgbImage16 image, ConversionSettings settings)
    {
        var levels = NegativeConverter.Analyze(image, settings);
        var buffer = new byte[image.Width * image.Height * 4];
        new NegativeRenderer(image.Transfer, levels, settings).RenderBgra(image, new PixelRect(0, 0, image.Width, image.Height), buffer, image.Width * 4);
        var px = ChartArea.ToPixels(image.Width, image.Height);
        var cells = ColorChecker.Cells(px.X, px.Y, px.Width, px.Height);
        var means = new List<double[]>();
        foreach (var p in ColorChecker.Greys.Skip(1).Take(4))
        {
            var (cx, cy, _, _) = cells[p];
            int o = ((int)cy * image.Width + (int)cx) * 4;
            means.Add([buffer[o + 2] / 255.0, buffer[o + 1] / 255.0, buffer[o] / 255.0]);
        }
        // Remove one overall colour cast (what a grey-point click would do) and measure what is left: crossover.
        var cast = Enumerable.Range(0, 3).Select(c => means.Average(m => m[c] - m.Average())).ToArray();
        return means.Max(m => Enumerable.Range(0, 3).Max(c => Math.Abs(m[c] - cast[c] - m.Average())));
    }

    [Fact]
    public void A_grey_step_wedge_calibrates_the_curves_but_not_the_colour()
    {
        var chart = ChartDefinition.KodakGreyScale;
        Assert.True(chart.IsGreyOnly);
        Assert.Equal(20, chart.Greys.Length);
        var area = new NormalizedRect(20 / 640.0, 180 / 440.0, 600 / 640.0, 60 / 440.0);
        var samples = new[] { 0.0, -2, 2 }.Select(s =>
        {
            var (sample, orientation) = ColorChecker.Sample(ChartNegative(s, chart, area), area, Base, FilmKind.Color, chart);
            Assert.Equal("rätt", orientation);
            return sample;
        }).ToList();
        var calibration = ColorChecker.Fit(samples, chart);
        Assert.Equal([1.0, 0, 0, 0, 1, 0, 0, 0, 1], calibration.Matrix);
        Assert.Equal(chart.Name, calibration.Chart);
        Assert.True(calibration.MeanDeltaE < 2.5, $"mean ΔE {calibration.MeanDeltaE}");
    }

    [Fact]
    public void A_reference_file_is_read_with_its_grid_and_colours()
    {
        // The ColorChecker Classic as a CGATS file with Lab (D50) values, columns lettered A–F and rows numbered.
        var labD50 = new (double L, double A, double B)[]
        {
            (37.54, 14.37, 14.92), (64.66, 19.27, 17.5), (49.32, -3.82, -22.54), (43.46, -12.74, 22.72), (54.94, 9.61, -24.79), (70.48, -32.26, -0.37),
            (62.73, 35.83, 56.5), (39.43, 10.75, -45.17), (50.57, 48.64, 16.67), (30.1, 22.54, -20.87), (71.77, -24.13, 58.19), (71.51, 18.24, 67.37),
            (28.37, 15.42, -49.8), (54.38, -39.72, 32.27), (42.43, 51.05, 28.62), (81.8, 2.67, 80.41), (50.63, 51.28, -14.12), (49.57, -29.71, -28.32),
            (95.19, -1.03, 2.93), (81.29, -0.57, 0.44), (66.89, -0.75, -0.06), (50.76, -0.13, 0.14), (35.63, -0.46, -0.48), (20.64, 0.07, -0.46),
        };
        var lines = new List<string> { "CGATS.17", "DESCRIPTOR \"Testkarta\"", "NUMBER_OF_FIELDS 4", "BEGIN_DATA_FORMAT", "SAMPLE_ID LAB_L LAB_A LAB_B", "END_DATA_FORMAT", "NUMBER_OF_SETS 24", "BEGIN_DATA" };
        for (int i = 0; i < 24; i++)
            lines.Add(FormattableString.Invariant($"{(char)('A' + i % 6)}{i / 6 + 1}\t{labD50[i].L}\t{labD50[i].A}\t{labD50[i].B}"));
        lines.Add("END_DATA");

        var chart = ChartDefinition.FromCgats(string.Join("\r\n", lines), "file:test.txt", "reserv");

        Assert.Equal("Testkarta", chart.Name);
        Assert.Equal(24, chart.PatchCount);
        Assert.Equal(6, chart.Greys.Length);
        Assert.False(chart.IsGreyOnly);
        // Letters are taken as rows: a 4 × 6 grid, i.e. the Classic turned; the white patch is a grey.
        Assert.Equal((4, 6), (chart.Columns, chart.Rows));
        // Close to the built-in sRGB values (published Lab and sRGB data agree within a few ΔE).
        var white = chart.ReferenceLinear[chart.Greys[0]];
        Assert.True(ColorChecker.DeltaE(white, ColorChecker.Classic.ReferenceLinear[18]) < 3);
    }

    [Fact]
    public void A_chart_from_a_reference_file_calibrates_like_the_built_in_one()
    {
        // Same chart, but defined transposed (as a file with letters for columns would be): the orientation
        // search must still match every patch.
        var classic = ColorChecker.Classic;
        var transposed = new ChartDefinition("test", "Transponerad", "", 4, 6,
            [.. Enumerable.Range(0, 24).Select(i => classic.ReferenceLinear[(i % 4) * 6 + i / 4])]);
        var samples = Bracket.Value.Select(img => ColorChecker.Sample(img, ChartArea, Base, FilmKind.Color, transposed).Sample).ToList();
        var calibration = ColorChecker.Fit(samples, transposed);
        Assert.True(calibration.MeanDeltaE < 2.5, $"mean ΔE {calibration.MeanDeltaE}");
    }
}