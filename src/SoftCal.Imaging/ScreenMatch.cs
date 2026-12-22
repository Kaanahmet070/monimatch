using SoftCal.Core.Calibration;
using SoftCal.Core.Color;

namespace SoftCal.Imaging;

/// <summary>A screen's photos of the tone card, measured. <see cref="Primaries"/> come from its EDID (sRGB's without one).</summary>
public sealed record ScreenPhotos(string Name, RgbPrimaries Primaries, IReadOnlyList<PhotoToneResult> Results);

/// <summary>
/// What would bring one screen to the common look. <see cref="Drive"/> is the share of its red, green and blue light kept
/// at white (the largest is 1) and <see cref="LightKept"/> the share of white's light that leaves; both are estimates
/// from the phone's own color data. <see cref="Changed"/> is false for the screen the other follows.
/// </summary>
public sealed record ScreenCorrection(
    string Name, CalibrationCurves Curves, bool Changed, double GammaNow, bool ToneCorrected, Vec3 Drive, double LightKept, IReadOnlyList<string> Notes);

/// <summary><see cref="Screens"/> is empty when <see cref="Problems"/> say why there is no correction.</summary>
public sealed record ScreenMatchPlan(IReadOnlyList<ScreenCorrection> Screens, IReadOnlyList<string> Problems);

/// <summary>
/// Works out the curves that make screens look alike from photos of their tone cards: mid-tones at the usual gamma and
/// one common white. It only calculates; nothing is loaded or installed. The grays' tint is left alone: the first
/// photos showed the same tint on two different panels, which points at the camera (K16).
/// </summary>
public static class ScreenMatch
{
    public const double TargetGamma = 2.2;

    /// <summary>Photos a screen needs, so that one bad shot shows.</summary>
    public const int MinPhotos = 2;

    /// <summary>A gamma this near the target is left alone.</summary>
    private const double GammaTolerance = 0.05;

    /// <summary>Whites of one screen's photos may differ this much (relative, in any of red, green and blue).</summary>
    private const double MaxWhiteSpread = 0.2;

    /// <param name="reference">The screen the others follow; null lets every screen move to the middle of them all.</param>
    public static ScreenMatchPlan Solve(IReadOnlyList<ScreenPhotos> screens, int? reference)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (reference is { } chosen)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(chosen, nameof(reference));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(chosen, screens.Count, nameof(reference));
        }

        if (screens.Count < 2)
        {
            return Refused("Matching needs photos of two screens.");
        }

        var measured = screens.Select(s => s.Results.Where(r => r is { Status: "measured_relative", HasResult: true, White: not null }).ToList()).ToList();
        if (measured.Any(m => m.Count < MinPhotos))
        {
            return Refused("Matching needs at least two measured RAW photos of every screen.");
        }

        var whites = new List<Vec3>();
        foreach (var photos in measured)
        {
            // Relative to its own brightness: each photo has its own exposure.
            var each = photos.Select(r => r.White!.Value.DivideBy(new Vec3(r.White.Value.Y, r.White.Value.Y, r.White.Value.Y))).ToList();
            whites.Add(Middle(each));
        }

        // In the log, so that the middle is as far from one screen as from the other.
        var target = reference is { } r0
            ? whites[r0]
            : new Vec3(GeometricMean(whites.Select(w => w.X)), 1, GeometricMean(whites.Select(w => w.Z)));

        var corrections = new List<ScreenCorrection>();
        for (var i = 0; i < screens.Count; i++)
        {
            var summary = PhotoToneSummary.Of(measured[i])!;
            if (i == reference)
            {
                corrections.Add(new ScreenCorrection(screens[i].Name, CalibrationCurves.Identity, false, summary.Gamma, false, Vec3.One, 1, []));
                continue;
            }

            var toDrive = screens[i].Primaries.XyzToRgb();
            var each = measured[i].Select(r => toDrive * r.White!.Value).Select(d => d * (1 / d.Y)).ToList();
            if (Enumerable.Range(0, 3).Any(c => !(each.Min(d => d[c]) > 0) || each.Max(d => d[c]) / each.Min(d => d[c]) > 1 + MaxWhiteSpread))
            {
                return Refused("The photos of one screen disagree about its white: hold the phone in front of the screen's middle and shoot again.");
            }

            var (now, wanted) = (toDrive * whites[i], toDrive * target);
            if (!(now.Min > 0 && wanted.Min > 0))
            {
                return Refused("The phone's color data does not fit the screen's: the white cannot be matched.");
            }

            var drive = wanted.DivideBy(now);
            drive *= 1 / drive.Max;
            var share = screens[i].Primaries.PrimaryLuminances();
            var light = share.Scale(now);
            var notes = new List<string>();
            var steady = summary.Steady == true;
            if (!steady)
            {
                notes.Add("Its photos disagree about the mid-tones, so only its white is corrected.");
            }

            var tone = steady && Math.Abs(summary.Gamma - TargetGamma) > GammaTolerance;
            corrections.Add(new ScreenCorrection(screens[i].Name, Curves(Response(measured[i]), drive, tone), true, summary.Gamma, tone, drive,
                light.Dot(drive) / light.Sum, notes));
        }

        return new ScreenMatchPlan(corrections, []);
    }

    /// <summary>For every code and channel: the code at which the screen gives that channel's share of the wanted light.</summary>
    private static CalibrationCurves Curves(ChannelCurve response, Vec3 drive, bool tone)
    {
        double[] Channel(double kept) => [.. Enumerable.Range(0, 256).Select(code =>
        {
            var wanted = tone ? Math.Pow(code / 255.0, TargetGamma) : response.Evaluate(code);
            return code == 0 ? 0 : code == 255 && kept >= 1 ? 255 : response.Inverse(kept * wanted);
        })];

        return new CalibrationCurves(Channel(drive.X), Channel(drive.Y), Channel(drive.Z));
    }

    /// <summary>The screen's own tone: the middle of its photos at each level.</summary>
    private static ChannelCurve Response(List<PhotoToneResult> photos) =>
        new(photos.SelectMany(p => p.Levels).GroupBy(l => l.Fraction).Select(g => (Median(g.Select(l => l.Code)), g.Key)), 0);

    private static Vec3 Middle(List<Vec3> values) => new(Median(values.Select(v => v.X)), Median(values.Select(v => v.Y)), Median(values.Select(v => v.Z)));

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }

    private static double GeometricMean(IEnumerable<double> values) => Math.Exp(values.Average(Math.Log));

    private static ScreenMatchPlan Refused(string reason) => new([], [reason]);
}
