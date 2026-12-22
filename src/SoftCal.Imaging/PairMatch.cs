using System.Globalization;
using SoftCal.Core.Calibration;
using SoftCal.Core.Color;

namespace SoftCal.Imaging;

/// <summary>
/// A screen's correction, channel by channel: light = e^<see cref="Gain"/> × light^<see cref="Power"/>. It only takes
/// light away (the largest gain is 0), so nothing clips.
/// </summary>
public sealed record ScreenTint(Vec3 Gain, Vec3 Power)
{
    /// <summary>The gamma assumed between codes and light. It only sets the size of a step; the next photo corrects it.</summary>
    internal const double Gamma = 2.2;

    public static ScreenTint None { get; } = new(new Vec3(0, 0, 0), Vec3.One);

    public CalibrationCurves Curves()
    {
        double[] Channel(double gain, double power) =>
            [.. Enumerable.Range(0, 256).Select(code => code == 0 ? 0 : Math.Min(255, 255 * Math.Exp(((gain / Gamma) + (power * Math.Log(code / 255.0))))))];
        return new CalibrationCurves(Channel(Gain.X, Power.X), Channel(Gain.Y, Power.Y), Channel(Gain.Z, Power.Z));
    }
}

/// <summary>
/// What one photo of both screens says. <see cref="Difference"/> is how far their colors are apart (0.1: one of red,
/// green and blue is 10 % stronger against another than on the other screen; the worst of the grays), a relative
/// estimate; <see cref="Next"/> is what to show for the next photo. Null with <see cref="Problems"/>.
/// </summary>
public sealed record PairMatchStep(double? Difference, IReadOnlyList<ScreenTint> Next, IReadOnlyList<string> Problems);

/// <summary>
/// Makes two screens' grays the same color from photos that show both at once (K17). The phone's white balance is one for
/// the whole photo, but it brightens and flattens each part of it on its own, so a gray's lightness says nothing across
/// the screens. Its balance of red, green and blue does: the same gray is compared on both. Each photo halves the
/// difference from both sides, and the next one, taken of the corrected screens, checks it. Brightness is left as it is.
/// </summary>
public static class PairMatch
{
    /// <summary>Screens closer than this count as the same color: about what the photos themselves scatter.</summary>
    public const double Close = 0.04;

    internal const int MinPairs = 3;

    /// <summary>Grays whose light in the photo is below this are noise and stray light.</summary>
    private const double MinLight = 0.004;

    /// <summary>The photo's highest values: the phone's curve flattens there.</summary>
    private const double MaxLight = 0.93;

    /// <summary>The same gray's two places on a screen may differ in color this much, or a reflection is on one.</summary>
    private const double MaxPlaceDifference = 0.15;

    private static readonly byte[] Grays = [255, 224, 196, 168, 140, 112, 88, 68];

    /// <summary>Every gray twice, the second time point-mirrored, so that a fall-off of light across the screen cancels.</summary>
    public static PhotoCard Card(int width, int height, int id) => PhotoCard.Create(width, height, id,
        [.. Grays.Select(g => (Name(g, 1), PatchFill.Gray(g))), .. Grays.Reverse().Select(g => (Name(g, 2), PatchFill.Gray(g)))], 4);

    public static PairMatchStep Solve(PhotoImage image, IReadOnlyList<PhotoCard> cards, IReadOnlyList<ScreenTint> shown, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(shown);
        if (cards.Count != 2 || shown.Count != 2)
        {
            throw new ArgumentException("Two screens are matched at a time.", nameof(cards));
        }

        var readings = CardReader.ReadTogether(image, cards, cancel);
        if (readings.Any(r => r is null))
        {
            return Refused(readings.All(r => r is null)
                ? "Neither screen was found in the photo: both must be in it whole, with all four corner marks."
                : "Only one screen was found in the photo: both must be in it whole, with all four corner marks.");
        }

        var toRgb = image.ToCommonColor is { } common ? RgbPrimaries.Srgb.XyzToRgb() * common : (Matrix3?)null;
        var screens = readings.Select(r => Levels(r!, toRgb)).ToList();
        if (screens.Any(s => s.TooBright >= Grays.Length - MinPairs))
        {
            return Refused("The photo is too bright: in the camera, tap a screen and drag the sun down a little, then shoot again.");
        }

        if (screens.Any(s => s.Reflection))
        {
            return Refused("A reflection or a light falls on one of the screens: turn the lights off and shoot again.");
        }

        return Compare(screens[0].Levels, screens[1].Levels, shown);
    }

    /// <summary>The step that two screens' grays call for (see <see cref="Levels"/>).</summary>
    internal static PairMatchStep Compare(List<(double X, Vec3 Light)> first, List<(double X, Vec3 Light)> second, IReadOnlyList<ScreenTint> shown)
    {
        if (Lines(first, second) is not { } lines)
        {
            return Refused("The photo is too dark or too uneven to compare the screens: hold the phone straight in front and shoot again.");
        }

        // Where the channels' lines lie apart, the colors differ. Checked at white, a mid-gray and a dark gray.
        var difference = new[] { 0.0, -1, -2 }.Max(x =>
        {
            var at = lines.Select(l => l.At0 + (l.Slope * x)).ToList();
            return Math.Exp(at.Max() - at.Min()) - 1;
        });
        return new PairMatchStep(difference, [Step(shown[0], lines, 0.5), Step(shown[1], lines, -0.5)], []);
    }

    private static string Name(byte gray, int place) => string.Create(CultureInfo.InvariantCulture, $"gray {gray} place {place}");

    /// <summary>The screen's light per gray, in the log, as the photo has it; unusable ones left out.</summary>
    internal static (List<(double X, Vec3 Light)> Levels, int TooBright, bool Reflection) Levels(CardReading reading, Matrix3? toRgb)
    {
        var levels = new List<(double, Vec3)>();
        var tooBright = 0;
        var strayed = 0;
        foreach (var gray in Grays)
        {
            var places = reading.Patches.Where(p => p.Fill.R == gray).ToList();
            if (places.Count != 2)
            {
                continue;
            }

            if (places.Any(p => p.ClippedFraction > 0.001 || Math.Max(p.Mean.R, Math.Max(p.Mean.G, p.Mean.B)) > MaxLight))
            {
                tooBright++;
                continue;
            }

            var light = places.Select(p => new Vec3(p.Mean.R, p.Mean.G, p.Mean.B)).Select(v => toRgb is { } m ? m * v : v).ToList();
            if (light.Any(l => l.Min < MinLight))
            {
                continue;
            }

            var ratio = light[0].DivideBy(light[1]);
            if (ratio.Max / ratio.Min > 1 + MaxPlaceDifference)
            {
                strayed++;
                continue;
            }

            levels.Add((ScreenTint.Gamma * Math.Log(gray / 255.0), new Vec3(
                Math.Log(light[0].X * light[1].X) / 2, Math.Log(light[0].Y * light[1].Y) / 2, Math.Log(light[0].Z * light[1].Z) / 2)));
        }

        return (levels, tooBright, strayed > 2);
    }

    /// <summary>
    /// How much less of each channel the first screen shows than the second, against the other channels, as a line over
    /// the grays (log light). Taken as the photo has it: the phone flattens light but strengthens color, and for the first
    /// two real screens the two about cancelled (blue against green 1.95 times stronger on one by ProRAW photos, 1.65 to
    /// 1.75 by five phone JPEGs, 2026-12-20). Dividing by the flattening overshot to 2.8.
    /// </summary>
    private static (double At0, double Slope)[]? Lines(List<(double X, Vec3 Light)> first, List<(double X, Vec3 Light)> second)
    {
        var both = first.Join(second, a => a.X, b => b.X, (a, b) => (a.X, A: a.Light, B: b.Light)).ToList();
        if (both.Count < MinPairs)
        {
            return null;
        }

        static double Mean(Vec3 v) => (v.X + v.Y + v.Z) / 3;
        var mx = both.Average(p => p.X);
        var sxx = both.Sum(p => (p.X - mx) * (p.X - mx));
        var flat = both.Sum(p => (p.X - mx) * (Mean(p.A) + Mean(p.B)) / 2) / sxx;
        if (!(flat > 0.2))
        {
            return null; // Grays that hardly differ: not this card's, or washed out.
        }

        return [.. Enumerable.Range(0, 3).Select(c =>
        {
            var points = both.Select(p => (p.X, D: p.B[c] - Mean(p.B) - p.A[c] + Mean(p.A))).ToList();
            var md = points.Average(p => p.D);

            // Held back: the bright grays are often clipped, and a line carried on to white multiplies its error.
            var slope = points.Sum(p => (p.X - mx) * (p.D - md)) / (sxx + 1);
            return (md - (slope * mx), slope);
        })];
    }

    private static ScreenTint Step(ScreenTint now, (double At0, double Slope)[] lines, double share)
    {
        double Gain(int c) => now.Gain[c] + (now.Power[c] * share * lines[c].At0);
        double Power(int c) => Math.Clamp(now.Power[c] * (1 + (share * lines[c].Slope)), 0.6, 1.6);
        var gain = new Vec3(Gain(0), Gain(1), Gain(2));
        var top = gain.Max;
        return new ScreenTint(new Vec3(Math.Max(-1.2, gain.X - top), Math.Max(-1.2, gain.Y - top), Math.Max(-1.2, gain.Z - top)), new Vec3(Power(0), Power(1), Power(2)));
    }

    private static PairMatchStep Refused(string reason) => new(null, [], [reason]);
}
