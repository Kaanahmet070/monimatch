namespace SoftCal.Imaging.Tests;

/// <summary>
/// "Photographs" a card in memory: the screen shows the card through a known display response, the camera sees it
/// through a perspective mapping, each photo pixel averages its whole footprint (as binning does), then exposure,
/// stray light, noise and the camera's tone curve are applied and values above 1 clip.
/// </summary>
internal static class SyntheticPhoto
{
    /// <summary>Display light (0–1) for an 8-bit code: gamma 2.2 on every channel.</summary>
    public static double Gamma22(int code, int channel) => Math.Pow(code / 255.0, 2.2);

    /// <summary>The screen's corners (top-left, top-right, bottom-right, bottom-left) for a card centred in the photo,
    /// scaled, turned clockwise by <paramref name="degrees"/>, its top edge narrowed by <paramref name="keystone"/>.</summary>
    public static (double X, double Y)[] Place(PhotoCard card, int width, int height, double scale, double degrees, double keystone = 0)
    {
        double hw = card.Width * scale / 2, hh = card.Height * scale / 2;
        (double X, double Y)[] local = [(-hw * (1 - keystone), -hh), (hw * (1 - keystone), -hh), (hw, hh), (-hw, hh)];
        var a = degrees * Math.PI / 180;
        return [.. local.Select(p => ((width / 2.0) + (p.X * Math.Cos(a)) - (p.Y * Math.Sin(a)), (height / 2.0) + (p.X * Math.Sin(a)) + (p.Y * Math.Cos(a))))];
    }

    public static PhotoImage Take(PhotoCard card, (double X, double Y)[] screenCorners, int width, int height,
        Func<int, int, double>? display = null, double exposure = 0.8, double ambient = 0.01, double noise = 0,
        Func<double, double>? camera = null, int seed = 1, PhotoEncoding encoding = PhotoEncoding.Linear, Func<int, int, double>? glare = null,
        Func<int, int, double>? shading = null)
    {
        display ??= Gamma22;
        var pixels = card.Render();
        var light = new double[256, 3];
        for (var code = 0; code < 256; code++)
        {
            for (var c = 0; c < 3; c++)
            {
                light[code, c] = display(code, c);
            }
        }

        (double, double)[] screen = [(0, 0), (card.Width, 0), (card.Width, card.Height), (0, card.Height)];
        var toScreen = Homography.Fit(screenCorners, screen) ?? throw new ArgumentException("Bad corners.", nameof(screenCorners));
        var random = new Random(seed);
        var rgb = new float[width * height * 3];
        var clipped = new bool[width * height];
        const int Sub = 4;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double r = 0, g = 0, b = 0;
                for (var j = 0; j < Sub; j++)
                {
                    for (var i = 0; i < Sub; i++)
                    {
                        var (sx, sy) = toScreen.Map(x + ((i + 0.5) / Sub), y + ((j + 0.5) / Sub));
                        if (sx >= 0 && sy >= 0 && sx < card.Width && sy < card.Height)
                        {
                            var at = (((int)sy * card.Width) + (int)sx) * 3;
                            r += light[pixels[at], 0];
                            g += light[pixels[at + 1], 1];
                            b += light[pixels[at + 2], 2];
                        }
                    }
                }

                double[] v = [r / (Sub * Sub), g / (Sub * Sub), b / (Sub * Sub)];
                for (var c = 0; c < 3; c++)
                {
                    var value = (exposure * (shading?.Invoke(x, y) ?? 1) * v[c]) + ambient + (glare?.Invoke(x, y) ?? 0) + (noise * Gaussian(random));
                    value = camera?.Invoke(Math.Max(0, value)) ?? value;
                    if (value >= 1)
                    {
                        value = 1;
                        clipped[(y * width) + x] = true;
                    }

                    rgb[(((y * width) + x) * 3) + c] = (float)Math.Max(0, value);
                }
            }
        }

        return new PhotoImage(width, height, 1, width, height, encoding, rgb, clipped);
    }

    public static PhotoImage Filled(int width, int height, Func<int, int, float> value)
    {
        var rgb = new float[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                rgb[(((y * width) + x) * 3) + 0] = rgb[(((y * width) + x) * 3) + 1] = rgb[(((y * width) + x) * 3) + 2] = value(x, y);
            }
        }

        return new PhotoImage(width, height, 1, width, height, PhotoEncoding.Linear, rgb, new bool[width * height]);
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
