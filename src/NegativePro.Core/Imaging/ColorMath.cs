namespace NegativePro.Core.Imaging;

public static class ColorMath
{
    public static double ToLinear(double v, TransferFunction tf) => tf switch
    {
        TransferFunction.Linear => v,
        TransferFunction.Bt709 => v < 4.5 * 0.018 ? v / 4.5 : Math.Pow((v + 0.099) / 1.099, 1 / 0.45),
        TransferFunction.Srgb => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4),
        _ => throw new ArgumentOutOfRangeException(nameof(tf)),
    };

    public static double LinearToSrgb(double v)
    {
        if (v <= 0) return 0;
        if (v >= 1) return 1;
        return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
    }

    /// <summary>Builds a 65536-entry table from stored 16-bit code value to linear light (0..1).</summary>
    public static float[] BuildLinearizationLut(TransferFunction tf)
    {
        var lut = new float[65536];
        for (int i = 0; i < lut.Length; i++)
            lut[i] = (float)ToLinear(i / 65535.0, tf);
        return lut;
    }
}
