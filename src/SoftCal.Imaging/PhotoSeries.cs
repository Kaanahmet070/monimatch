using System.Globalization;

namespace SoftCal.Imaging;

/// <summary>
/// A series of shots of the patterns must be taken alike: same phone and lens, same exposure, ISO and aperture, a fixed
/// white balance. Otherwise grays from different shots cannot be compared. The sentences are English (shown translated).
/// </summary>
public static class PhotoSeries
{
    /// <summary>Exposure or ISO differing by more than this fraction means the phone re-exposed between shots.</summary>
    public const double Tolerance = 0.01;

    /// <summary>What differs between the shots; empty when they were taken alike.</summary>
    public static IReadOnlyList<string> Differences(IReadOnlyList<PhotoInspection> shots)
    {
        ArgumentNullException.ThrowIfNull(shots);
        var usable = shots.Where(s => s.Suitability != PhotoSuitability.Rejected).ToList();
        var problems = new List<string>();
        if (usable.Count < 2)
        {
            return problems;
        }

        if (usable.Select(s => s.Format).Distinct().Count() > 1)
        {
            problems.Add("The shots are in different formats: take them all in the same one.");
        }

        if (usable.Select(s => $"{s.Capture.Make}|{s.Capture.Model}").Distinct().Count() > 1)
        {
            problems.Add("The shots come from different cameras.");
        }

        if (usable.Select(s => s.Capture.FocalLengthMm).Distinct().Count() > 1 || usable.Select(s => s.Capture.Lens).Distinct().Count() > 1)
        {
            problems.Add("The shots were taken with different lenses or zoom: keep the same one (1×).");
        }

        Compare(usable.Select(s => s.Capture.ExposureSeconds), problems, "The exposure time changed between shots ({0}): lock the exposure (AE/AF lock).", v => Seconds(v));
        Compare(usable.Select(s => s.Capture.Iso), problems, "The ISO changed between shots ({0}): lock the exposure (AE/AF lock).", v => v.ToString("0", CultureInfo.InvariantCulture));
        Compare(usable.Select(s => s.Capture.FNumber), problems, "The aperture changed between shots ({0}).", v => "f/" + v.ToString("0.0", CultureInfo.InvariantCulture));

        if (usable.Any(s => s.Capture.ManualWhiteBalance == false))
        {
            problems.Add("The white balance was automatic: gray balance between shots is only an estimate.");
        }

        return problems;
    }

    private static void Compare(IEnumerable<double?> values, List<string> problems, string sentence, Func<double, string> show)
    {
        var known = values.Where(v => v is not null).Select(v => v!.Value).ToList();
        if (known.Count < 2)
        {
            return;
        }

        var (min, max) = (known.Min(), known.Max());
        if (min > 0 && (max - min) / min > Tolerance)
        {
            problems.Add(string.Format(CultureInfo.InvariantCulture, sentence, $"{show(min)} – {show(max)}"));
        }
    }

    /// <summary>"1/120 s" for short exposures, "0.5 s" for long ones.</summary>
    public static string Seconds(double seconds) => seconds is > 0 and < 0.5
        ? string.Create(CultureInfo.InvariantCulture, $"1/{1 / seconds:0} s")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.###} s");
}
