using System.Globalization;

namespace SoftCal.Imaging;

/// <summary>Red, green and blue as read from a photo, as light (0–1): see <see cref="CardReader"/> for how a processed
/// photo's pixels are brought back to light.</summary>
public readonly record struct Rgb(double R, double G, double B)
{
    public double Average => (R + G + B) / 3;
}

/// <summary>
/// One patch as read from a photo: how many pixels were sampled from its middle, their trimmed mean (10 % cut at each
/// end; line patches keep every pixel), median and spread (standard deviation of the kept pixels), the share of sampled pixels that were clipped, and how
/// much the means of its four quarters differ (relative to the mean: glare or a gradient across it).
/// </summary>
public sealed record PatchReading(string Name, PatchFill Fill, int Samples, Rgb Mean, Rgb Median, Rgb Spread, double ClippedFraction, double Unevenness, double Spot = 0);

/// <summary>
/// What was read from a photo of a card. <see cref="Found"/> is false when the card could not be located; then there are
/// no patches. <see cref="QuarterTurns"/> is how the card lies in the picture (0 upright, 1 turned a quarter clockwise…).
/// <see cref="Problems"/> are English sentences (shown translated, K7); a reading with problems is not to be trusted.
/// </summary>
public sealed record CardReading(
    bool Found,
    int? Id,
    int QuarterTurns,
    double ModulePixels,
    IReadOnlyList<PatchReading> Patches,
    IReadOnlyList<string> Problems)
{
    public bool Usable => Found && Problems.Count == 0;
}

/// <summary>
/// Locates a <see cref="PhotoCard"/> in a photo and reads its identity and patches. A linear photo's pixels are light as
/// they are. A processed photo's pixels are first taken through the inverse sRGB curve, pixel by pixel, so that
/// averaging the rows of a line patch averages light (averaging the processed values would not, where the photo
/// resolves the lines); the phone's real curve differs, but only by the curvature that is left, a second-order error.
/// </summary>
public static class CardReader
{
    /// <summary>A patch whose mean is uncertain by more than this (standard error relative to the mean) is refused.</summary>
    public const double MaxRelativeError = 0.005;

    /// <summary>
    /// A patch whose quarters' means differ by more than this (relative to the mean) has glare: a reflection or a bright
    /// spot. Line patches are judged only this way: they alias into moiré in a photo, so their pixels spread widely
    /// while their mean holds. A smooth fall-off of light across the screen is allowed: real panels and the camera's
    /// lens give a few per cent per patch (up to 10 % in the first real ProRAW photos, 2026-12-17), and the tone
    /// analysis compares each gray with the line patches beside it, so such a fall-off cancels.
    /// </summary>
    public const double MaxUnevenness = 0.15;

    /// <summary>
    /// A plain patch whose 3 × 3 grid strays from a plane by more than this (relative to its mean) has a reflection or a
    /// bright spot on it. In the first real ProRAW photos (two screens) no patch went past 0.008; a lamp's reflection over
    /// a patch in a synthetic photo gives 0.045.
    /// </summary>
    public const double MaxSpot = 0.02;

    /// <summary>Only the middle of each patch is sampled: edges blur into the neighbours.</summary>
    private const double Inset = 0.2;

    public static CardReading Read(PhotoImage image, PhotoCard card, CancellationToken cancel = default) =>
        Read(image, card, null, cancel);

    /// <summary>Reads the card taking a processed photo's pixels back to light through <paramref name="toLight"/>
    /// instead of the inverse sRGB curve (ignored for a linear photo).</summary>
    public static CardReading Read(PhotoImage image, PhotoCard card, Func<double, double>? toLight, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(card);
        var marks = MarkFinder.Find(image, cancel);
        var corners = PickCorners(marks);
        if (corners is null)
        {
            return NotFound(marks.Count(m => m.Hits >= 3) switch
            {
                0 => "The card's corner marks were not found: the whole screen must be in the picture, sharp and not too small.",
                var n and < 4 => F($"Only {n} of the card's 4 corner marks were found: the whole screen must be in the picture."),
                _ => "The card's corner marks could not be told apart from the rest of the picture.",
            });
        }

        return ReadAt(image, card, corners, toLight, cancel);
    }

    /// <summary>
    /// Reads several screens' cards from one photo that shows them all, in the order given; null for a card that is not
    /// in it. Every four marks that could frame a card are tried, and the card's number tells which ones do.
    /// </summary>
    public static IReadOnlyList<CardReading?> ReadTogether(PhotoImage image, IReadOnlyList<PhotoCard> cards, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(cards);
        var marks = MarkFinder.Find(image, cancel).Where(m => m.Hits >= 3).OrderByDescending(m => m.Hits).Take(4 * (cards.Count + 2)).ToList();
        var found = new (FoundMark[]? Corners, double Contrast)[cards.Count];
        for (var a = 0; a < marks.Count; a++)
        {
            cancel.ThrowIfCancellationRequested();
            for (var b = a + 1; b < marks.Count; b++)
            {
                for (var c = b + 1; c < marks.Count; c++)
                {
                    for (var d = c + 1; d < marks.Count; d++)
                    {
                        var four = Clockwise([marks[a], marks[b], marks[c], marks[d]]);
                        if (!Convex(four))
                        {
                            continue;
                        }

                        for (var i = 0; i < cards.Count; i++)
                        {
                            if (Frames(four, cards[i]) && Orient(image, cards[i], four) is { Mapping: { } mapping } way
                                && way.Contrast > found[i].Contrast && Identity(image, mapping, cards[i]).Id == cards[i].Id)
                            {
                                found[i] = (four, way.Contrast);
                            }
                        }
                    }
                }
            }
        }

        return [.. cards.Select((card, i) => found[i].Corners is { } corners ? ReadAt(image, card, corners, null, cancel) : null)];
    }

    /// <summary>Whether four marks lie as far apart, in their own modules, as this card's do (seen at an angle).</summary>
    private static bool Frames(FoundMark[] q, PhotoCard card)
    {
        if (q.Max(m => m.Module) > 2 * q.Min(m => m.Module))
        {
            return false;
        }

        var module = q.Average(m => m.Module);
        double Side(int a, int b) => double.Hypot(q[a].X - q[b].X, q[a].Y - q[b].Y) / module;
        double one = (Side(0, 1) + Side(2, 3)) / 2, other = (Side(1, 2) + Side(3, 0)) / 2;
        double width = (card.Width / (double)card.Module) - 11, height = (card.Height / (double)card.Module) - 11;
        return Math.Max(one, other) / width is > 0.6 and < 1.5 && Math.Min(one, other) / height is > 0.6 and < 1.5;
    }

    private static (int? Id, double Light, double Dark) Identity(PhotoImage image, Homography mapping, PhotoCard card)
    {
        var light = Sample(image, mapping, card.OrientationSpots[0], 0.5 * card.Module);
        var dark = card.OrientationSpots.Skip(1).Select(s => Sample(image, mapping, s, 0.5 * card.Module)).Average();
        var bits = card.IdentityCells.Select(c => Sample(image, mapping, (c.X + card.Module, c.Y + card.Module), 0.5 * card.Module) > (light + dark) / 2).ToList();
        return (PhotoCard.IdentityFromBits(bits), light, dark);
    }

    private static CardReading ReadAt(PhotoImage image, PhotoCard card, FoundMark[] corners, Func<double, double>? toLight, CancellationToken cancel)
    {
        var (mapping, turns, contrast) = Orient(image, card, corners);
        if (mapping is null)
        {
            return NotFound("The card's corners do not form a usable shape.");
        }

        var module = corners.Average(c => c.Module);
        var problems = new List<string>();
        var (id, light, dark) = Identity(image, mapping, card);
        if (!(contrast > 0.3 * light) || !(light > 2 * dark))
        {
            problems.Add("The card's orientation mark is unclear (too little contrast between light and dark).");
        }

        if (id is null)
        {
            problems.Add("The card's number could not be read.");
        }
        else if (id != card.Id)
        {
            problems.Add(F($"This is a photo of card {id}, not of card {card.Id}."));
        }

        var patches = new List<PatchReading>();
        foreach (var patch in card.Patches)
        {
            cancel.ThrowIfCancellationRequested();
            var reading = ReadPatch(image, mapping, patch, image.Encoding == PhotoEncoding.DisplayReferred ? toLight ?? SrgbCurve.Exact : null);
            if (reading is null)
            {
                problems.Add(F($"The patch '{patch.Name}' is outside the picture or too small in it."));
                continue;
            }

            if (reading.ClippedFraction > 0)
            {
                problems.Add(F($"The patch '{patch.Name}' is clipped (too bright for the exposure): lower the exposure."));
            }

            var spread = Math.Max(reading.Spread.R, Math.Max(reading.Spread.G, reading.Spread.B));
            var bright = reading.Mean.Average > 0.02;

            // A ninth of a small, noisy patch strays from the plane by its noise alone: allow three standard errors.
            var cellNoise = 3 * spread / Math.Sqrt(reading.Samples / 9.0) / reading.Mean.Average;
            if (bright && (reading.Unevenness > MaxUnevenness || reading.Spot > MaxSpot + cellNoise))
            {
                problems.Add(F($"The patch '{patch.Name}' is brighter on one side: keep glare and reflections off the screen."));
            }
            else if (bright && !patch.Fill.IsLines && spread / Math.Sqrt(reading.Samples) > MaxRelativeError * reading.Mean.Average)
            {
                problems.Add(F($"The patch '{patch.Name}' is too small or too noisy in the picture to measure: move the phone closer."));
            }

            patches.Add(reading);
        }

        return new CardReading(true, id, turns, module, patches, problems);
    }

    /// <summary>The four marks that frame the card: the largest convex quadrilateral among the strongest marks of similar size.</summary>
    private static FoundMark[]? PickCorners(IReadOnlyList<FoundMark> marks)
    {
        var strong = marks.Where(m => m.Hits >= 3).OrderByDescending(m => m.Hits).Take(8).ToList();
        if (strong.Count < 4)
        {
            return null;
        }

        FoundMark[]? best = null;
        var bestArea = 0.0;
        for (var a = 0; a < strong.Count; a++)
        {
            for (var b = a + 1; b < strong.Count; b++)
            {
                for (var c = b + 1; c < strong.Count; c++)
                {
                    for (var d = c + 1; d < strong.Count; d++)
                    {
                        var four = Clockwise([strong[a], strong[b], strong[c], strong[d]]);
                        var modules = four.Select(m => m.Module).ToList();
                        if (modules.Max() > 2 * modules.Min() || !Convex(four))
                        {
                            continue;
                        }

                        var area = Area(four);
                        if (area > bestArea)
                        {
                            (best, bestArea) = (four, area);
                        }
                    }
                }
            }
        }

        return best;
    }

    /// <summary>Clockwise on screen (y down), starting from the mark nearest the picture's top-left.</summary>
    private static FoundMark[] Clockwise(FoundMark[] four)
    {
        double cx = four.Average(m => m.X), cy = four.Average(m => m.Y);
        var sorted = four.OrderBy(m => Math.Atan2(m.Y - cy, m.X - cx)).ToList();
        var first = sorted.IndexOf(sorted.MinBy(m => m.X + m.Y)!);
        return [.. Enumerable.Range(0, 4).Select(i => sorted[(first + i) % 4])];
    }

    private static bool Convex(FoundMark[] q)
    {
        var sign = 0;
        for (var i = 0; i < 4; i++)
        {
            FoundMark a = q[i], b = q[(i + 1) % 4], c = q[(i + 2) % 4];
            var cross = ((b.X - a.X) * (c.Y - b.Y)) - ((b.Y - a.Y) * (c.X - b.X));
            var s = Math.Sign(cross);
            if (s == 0 || (sign != 0 && s != sign))
            {
                return false;
            }

            sign = s;
        }

        return true;
    }

    private static double Area(FoundMark[] q) =>
        Math.Abs(Enumerable.Range(0, 4).Sum(i => (q[i].X * q[(i + 1) % 4].Y) - (q[(i + 1) % 4].X * q[i].Y))) / 2;

    /// <summary>
    /// Tries the four ways the card can lie (which found mark is its top-left) and keeps the one where the lit
    /// orientation spot is brightest against the three dark ones.
    /// </summary>
    private static (Homography? Mapping, int Turns, double Contrast) Orient(PhotoImage image, PhotoCard card, FoundMark[] corners)
    {
        var centers = card.MarkCenters;
        (Homography? Mapping, int Turns, double Score) best = (null, 0, double.NegativeInfinity);
        var second = double.NegativeInfinity;
        // The card's long edges are the quadrilateral's long edges: that leaves two ways it can lie (k and k + 2).
        double Edge(int a, int b) => double.Hypot(corners[a].X - corners[b].X, corners[a].Y - corners[b].Y);
        var topIsLong = Edge(0, 1) + Edge(2, 3) >= Edge(1, 2) + Edge(3, 0);
        var cardIsWide = card.Width >= card.Height;
        foreach (var k in topIsLong == cardIsWide ? new[] { 0, 2 } : [1, 3])
        {
            var to = Enumerable.Range(0, 4).Select(i => (corners[(i + k) % 4].X, corners[(i + k) % 4].Y)).ToList();
            if (Homography.Fit(centers, to) is not { } h)
            {
                continue;
            }

            var spots = card.OrientationSpots.Select(s => Sample(image, h, s, 0.5 * card.Module)).ToList();
            var score = spots[0] - spots.Skip(1).Average();
            if (double.IsNaN(score))
            {
                continue;
            }

            if (score > best.Score)
            {
                second = best.Score;
                best = (h, k, score);
            }
            else if (score > second)
            {
                second = score;
            }
        }

        // The card's top-left mark is the photo's k-th mark clockwise from its top-left: the card is turned k quarters
        // clockwise. Contrast: how much better the best way fits than the next best.
        return (best.Mapping, best.Turns, best.Score - (double.IsFinite(second) ? second : 0));
    }

    /// <summary>The mean brightness around a card point (a square of the given half-size, card pixels); NaN if outside.</summary>
    private static double Sample(PhotoImage image, Homography h, (double X, double Y) at, double half)
    {
        double sum = 0;
        var n = 0;
        for (var j = -2; j <= 2; j++)
        {
            for (var i = -2; i <= 2; i++)
            {
                var (x, y) = h.Map(at.X + (i * half / 2), at.Y + (j * half / 2));
                var (px, py) = ((int)Math.Round(x), (int)Math.Round(y));
                if (px < 0 || py < 0 || px >= image.Width || py >= image.Height)
                {
                    return double.NaN;
                }

                var (r, g, b) = image[px, py];
                sum += (r + g + b) / 3;
                n++;
            }
        }

        return sum / n;
    }

    /// <summary>
    /// Reads every photo pixel whose centre falls in the middle of the patch (each pixel once): sparse sampling would beat
    /// against the moiré of line patches and bias their mean. Very large patches are read on a regular stride.
    /// </summary>
    private static PatchReading? ReadPatch(PhotoImage image, Homography h, CardPatch patch, Func<double, double>? toLight)
    {
        double x0 = patch.X + (Inset * patch.Width), x1 = patch.X + ((1 - Inset) * patch.Width);
        double y0 = patch.Y + (Inset * patch.Height), y1 = patch.Y + ((1 - Inset) * patch.Height);
        if (patch.Fill.IsLines)
        {
            // A whole, even number of line periods, starting on a lit row: any other window holds the wrong share of
            // lit rows (4 % off for 1:3 lines over 73 rows), and an odd count would make its halves differ.
            var period = patch.Fill.LinesOn + patch.Fill.LinesOff;
            var periods = (int)((1 - (2 * Inset)) * patch.Height / period);
            periods = Math.Min(Math.Max(2, periods - (periods % 2)), patch.Height / period);
            if (periods < 2)
            {
                return null;
            }

            y0 = patch.Y + (period * ((patch.Height - (periods * period)) / 2 / period));

            // Its edges fall in the middle of the dark rows, where half a photo pixel more or less changes nothing. On a
            // lit row it would: at a slight tilt, a patch of few lit rows read up to an eighth of its light too much.
            if (y0 - patch.Y >= patch.Fill.LinesOff / 2)
            {
                y0 -= patch.Fill.LinesOff / 2;
            }

            y1 = y0 + (periods * period);
        }

        (double X, double Y)[] card = [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];
        var photo = card.Select(c => h.Map(c.X, c.Y)).ToArray();
        if (photo.Any(c => !double.IsFinite(c.X) || !double.IsFinite(c.Y) || c.X < 0 || c.Y < 0 || c.X > image.Width - 1 || c.Y > image.Height - 1))
        {
            return null;
        }

        if (Homography.Fit(photo, card) is not { } back)
        {
            return null;
        }

        int left = (int)Math.Floor(photo.Min(c => c.X)), right = (int)Math.Ceiling(photo.Max(c => c.X));
        int top = (int)Math.Floor(photo.Min(c => c.Y)), bottom = (int)Math.Ceiling(photo.Max(c => c.Y));
        var stride = Math.Max(1, (int)Math.Sqrt((right - left + 1.0) * (bottom - top + 1.0) / 250_000));
        var r = new List<double>();
        var g = new List<double>();
        var b = new List<double>();
        var clipped = 0;
        var quarterSum = new double[4];
        var quarterCount = new int[4];
        var cellSum = new double[9];
        var cellCount = new int[9];
        double midX = (x0 + x1) / 2, midY = (y0 + y1) / 2;

        for (var py = top; py <= bottom; py += stride)
        {
            for (var px = left; px <= right; px += stride)
            {
                var (cx, cy) = back.Map(px, py);
                if (cx < x0 || cx >= x1 || cy < y0 || cy >= y1)
                {
                    continue;
                }

                double pr, pg, pb;
                (pr, pg, pb) = image[px, py];
                if (toLight is not null)
                {
                    (pr, pg, pb) = (toLight(pr), toLight(pg), toLight(pb));
                }

                r.Add(pr);
                g.Add(pg);
                b.Add(pb);
                clipped += image.IsClipped(px, py) ? 1 : 0;
                var quarter = (cy < midY ? 0 : 2) + (cx < midX ? 0 : 1);
                quarterSum[quarter] += (pr + pg + pb) / 3;
                quarterCount[quarter]++;
                var cell = (Math.Clamp((int)(3 * (cy - y0) / (y1 - y0)), 0, 2) * 3) + Math.Clamp((int)(3 * (cx - x0) / (x1 - x0)), 0, 2);
                cellSum[cell] += (pr + pg + pb) / 3;
                cellCount[cell]++;
            }
        }

        if (r.Count < 16 || quarterCount.Any(n => n == 0))
        {
            return null;
        }

        // Line patches keep every pixel: their moiré is lopsided, and trimming would bias the mean.
        var trim = patch.Fill.IsLines ? 0 : 0.1;
        var (mr, dr, sr) = Stats(r, trim);
        var (mg, dg, sg) = Stats(g, trim);
        var (mb, db, sb) = Stats(b, trim);
        var quarters = Enumerable.Range(0, 4).Select(q => quarterSum[q] / quarterCount[q]).ToList();
        var level = quarters.Average();
        double unevenness;
        if (patch.Fill.IsLines)
        {
            // Left half against right half only: both hold the same rows. A quarter, or a top or bottom half, holds
            // few lit rows, and which photo pixels fall inside it shifts its share of them by several per cent.
            double Half(int a, int b) => (quarterSum[a] + quarterSum[b]) / (quarterCount[a] + quarterCount[b]);
            unevenness = level > 0 ? Math.Abs(Half(0, 2) - Half(1, 3)) / level : 0;
        }
        else
        {
            unevenness = level > 0 ? (quarters.Max() - quarters.Min()) / level : 0;
        }

        // How far a 3 × 3 grid of the patch strays from the plane that fits it best: a smooth fall-off of light is (nearly)
        // a plane, a reflection or bright spot on the patch is not. Line patches alias into moiré and are left out.
        var spot = patch.Fill.IsLines || cellCount.Any(n => n == 0) ? 0 : Spot([.. Enumerable.Range(0, 9).Select(k => cellSum[k] / cellCount[k])]);
        return new PatchReading(patch.Name, patch.Fill, r.Count, new Rgb(mr, mg, mb), new Rgb(dr, dg, db), new Rgb(sr, sg, sb), clipped / (double)r.Count, unevenness, spot);
    }

    /// <summary>The largest distance of a 3 × 3 grid of values (row by row) from their least-squares plane, relative to
    /// their mean.</summary>
    private static double Spot(double[] cells)
    {
        var mean = cells.Average();
        if (!(mean > 0))
        {
            return 0;
        }

        double slopeX = 0, slopeY = 0;
        for (var k = 0; k < 9; k++)
        {
            slopeX += cells[k] * ((k % 3) - 1);
            slopeY += cells[k] * ((k / 3) - 1);
        }

        (slopeX, slopeY) = (slopeX / 6, slopeY / 6);
        return Enumerable.Range(0, 9).Max(k => Math.Abs(cells[k] - (mean + (slopeX * ((k % 3) - 1)) + (slopeY * ((k / 3) - 1))))) / mean;
    }

    /// <summary>Trimmed mean (the given share cut at each end), median and standard deviation of the kept values.</summary>
    private static (double Mean, double Median, double Spread) Stats(List<double> values, double trim)
    {
        values.Sort();
        var n = values.Count;
        var median = n % 2 == 1 ? values[n / 2] : (values[(n / 2) - 1] + values[n / 2]) / 2;
        var cut = (int)(n * trim);
        var kept = values.Skip(cut).Take(n - (2 * cut)).ToList();
        var mean = kept.Average();
        var spread = Math.Sqrt(kept.Sum(v => (v - mean) * (v - mean)) / kept.Count);
        return (mean, median, spread);
    }

    private static CardReading NotFound(string reason) => new(false, null, 0, 0, [], [reason]);

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
