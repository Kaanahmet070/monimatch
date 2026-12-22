using System.Globalization;
using SoftCal.Core.Analysis;
using SoftCal.Core.Color;
using SoftCal.Core.ToneCurves;

namespace SoftCal.Imaging;

/// <summary>
/// One level of the tone card as measured: the gray code that gives <see cref="Fraction"/> of the black-to-white light
/// (matched in the photo's luma), the code at which each camera channel matched, the gray's balance there and its noise.
/// </summary>
/// <param name="Balance">Red, green and blue at that gray, each relative to its own white, divided by their average:
/// (1, 1, 1) means the gray has the same tint as white.</param>
/// <param name="Uncertainty">One standard deviation of the balance, from the photo's noise.</param>
/// <param name="Tint">A name for the tint, or null when it is within 2 % and within the noise.</param>
public sealed record PhotoToneLevel(double Fraction, double Code, double CodeError, Vec3 ChannelCodes, Vec3 Balance, double Uncertainty, string? Tint);

/// <summary>The range a value lies in when the phone's processing is not known.</summary>
public readonly record struct ValueRange(double Low, double High)
{
    public bool Contains(double value) => value >= Low && value <= High;
}

/// <summary>
/// The screen's tone curve and gray balance from one photo of the <see cref="ToneCard"/>. <see cref="Status"/> is
/// <c>measured_relative</c> (a linear photo), <c>estimated</c> (a processed one) or <c>unavailable</c>; the values are
/// relative to the screen's own white and black, never absolute. <see cref="Problems"/> say why a result is unavailable,
/// <see cref="Notes"/> what to keep in mind; both are English sentences (shown translated, K7).
/// <see cref="EffectiveGammaRange"/> is set for a processed photo: where the photo resolves the lines, the phone's
/// unknown curve moves the match, and the range is what plausible curves give.
/// </summary>
public sealed record PhotoToneResult(
    string Status,
    IReadOnlyList<PhotoToneLevel> Levels,
    double? EffectiveGamma,
    double? LogLogSlope,
    Vec3? HalfLightCodes,
    string? MidGrayTint,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Notes,
    ValueRange? EffectiveGammaRange = null)
{
    /// <summary>The card's white in the color space the phone's raw photos share (<see cref="PhotoImage.ToCommonColor"/>):
    /// for comparing screens photographed with the same phone, never an absolute color. Null for a processed photo.</summary>
    public Vec3? White { get; init; }

    public bool HasResult => EffectiveGamma is not null;
}

/// <summary>Works out a screen's tone curve and gray balance from a <see cref="CardReading"/> of the <see cref="ToneCard"/>.</summary>
public static class PhotoTone
{
    /// <summary>When the first and last line patch of a row differ by more than this (relative), the phone was well off the
    /// screen's middle. Each gray still has its own reference, but some panels show grays differently from the side.</summary>
    public const double MaxSideDifference = 0.2;

    /// <summary>The note for a photo taken from the side.</summary>
    public const string SideNote = "One side of the screen looks much brighter than the other: hold the phone in front of the screen's middle.";

    /// <summary>The note on every result from a processed photo.</summary>
    public const string ProcessedNote = "The photo was processed by the phone, so these values are an estimate.";

    private const double TintTolerance = 0.02;

    private static readonly Vec3 Luma = new(0.2126, 0.7152, 0.0722);

    /// <summary>Power-law camera curves tried besides sRGB on a processed photo, to bound what its unknown curve does.</summary>
    private static readonly double[] OtherCurves = [1.8, 2.8];

    /// <summary>
    /// Reads the tone card from a photo and analyses it. A processed photo is also read through other plausible camera
    /// curves (powers <c>1.8</c> and <c>2.8</c> besides sRGB): the photo resolves the lines, so averaging their rows
    /// needs the phone's curve, which is not known; the gammas they give become <see cref="PhotoToneResult.EffectiveGammaRange"/>.
    /// </summary>
    public static PhotoToneResult Measure(PhotoImage image, PhotoCard card, PhotoSuitability suitability, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        var reading = CardReader.Read(image, card, cancel);
        var central = Analyze(reading, suitability);
        if (central.HasResult && image.ToCommonColor is { } common && reading.Patches.FirstOrDefault(p => p.Name == ToneCard.WhiteName) is { } white)
        {
            central = central with { White = common * new Vec3(white.Mean.R, white.Mean.G, white.Mean.B) };
        }

        if (image.Encoding != PhotoEncoding.DisplayReferred || central.EffectiveGamma is not { } gamma)
        {
            return central;
        }

        var gammas = new List<double> { gamma };
        foreach (var exponent in OtherCurves)
        {
            var other = Analyze(CardReader.Read(image, card, v => Math.Pow(Math.Max(v, 0), exponent), cancel), suitability);
            if (other.EffectiveGamma is { } g)
            {
                gammas.Add(g);
            }
        }

        var range = new ValueRange(gammas.Min(), gammas.Max());
        return central with
        {
            EffectiveGammaRange = range,
            Notes = [.. central.Notes, F($"The phone's processing is not known: the gamma is {gamma:0.00} if the phone follows the sRGB curve, and between {range.Low:0.00} and {range.High:0.00} for other usual curves; a strongly processed photo can be further off. A ProRAW photo measures it.")],
        };
    }

    /// <summary>
    /// Measures a photo of whichever of these cards it shows (each screen's card has its own number), so photos of
    /// several screens can come in any order. Index −1 when it shows none of them; the result then says why.
    /// </summary>
    public static (int Index, PhotoToneResult Result) MeasureAny(PhotoImage image, IReadOnlyList<PhotoCard> cards, PhotoSuitability suitability, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentOutOfRangeException.ThrowIfZero(cards.Count, nameof(cards));
        CardReading? first = null;
        for (var i = 0; i < cards.Count; i++)
        {
            var reading = CardReader.Read(image, cards[i], cancel);
            if (reading.Id == cards[i].Id)
            {
                return (i, Measure(image, cards[i], suitability, cancel));
            }

            first ??= reading;
        }

        return (-1, Unavailable(first!.Problems));
    }

    public static PhotoToneResult Analyze(CardReading reading, PhotoSuitability suitability)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (!reading.Usable)
        {
            return Unavailable(reading.Problems.Count > 0 ? reading.Problems : ["The card could not be read."]);
        }

        if (suitability == PhotoSuitability.Rejected)
        {
            return Unavailable(["The photo cannot be used for measuring."]);
        }

        var byName = reading.Patches.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var problems = new List<string>();
        var notes = new List<string>();
        var matched = new List<(ToneLevel Level, double Code, double Error, Vec3 Channels, Vec3 ChannelErrors)>();
        foreach (var level in ToneCard.Levels)
        {
            if (Enumerable.Range(0, level.Candidates.Count + 1).Any(i => !byName.ContainsKey(level.LinesName(i))) ||
                level.Candidates.Any(c => !byName.ContainsKey(level.GrayName(c))))
            {
                return Unavailable(["This is not a photo of the tone card."]);
            }

            var share = Percent(level.Fraction);
            var lines = Enumerable.Range(0, level.Candidates.Count + 1).Select(i => byName[level.LinesName(i)]).ToList();
            var (leftLight, rightLight) = (Value(lines[0].Mean, 3), Value(lines[^1].Mean, 3));
            if (Math.Abs(leftLight - rightLight) > MaxSideDifference * (leftLight + rightLight) / 2 && !notes.Contains(SideNote))
            {
                notes.Add(SideNote);
            }

            // Each gray is compared with the light of the two line patches beside it, so light that differs across the
            // screen (viewing angle, the panel's own unevenness, the lens) cancels.
            var grays = level.Candidates.Select((c, i) => (Code: (double)c, Patch: byName[level.GrayName(c)], Left: lines[i], Right: lines[i + 1])).ToList();
            var codes = new double[4];
            var errors = new double[4];
            string? miss = null;
            for (var channel = 0; channel < 4 && miss is null; channel++)
            {
                const double target = 1;
                var lineError = LineError([.. lines.Select(l => Value(l.Mean, channel))]);
                var table = grays.Select(g =>
                {
                    var reference = (Value(g.Left.Mean, channel) + Value(g.Right.Mean, channel)) / 2;
                    var refError = lineError / Math.Sqrt(2);
                    var value = Value(g.Patch.Mean, channel) / reference;
                    return (g.Code, Value: value, Error: Math.Sqrt(Square(Error(g.Patch, channel)) + Square(value * refError)) / reference);
                }).ToList();
                if (target < table[0].Value)
                {
                    miss = F($"At {share} of white's light the screen is brighter than the card's grays reach (its gamma is below {ToneCard.LowestGamma:0.0} there).");
                }
                else if (target > table[^1].Value)
                {
                    miss = F($"At {share} of white's light the screen is darker than the card's grays reach (its gamma is above {ToneCard.HighestGamma:0.0} there).");
                }
                else if (Match(table, target) is { } m)
                {
                    (codes[channel], errors[channel]) = m;
                }
                else
                {
                    miss = F($"At {share} of white's light the grays do not grow steadily brighter in the photo: retake it.");
                }
            }

            if (miss is not null)
            {
                problems.Add(miss);
                continue;
            }

            matched.Add((level, codes[3], errors[3], new Vec3(codes[0], codes[1], codes[2]), new Vec3(errors[0], errors[1], errors[2])));
        }

        if (matched.Count == 0 || matched[0].Level != ToneCard.Levels[0])
        {
            problems.Insert(0, "The half-light level could not be measured, so there is no gamma.");
            return new PhotoToneResult("unavailable", [], null, null, null, null, problems, notes);
        }

        // The gray curve, white on top, falling with the level; it must fall steadily.
        var curve = matched.Select(m => (m.Code, m.Level.Fraction)).Prepend((Code: 255.0, Fraction: 1.0)).ToList();
        for (var i = 1; i < curve.Count; i++)
        {
            if (!(curve[i].Code < curve[i - 1].Code))
            {
                problems.Insert(0, "The measured grays do not get darker level by level: retake the photo.");
                return new PhotoToneResult("unavailable", [], null, null, null, null, problems, notes);
            }
        }

        var levels = new List<PhotoToneLevel>(matched.Count);
        for (var i = 0; i < matched.Count; i++)
        {
            var (level, code, error, channels, channelErrors) = matched[i];

            // Each channel gives the level's light at its own code; at the gray's code it gives (code / m_c)^γ times
            // that, γ being the curve's local log-log slope.
            var (upper, lower) = (curve[i], i + 2 < curve.Count ? curve[i + 2] : curve[i + 1]);
            var gamma = Math.Log(upper.Fraction / lower.Fraction) / Math.Log(upper.Code / lower.Code);
            if (!(double.IsFinite(gamma) && gamma > 0))
            {
                gamma = Math.Log(level.Fraction) / Math.Log(code / 255);
            }

            var light = channels.Map(m => level.Fraction * Math.Pow(code / m, gamma));
            var balance = light / (light.Sum / 3);
            var relative = channelErrors.DivideBy(channels) * gamma;
            var uncertainty = Math.Sqrt(relative.Scale(relative).Max);
            levels.Add(new PhotoToneLevel(level.Fraction, code, error, channels, balance, uncertainty,
                DisplayAnalysis.Tint(balance, Math.Max(TintTolerance, 2 * uncertainty))));
        }

        var measured = new MeasuredCurve(
            [0, .. levels.Select(l => l.Code / 255).Reverse(), 1],
            [0, .. levels.Select(l => l.Fraction).Reverse(), 1]);
        if (suitability == PhotoSuitability.EstimateOnly)
        {
            notes.Add(ProcessedNote);
        }

        return new PhotoToneResult(
            suitability == PhotoSuitability.Measurable ? "measured_relative" : "estimated",
            levels,
            GammaAnalysis.EffectiveGamma(measured),
            GammaAnalysis.LogLogSlope(levels.Select(l => (l.Code / 255, l.Fraction))),
            levels[0].ChannelCodes,
            levels[0].Tint,
            problems,
            notes);
    }

    /// <summary>The code at which the grays' value reaches <paramref name="target"/>, interpolated in log value against
    /// log code (a power law is then a straight line), and its standard error.</summary>
    private static (double Code, double Error)? Match(List<(double Code, double Value, double Error)> table, double target)
    {
        for (var k = 0; k + 1 < table.Count; k++)
        {
            var (a, b) = (table[k], table[k + 1]);
            if (!(target >= a.Value && target <= b.Value && b.Value > a.Value))
            {
                continue;
            }

            var code = a.Value > 0
                ? Math.Exp(Math.Log(a.Code) + (Math.Log(target / a.Value) / Math.Log(b.Value / a.Value) * Math.Log(b.Code / a.Code)))
                : a.Code + ((target - a.Value) / (b.Value - a.Value) * (b.Code - a.Code));
            var slope = (b.Value - a.Value) / (b.Code - a.Code);
            var error = Math.Max(a.Error, b.Error) / slope;
            return (code, error);
        }

        return null;
    }

    /// <summary>Channel 0–2 is red, green, blue; 3 is luma.</summary>
    private static double Value(Rgb rgb, int channel) => channel switch
    {
        0 => rgb.R,
        1 => rgb.G,
        2 => rgb.B,
        _ => (Luma.X * rgb.R) + (Luma.Y * rgb.G) + (Luma.Z * rgb.B),
    };

    /// <summary>
    /// The error of one line patch's mean, from how far the row's line patches stray from a smooth course (their third
    /// differences, which a parabola does not disturb). The spread of a line patch's pixels is the lines themselves, not
    /// noise, so it cannot tell.
    /// </summary>
    private static double LineError(double[] lines)
    {
        var third = Enumerable.Range(0, lines.Length - 3).Select(i => lines[i] - (3 * lines[i + 1]) + (3 * lines[i + 2]) - lines[i + 3]);
        return Math.Sqrt(third.Average(Square) / 20);
    }

    /// <summary>Standard error of a plain patch's mean in a channel.</summary>
    private static double Error(PatchReading patch, int channel)
    {
        var n = Math.Sqrt(patch.Samples);
        return channel < 3
            ? Value(patch.Spread, channel) / n
            : Math.Sqrt(Square(Luma.X * patch.Spread.R) + Square(Luma.Y * patch.Spread.G) + Square(Luma.Z * patch.Spread.B)) / n;
    }

    private static double Square(double v) => v * v;

    private static PhotoToneResult Unavailable(IReadOnlyList<string> problems) => new("unavailable", [], null, null, null, null, problems, []);

    private static string Percent(double fraction) => string.Create(CultureInfo.InvariantCulture, $"{fraction * 100:0.#} %");

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
