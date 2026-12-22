namespace SoftCal.Imaging;

/// <summary>The sRGB curve, the usual guess for how a processed photo encodes light.</summary>
public static class SrgbCurve
{
    private const int TableSize = 4096;

    private static readonly float[] Table = [.. Enumerable.Range(0, TableSize + 1).Select(i => (float)Exact(i / (double)TableSize))];

    /// <summary>An encoded value (0–1) to light, exactly.</summary>
    public static double Exact(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>An encoded value (0–1) to light, from a table (for every pixel of a large photo); within 2·10⁻⁵ of exact.</summary>
    public static float ToLight(float v)
    {
        if (!(v > 0))
        {
            return 0;
        }

        if (v >= 1)
        {
            return (float)Exact(v);
        }

        var x = v * TableSize;
        var i = (int)x;
        return Table[i] + ((x - i) * (Table[i + 1] - Table[i]));
    }

    /// <summary>Light (0–1) to an encoded value.</summary>
    public static float FromLight(float light) =>
        light <= 0.0031308f ? light * 12.92f : (float)((1.055 * Math.Pow(light, 1 / 2.4)) - 0.055);
}
