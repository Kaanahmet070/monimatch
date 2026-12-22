namespace SoftCal.Imaging;

/// <summary>
/// Several photos of one screen taken together: the middle of their gammas and how far they differ. Measured photos
/// (linear) count alone when there are any; estimates only otherwise.
/// </summary>
public sealed record PhotoToneSummary(string Status, int Count, double Gamma, double Spread)
{
    /// <summary>Repeat shots whose gammas lie within this of each other agree.</summary>
    public const double Agreement = 0.1;

    /// <summary>Whether repeat shots agree; null with fewer than two.</summary>
    public bool? Steady => Count < 2 ? null : Spread <= Agreement;

    /// <summary>Null when no photo gave a gamma.</summary>
    public static PhotoToneSummary? Of(IEnumerable<PhotoToneResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var group = results.Where(r => r.HasResult).GroupBy(r => r.Status).OrderBy(g => g.Key == "measured_relative" ? 0 : 1).FirstOrDefault();
        if (group is null)
        {
            return null;
        }

        var gammas = group.Select(r => r.EffectiveGamma!.Value).Order().ToList();
        var n = gammas.Count;
        return new PhotoToneSummary(group.Key, n, (gammas[(n - 1) / 2] + gammas[n / 2]) / 2, gammas[^1] - gammas[0]);
    }
}
