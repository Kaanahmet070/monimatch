using SoftCal.Core.Calibration;

namespace SoftCal.App.Services;

/// <summary>A picture that shows differences between screens: a white page, gray steps, a smooth ramp and everyday
/// colors. Drawn in code, so it is the same on every screen size.</summary>
internal static class PreviewScene
{
    // Skin, sky, leaf, fruit and plain colors.
    private static readonly (byte R, byte G, byte B)[] Colors =
    [
        (115, 82, 68), (194, 150, 130), (98, 122, 157), (87, 108, 67), (133, 128, 177), (103, 189, 170),
        (214, 126, 44), (193, 90, 99), (231, 199, 31), (200, 40, 45), (60, 150, 70), (45, 70, 170),
    ];

    /// <summary>The picture as RGB bytes, row by row.</summary>
    public static byte[] Render(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 64);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 64);
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (u, v) = (x / (double)width, y / (double)height);
                var (r, g, b) = Pixel(u, v);
                var at = ((y * width) + x) * 3;
                (rgb[at], rgb[at + 1], rgb[at + 2]) = (r, g, b);
            }
        }

        return rgb;
    }

    /// <summary>The picture as it would leave the PC with these curves loaded (rounded to the 8 bits a window has).</summary>
    public static byte[] Through(byte[] rgb, CalibrationCurves curves)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        ArgumentNullException.ThrowIfNull(curves);
        var tables = Enumerable.Range(0, 3).Select(c => curves[c].Select(v => (byte)Math.Round(Math.Clamp(v, 0, 255))).ToArray()).ToArray();
        var result = new byte[rgb.Length];
        for (var i = 0; i < rgb.Length; i++)
        {
            result[i] = tables[i % 3][rgb[i]];
        }

        return result;
    }

    private static (byte R, byte G, byte B) Pixel(double u, double v)
    {
        const double Left = 0.06, Right = 0.94;
        var along = (u - Left) / (Right - Left);
        if (along is < 0 or >= 1)
        {
            return (128, 128, 128);
        }

        return v switch
        {
            >= 0.06 and < 0.28 => (255, 255, 255),
            >= 0.32 and < 0.47 => Gray(Math.Floor(along * 12) / 11 * 255),
            >= 0.49 and < 0.56 => Gray(along * 255),
            >= 0.60 and < 0.74 => Colors[(int)(along * 6)],
            >= 0.74 and < 0.88 => Colors[6 + (int)(along * 6)],
            _ => (128, 128, 128),
        };
    }

    private static (byte R, byte G, byte B) Gray(double code)
    {
        var value = (byte)Math.Round(code);
        return (value, value, value);
    }
}
