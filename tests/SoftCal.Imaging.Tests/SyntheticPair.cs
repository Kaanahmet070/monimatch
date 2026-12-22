using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SoftCal.Core.Calibration;

namespace SoftCal.Imaging.Tests;

/// <summary>Two different screens side by side in one photo, processed as a phone does: mixed color channels, a white
/// balance, shading, a brightness and flatness of its own for each part of the picture, and a contrast curve over the sRGB one.</summary>
internal static class SyntheticPair
{
    public const int W = 2000;
    public const int H = 1100;

    public static IReadOnlyList<PhotoCard> Cards { get; } = [PairMatch.Card(1920, 1080, 101), PairMatch.Card(1920, 1080, 102)];

    /// <summary>The first screen is yellowish and brighter, the second bluish with lighter mid-tones.</summary>
    private static double Light(int screen, double code, int channel) => screen == 0
        ? new[] { 1.0, 0.98, 0.72 }[channel] * Math.Pow(code / 255, 2.25)
        : new[] { 0.62, 0.68, 0.75 }[channel] * Math.Pow(code / 255, 1.95);

    private static double Phone(double light)
    {
        var v = SrgbCurve.FromLight((float)Math.Clamp(light, 0, 1));
        return (0.7 * v) + (0.3 * v * v * (3 - (2 * v)));
    }

    /// <param name="only">The one screen in the picture; both when null.</param>
    /// <param name="adjusts">The camera has made the picture neutral, as an automatic white balance does.</param>
    public static PhotoImage Shoot(IReadOnlyList<ScreenTint> shown, int seed, double exposure = 0.75, bool both = true, int? only = null, bool adjusts = false)
    {
        double[] balance = [1.05, 1.0, 1.15], local = [0.93, 1.06], flat = [0.6, 0.8];
        double[][] mix = [[0.86, 0.12, 0.02], [0.07, 0.85, 0.08], [0.01, 0.13, 0.86]];
        var rgb = new float[W * H * 3];
        var clipped = new bool[W * H];
        for (var s = only ?? 0; s < (only is { } one ? one + 1 : both ? 2 : 1); s++)
        {
            var screen = s;
            var curves = shown[s].Curves();
            var place = SyntheticPhoto.Place(Cards[s], W, H, 0.47 - (0.05 * s), s == 0 ? 1 : -2, 0.03)
                .Select(p => (p.X + (screen == 0 ? -490 : 490), p.Y + (30 * screen))).ToArray();
            if (adjusts)
            {
                double[] white = [.. Enumerable.Range(0, 3).Select(c => Enumerable.Range(0, 3).Sum(k => mix[c][k] * Light(screen, curves.OutputAt(k, 255), k)))];
                balance = [white.Average() / white[0], white.Average() / white[1], white.Average() / white[2]];
            }

            var photo = SyntheticPhoto.Take(Cards[s], place, W, H, (code, c) => Light(screen, Math.Round(curves.OutputAt(c, code)), c),
                exposure * local[s], ambient: 0.0005, noise: 0.001, seed: seed + s,
                shading: (x, y) => 1 - (0.25 * (Math.Pow((x - (W / 2.0)) / W, 2) + Math.Pow((y - (H / 2.0)) / W, 2))));
            for (var y = 0; y < H; y++)
            {
                for (var x = s == 0 ? 0 : W / 2; x < (s == 0 ? W / 2 : W); x++)
                {
                    var i = (y * W) + x;
                    var (r, g, b) = photo[x, y];
                    var lift = Math.Pow(Math.Max(1e-4, (r + g + b) / 3), flat[s] - 1);
                    for (var c = 0; c < 3; c++)
                    {
                        var value = lift * balance[c] * ((mix[c][0] * r) + (mix[c][1] * g) + (mix[c][2] * b));
                        rgb[(i * 3) + c] = (float)Phone(value);
                        clipped[i] |= value >= 1;
                    }
                }
            }
        }

        return new PhotoImage(W, H, 1, W, H, PhotoEncoding.DisplayReferred, rgb, clipped);
    }

    /// <summary>The true difference in color between the screens' grays, as <see cref="PairMatchStep.Difference"/> counts it.</summary>
    public static double Truth(IReadOnlyList<ScreenTint> shown)
    {
        CalibrationCurves[] curves = [shown[0].Curves(), shown[1].Curves()];
        return new[] { 255, 160, 100 }.Max(code =>
        {
            var ratio = Enumerable.Range(0, 3).Select(c => Light(0, curves[0].OutputAt(c, code), c) / Light(1, curves[1].OutputAt(c, code), c)).ToList();
            return (ratio.Max() / ratio.Min()) - 1;
        });
    }

    public static byte[] Jpeg(PhotoImage photo)
    {
        var pixels = new byte[W * H * 3];
        for (var i = 0; i < W * H; i++)
        {
            var (r, g, b) = photo[i % W, i / W];
            (pixels[i * 3], pixels[(i * 3) + 1], pixels[(i * 3) + 2]) = (Byte(r), Byte(g), Byte(b));
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(W, H, 96, 96, PixelFormats.Rgb24, null, pixels, W * 3)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();

        static byte Byte(float v) => (byte)Math.Round(255 * Math.Clamp(v, 0, 1));
    }
}
