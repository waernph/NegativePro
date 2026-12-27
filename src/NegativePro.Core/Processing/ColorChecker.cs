using NegativePro.Core.Imaging;

namespace NegativePro.Core.Processing;

/// <summary>Densities of the patches of one photographed chart, in the chart's own order (row by row).</summary>
public sealed record ChartSample(double[][] Density);

/// <summary>
/// Reads a photographed reference chart (<see cref="ChartDefinition"/>) on a negative, and fits a
/// <see cref="FilmCalibration"/> from one or more such photos, ideally at different exposures.
/// </summary>
public static class ColorChecker
{
    /// <summary>Fraction of each cell (centred) that is sampled; tolerates a roughly drawn rectangle.</summary>
    public const double SampleFraction = 0.45;

    // The ColorChecker Classic, for callers that don't choose a chart.
    public static ChartDefinition Classic => ChartDefinition.ColorCheckerClassic;
    public static int PatchCount => Classic.PatchCount;
    public static int[] Greys => Classic.Greys;
    public static double[][] ReferenceLinear => Classic.ReferenceLinear;

    private static double Luminance(double[] rgb) => 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];

    /// <summary>The chart's grid as it lies in an area of this shape: turned 90° when the shapes disagree.</summary>
    public static (int Columns, int Rows) GridFor(ChartDefinition chart, double width, double height) =>
        chart.Columns == chart.Rows || (chart.Columns > chart.Rows) == (width >= height)
            ? (chart.Columns, chart.Rows) : (chart.Rows, chart.Columns);

    /// <summary>Centres and sizes of the cells of a <paramref name="columns"/> × <paramref name="rows"/> grid over the area, row by row.</summary>
    public static (double X, double Y, double CellW, double CellH)[] Cells(double x, double y, double w, double h, int columns, int rows)
    {
        double cw = w / columns, ch = h / rows;
        var cells = new (double, double, double, double)[columns * rows];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
                cells[r * columns + c] = (x + (c + 0.5) * cw, y + (r + 0.5) * ch, cw, ch);
        return cells;
    }

    /// <summary>Cells of the ColorChecker Classic over the area.</summary>
    public static (double X, double Y, double CellW, double CellH)[] Cells(double x, double y, double w, double h)
    {
        var (cols, rows) = GridFor(Classic, w, h);
        return Cells(x, y, w, h, cols, rows);
    }

    public static (ChartSample Sample, string Orientation) Sample(RgbImage16 image, NormalizedRect area, Rgb filmBase, FilmKind kind,
        FilmCalibration? calibration = null) => Sample(image, area, filmBase, kind, Classic, calibration);

    /// <summary>
    /// Measures the chart inside <paramref name="area"/> of an oriented negative. The chart may be turned or
    /// mirrored any way: the orientation whose patch densities best follow the reference brightness is chosen.
    /// </summary>
    public static (ChartSample Sample, string Orientation) Sample(RgbImage16 image, NormalizedRect area, Rgb filmBase, FilmKind kind,
        ChartDefinition chart, FilmCalibration? calibration = null)
    {
        var lut = ColorMath.BuildLinearizationLut(image.Transfer);
        var px = area.ToPixels(image.Width, image.Height);
        var (gridCols, gridRows) = GridFor(chart, px.Width, px.Height);
        var cells = Cells(px.X, px.Y, px.Width, px.Height, gridCols, gridRows);
        double[] baseArr = [filmBase.R, filmBase.G, filmBase.B];

        // Median density of the centre of each cell, grid order.
        var grid = new double[cells.Length][];
        for (int k = 0; k < cells.Length; k++)
        {
            var (cx, cy, cw, ch) = cells[k];
            int x0 = (int)(cx - cw * SampleFraction / 2), x1 = (int)(cx + cw * SampleFraction / 2);
            int y0 = (int)(cy - ch * SampleFraction / 2), y1 = (int)(cy + ch * SampleFraction / 2);
            x0 = Math.Clamp(x0, 0, image.Width - 1); x1 = Math.Clamp(x1, x0 + 1, image.Width);
            y0 = Math.Clamp(y0, 0, image.Height - 1); y1 = Math.Clamp(y1, y0 + 1, image.Height);
            int step = Math.Max(1, (int)Math.Sqrt((double)(x1 - x0) * (y1 - y0) / 4000));
            var values = new List<double>[] { [], [], [] };
            for (int y = y0; y < y1; y += step)
                for (int x = x0; x < x1; x += step)
                {
                    int i = (y * image.Width + x) * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        double d = NegativeConverter.Density(lut[image.Data[i + c]], baseArr[c], kind);
                        values[c].Add(calibration is null ? d : calibration.Evaluate(c, d));
                    }
                }
            grid[k] = values.Select(v => { v.Sort(); return v[v.Count / 2]; }).ToArray();
        }

        // Try the ways the chart can lie (turns × mirror) that fit the grid, keep the best match to the reference.
        var refLogY = chart.ReferenceLinear.Select(p => Math.Log10(Math.Max(Luminance(p), 1e-4))).ToArray();
        (double Score, double[][] Density, string Name) best = (double.NegativeInfinity, grid, "");
        foreach (var (map, name) in Orientations(chart, gridCols, gridRows))
        {
            var ordered = Enumerable.Range(0, chart.PatchCount).Select(p => grid[map(p)]).ToArray();
            double score = Correlation(refLogY, ordered.Select(d => d.Average()).ToArray());
            if (score > best.Score) best = (score, ordered, name);
        }
        return (new ChartSample(best.Density), best.Name);
    }

    /// <summary>For each orientation that gives this grid: chart patch index → grid index.</summary>
    private static IEnumerable<(Func<int, int> Map, string Name)> Orientations(ChartDefinition chart, int gridCols, int gridRows)
    {
        int C = chart.Columns, R = chart.Rows;
        int Grid(int gx, int gy) => gy * gridCols + gx;
        // Chart coordinates: column u (0..C-1), row v (0..R-1).
        if (gridCols == C && gridRows == R)
        {
            yield return (p => Grid(p % C, p / C), "rätt");
            yield return (p => Grid(C - 1 - p % C, R - 1 - p / C), "vriden 180°");
            yield return (p => Grid(C - 1 - p % C, p / C), "spegelvänd");
            yield return (p => Grid(p % C, R - 1 - p / C), "spegelvänd, vriden 180°");
        }
        if (gridCols == R && gridRows == C)
        {
            yield return (p => Grid(R - 1 - p / C, p % C), "vriden 90° medurs");
            yield return (p => Grid(p / C, C - 1 - p % C), "vriden 90° moturs");
            yield return (p => Grid(p / C, p % C), "spegelvänd, vriden 90°");
            yield return (p => Grid(R - 1 - p / C, C - 1 - p % C), "spegelvänd, vriden 90° moturs");
        }
    }

    private static double Correlation(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { sab += (a[i] - ma) * (b[i] - mb); saa += (a[i] - ma) * (a[i] - ma); sbb += (b[i] - mb) * (b[i] - mb); }
        return saa == 0 || sbb == 0 ? 0 : sab / Math.Sqrt(saa * sbb);
    }
    #region Fitting

    private const int KnotCount = 12;

    /// <summary>RMS (log10 exposure) of the grey patches around the fitted curves, for diagnostics.</summary>
    public static double LastGreyResidual { get; private set; }

    /// <summary>
    /// Fits the calibration. Several photos of the chart at different exposures (e.g. −2, 0, +2 EV) give the
    /// tone curves over a much longer range than the six greys of a single photo; the exposure differences need
    /// not be known, they are solved for.
    /// </summary>
    public static FilmCalibration Fit(IReadOnlyList<ChartSample> samples) => Fit(samples, Classic);

    /// <inheritdoc cref="Fit(IReadOnlyList{ChartSample})"/>
    public static FilmCalibration Fit(IReadOnlyList<ChartSample> samples, ChartDefinition chart)
    {
        var Greys = chart.Greys;
        var ReferenceLinear = chart.ReferenceLinear;
        int PatchCount = chart.PatchCount;
        if (samples.Count == 0) throw new ArgumentException("Minst en färgkarta behövs.", nameof(samples));
        int frames = samples.Count;
        var logY = ReferenceLinear.Select(p => Math.Log10(Math.Max(Luminance(p), 1e-4))).ToArray();

        // Initial exposure offsets from the green density of the greys (negative film gamma ≈ 0.6).
        var k = new double[frames];
        double g0 = Greys.Average(p => samples[0].Density[p][1]);
        for (int f = 1; f < frames; f++) k[f] = (Greys.Average(p => samples[f].Density[p][1]) - g0) / 0.6;

        // Each channel gets knots over its own measured density range.
        var lo = new double[3]; var hi = new double[3];
        var knots = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            lo[c] = samples.Min(s => Greys.Min(p => s.Density[p][c]));
            hi[c] = samples.Max(s => Greys.Max(p => s.Density[p][c]));
            double pad = 0.02 * (hi[c] - lo[c]) + 0.01, a = lo[c] - pad, b = hi[c] + pad;
            knots[c] = [.. Enumerable.Range(0, KnotCount).Select(i => a + (b - a) * i / (KnotCount - 1))];
        }

        var curves = new double[3][];
        for (int iter = 0; iter < 40; iter++)
        {
            for (int c = 0; c < 3; c++)
            {
                var pts = new List<(double D, double T)>();
                for (int f = 0; f < frames; f++)
                    foreach (var p in Greys) pts.Add((samples[f].Density[p][c], logY[p] + k[f]));
                curves[c] = FitPiecewiseLinear(knots[c], pts);
            }
            // Exposure offsets: what each frame's greys say, relative to frame 0.
            var kNew = new double[frames];
            for (int f = 0; f < frames; f++)
            {
                double sum = 0; int n = 0;
                for (int c = 0; c < 3; c++)
                    foreach (var p in Greys) { sum += Eval(knots[c], curves[c], samples[f].Density[p][c]) - logY[p]; n++; }
                kNew[f] = sum / n;
            }
            for (int f = 0; f < frames; f++) k[f] = kNew[f] - kNew[0];
        }

        // Colour matrix: linear exposure of every patch in every photo → reference linear RGB.
        var cameraRgb = new List<double[]>();
        var target = new List<double[]>();
        for (int f = 0; f < frames; f++)
            for (int p = 0; p < PatchCount; p++)
            {
                var d = samples[f].Density[p];
                // Skip patches outside the measured tone range (extrapolated, unreliable).
                if (Enumerable.Range(0, 3).Any(c => d[c] < lo[c] - 0.1 || d[c] > hi[c] + 0.1)) continue;
                cameraRgb.Add([.. Enumerable.Range(0, 3).Select(c => Math.Pow(10, Eval(knots[c], curves[c], d[c]) - k[f]))]);
                target.Add(ReferenceLinear[p]);
            }
        // A grey-only chart (step wedge) says nothing about colour: keep the colours as they are.
        var matrix = chart.IsGreyOnly ? [1.0, 0, 0, 0, 1, 0, 0, 0, 1] : FitMatrix(cameraRgb, target);

        // Error of the calibrated patches (exposure-matched to the reference).
        var errors = new List<double>();
        for (int i = 0; i < cameraRgb.Count; i++)
        {
            var e = cameraRgb[i];
            var corrected = Enumerable.Range(0, 3).Select(r => Math.Max(0, matrix[r * 3] * e[0] + matrix[r * 3 + 1] * e[1] + matrix[r * 3 + 2] * e[2])).ToArray();
            errors.Add(DeltaE(corrected, target[i]));
        }

        // Shift the curves into density units (equal shift for all channels keeps greys neutral) so the
        // existing levels/histogram range still applies: green maps its mid grey onto itself.
        double mid = samples[0].Density[Greys[Greys.Length / 2]][1];
        double shift = mid - Eval(knots[1], curves[1], mid);
        double res = 0; int count = 0;
        for (int f = 0; f < frames; f++) for (int c = 0; c < 3; c++) foreach (var p in Greys)
        { double r = Eval(knots[c], curves[c], samples[f].Density[p][c]) - logY[p] - k[f]; res += r * r; count++; }
        LastGreyResidual = Math.Sqrt(res / count);
        var values = curves.Select(v => v.Select(x => Math.Round(x + shift, 5)).ToArray()).ToArray();

        return new FilmCalibration
        {
            Knots = [.. knots.Select(kn => kn.Select(x => Math.Round(x, 5)).ToArray())],
            Values = values,
            Matrix = RoundRows(matrix),
            MeanDeltaE = Math.Round(errors.Average(), 2),
            MaxDeltaE = Math.Round(errors.Max(), 2),
            Frames = frames,
            Chart = chart.Name,
        };
    }

    /// <summary>Rounds for storage, keeping each row's sum exactly 1.</summary>
    private static double[] RoundRows(double[] m)
    {
        var r = m.Select(x => Math.Round(x, 5)).ToArray();
        for (int row = 0; row < 3; row++) r[row * 3 + 2] = 1 - r[row * 3] - r[row * 3 + 1];
        return r;
    }

    private static double Eval(double[] knots, double[] values, double d) =>
        new FilmCalibration { Knots = [knots], Values = [values], Matrix = [] }.Evaluate(0, d);

    /// <summary>
    /// Least-squares piecewise-linear curve through the points, with a small smoothness penalty (second differences)
    /// so knots without data follow their neighbours; then made strictly increasing.
    /// </summary>
    private static double[] FitPiecewiseLinear(double[] knots, List<(double D, double T)> pts)
    {
        int n = knots.Length;
        var a = new double[n, n];
        var b = new double[n];
        foreach (var (d, t) in pts)
        {
            double x = Math.Clamp(d, knots[0], knots[^1]);
            int i = Math.Min(n - 2, Math.Max(0, (int)((x - knots[0]) / (knots[1] - knots[0]))));
            double w1 = (x - knots[i]) / (knots[i + 1] - knots[i]), w0 = 1 - w1;
            a[i, i] += w0 * w0; a[i, i + 1] += w0 * w1; a[i + 1, i] += w0 * w1; a[i + 1, i + 1] += w1 * w1;
            b[i] += w0 * t; b[i + 1] += w1 * t;
        }
        const double smooth = 0.002;
        for (int i = 1; i < n - 1; i++)
        {
            int[] idx = [i - 1, i, i + 1];
            double[] coef = [1, -2, 1];
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) a[idx[r], idx[c]] += smooth * coef[r] * coef[c];
        }
        for (int i = 0; i < n; i++) a[i, i] += 1e-9;
        var v = Solve(a, b);
        for (int i = 1; i < n; i++)
            v[i] = Math.Max(v[i], v[i - 1] + 0.05 * (knots[i] - knots[i - 1]));
        return v;
    }

    /// <summary>3×3 matrix with rows summing to 1 (greys stay grey), weighted least squares in relative error.</summary>
    private static double[] FitMatrix(List<double[]> src, List<double[]> dst)
    {
        var m = new double[9];
        for (int r = 0; r < 3; r++)
        {
            // m_r2 = 1 − m_r0 − m_r1: minimise Σ w (m0 (e0−e2) + m1 (e1−e2) − (t − e2))².
            double s00 = 0, s01 = 0, s11 = 0, s0t = 0, s1t = 0;
            for (int i = 0; i < src.Count; i++)
            {
                var e = src[i];
                double w = 1 / Math.Pow(dst[i][r] + 0.03, 2);
                double x0 = e[0] - e[2], x1 = e[1] - e[2], y = dst[i][r] - e[2];
                s00 += w * x0 * x0; s01 += w * x0 * x1; s11 += w * x1 * x1; s0t += w * x0 * y; s1t += w * x1 * y;
            }
            var sol = Solve(new[,] { { s00 + 1e-9, s01 }, { s01, s11 + 1e-9 } }, [s0t, s1t]);
            m[r * 3] = sol[0]; m[r * 3 + 1] = sol[1]; m[r * 3 + 2] = 1 - sol[0] - sol[1];
        }
        return m;
    }

    private static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        var m = (double[,])a.Clone();
        var x = (double[])b.Clone();
        for (int col = 0; col < n; col++)
        {
            int piv = col;
            for (int r = col + 1; r < n; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
            if (piv != col)
            {
                for (int c = 0; c < n; c++) (m[col, c], m[piv, c]) = (m[piv, c], m[col, c]);
                (x[col], x[piv]) = (x[piv], x[col]);
            }
            for (int r = col + 1; r < n; r++)
            {
                double f = m[r, col] / m[col, col];
                for (int c = col; c < n; c++) m[r, c] -= f * m[col, c];
                x[r] -= f * x[col];
            }
        }
        for (int r = n - 1; r >= 0; r--)
        {
            double s = x[r];
            for (int c = r + 1; c < n; c++) s -= m[r, c] * x[c];
            x[r] = s / m[r, r];
        }
        return x;
    }

    /// <summary>CIE 1976 ΔE between two linear sRGB colours (D65).</summary>
    public static double DeltaE(double[] a, double[] b)
    {
        var la = Lab(a); var lb = Lab(b);
        return Math.Sqrt((la.L - lb.L) * (la.L - lb.L) + (la.A - lb.A) * (la.A - lb.A) + (la.B - lb.B) * (la.B - lb.B));
    }

    private static (double L, double A, double B) Lab(double[] rgb)
    {
        double x = 0.4124 * rgb[0] + 0.3576 * rgb[1] + 0.1805 * rgb[2];
        double y = 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
        double z = 0.0193 * rgb[0] + 0.1192 * rgb[1] + 0.9505 * rgb[2];
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x / 0.95047), fy = F(y), fz = F(z / 1.08883);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    #endregion
}
