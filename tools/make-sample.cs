#:property PublishAot=false
#:project ../src/NegativePro.Core/NegativePro.Core.csproj
// Generates a synthetic colour-negative "camera scan" for trying out the app:
//   dotnet run tools/make-sample.cs -- <output.tif> [width height]
using NegativePro.Core.Imaging;
using NegativePro.Core.IO;

var output = args.Length > 0 ? args[0] : "sample-negative.tif";
int W = args.Length > 2 ? int.Parse(args[1]) : 1800, H = args.Length > 2 ? int.Parse(args[2]) : 1200;
var rng = new Random(42);
double[] filmBase = [0.82, 0.46, 0.26];   // orange mask
double[] gamma = [0.55, 0.62, 0.70];      // per-layer contrast
var data = new ushort[W * H * 3];

for (int y = 0; y < H; y++)
for (int x = 0; x < W; x++)
{
    int bx = W / 20, by = H / 17;
    bool rebate = x < bx || x >= W - bx || y < by || y >= H - by;
    double r, g, b;
    if (rebate) { r = g = b = 0.0063; }                     // unexposed film → zero density
    else
    {
        double u = (x - bx) / (double)(W - 2 * bx), v = (y - by) / (double)(H - 2 * by);
        if (v < 0.25) { double l = 0.01 * Math.Pow(100, u); (r, g, b) = (l, l, l); }        // grey ramp
        else if (v < 0.75)
        {
            int patch = (int)(u * 6);                                                         // colour patches
            (r, g, b) = patch switch
            {
                0 => (0.45, 0.06, 0.05), 1 => (0.08, 0.35, 0.06), 2 => (0.05, 0.08, 0.40),
                3 => (0.50, 0.40, 0.05), 4 => (0.30, 0.18, 0.12), _ => (0.18, 0.18, 0.18),
            };
            double shade = 0.4 + 0.6 * (1 - Math.Abs(v - 0.5) * 3);
            r *= shade; g *= shade; b *= shade;
        }
        else { double sky = 0.15 + 0.6 * u; (r, g, b) = (sky * 0.6, sky * 0.75, sky); }      // sky gradient
    }
    double[] s = [r, g, b];
    for (int c = 0; c < 3; c++)
    {
        double grain = rebate ? 0 : (rng.NextDouble() - 0.5) * 0.04;   // film grain
        double d = Math.Max(0, gamma[c] * (Math.Log10(s[c]) + 2.2) + grain);
        double t = filmBase[c] * Math.Pow(10, -d);
        // camera scan in sRGB encoding, as a JPEG/TIFF from the camera would be
        data[(y * W + x) * 3 + c] = (ushort)Math.Round(ColorMathSrgb(t) * 65535);
    }
}
ImageExporter.Save(new RgbImage16(W, H, data, TransferFunction.Srgb), output, ExportFormat.Tiff16);
Console.WriteLine($"Wrote {Path.GetFullPath(output)}");

static double ColorMathSrgb(double v) => ColorMath.LinearToSrgb(v);
