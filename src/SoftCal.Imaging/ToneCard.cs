using System.Globalization;

namespace SoftCal.Imaging;

/// <summary>
/// One level of the tone card: white lines on black that give <see cref="Fraction"/> of the black-to-white light (one lit
/// row in <c>1 + LinesOff</c>), and the solid grays offered as its match.
/// </summary>
public sealed record ToneLevel(double Fraction, int LinesOff, IReadOnlyList<byte> Candidates)
{
    /// <summary>The line patch left of the gray with this index (0–7); index 8 is the one after the last gray.</summary>
    public string LinesName(int index) => string.Create(CultureInfo.InvariantCulture, $"lines 1:{LinesOff} no {index + 1}");

    public string GrayName(byte code) => string.Create(CultureInfo.InvariantCulture, $"gray {code} for 1:{LinesOff}");
}

/// <summary>
/// The card that measures a screen's tone curve and gray balance from one photo. Each row is one level: solid
/// grays, each between two line patches (a screen's middle looks up to half brighter to a camera than its edges, so every
/// gray needs a reference where it stands; K14), spanning the codes a screen with a gamma from <see cref="LowestGamma"/> to <see cref="HighestGamma"/> needs to give that light. The gray
/// that looks like the lines in the photo gives the same light, whatever the camera's curve, so the photo's own
/// processing cancels. The last row holds white and black.
/// </summary>
public static class ToneCard
{
    public const double LowestGamma = 1.6;

    public const double HighestGamma = 3.0;

    public const int CandidatesPerLevel = 8;

    /// <summary>Grays and line patches alternate, lines at both ends.</summary>
    public const int Columns = (2 * CandidatesPerLevel) + 1;

    public const string WhiteName = "white";

    public const string BlackName = "black";

    /// <summary>Half, a quarter, an eighth and a sixteenth of the light: from mid-tones into the shadows.</summary>
    public static IReadOnlyList<ToneLevel> Levels { get; } = [Level(1), Level(3), Level(7), Level(15)];

    /// <summary>The tone card for a screen of <paramref name="width"/> × <paramref name="height"/> pixels.</summary>
    public static PhotoCard Create(int width, int height, int id)
    {
        var patches = new List<(string, PatchFill)>();
        foreach (var level in Levels)
        {
            patches.Add((level.LinesName(0), PatchFill.GrayLines(255, 1, level.LinesOff)));
            for (var i = 0; i < level.Candidates.Count; i++)
            {
                patches.Add((level.GrayName(level.Candidates[i]), PatchFill.Gray(level.Candidates[i])));
                patches.Add((level.LinesName(i + 1), PatchFill.GrayLines(255, 1, level.LinesOff)));
            }
        }

        patches.Add((WhiteName, PatchFill.Gray(255)));
        patches.Add((BlackName, PatchFill.Gray(0)));
        return PhotoCard.Create(width, height, id, patches, Columns);
    }

    private static ToneLevel Level(int linesOff)
    {
        var fraction = 1.0 / (1 + linesOff);
        var low = Math.Log(255 * Math.Pow(fraction, 1 / LowestGamma));
        var high = Math.Log(255 * Math.Pow(fraction, 1 / HighestGamma));
        var codes = Enumerable.Range(0, CandidatesPerLevel)
            .Select(i => (byte)Math.Round(Math.Exp(low + ((high - low) * i / (CandidatesPerLevel - 1)))))
            .ToList();
        if (codes.Distinct().Count() != codes.Count)
        {
            throw new InvalidOperationException("The tone card's grays must differ.");
        }

        return new ToneLevel(fraction, linesOff, codes);
    }
}
