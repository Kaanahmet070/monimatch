namespace SoftCal.Imaging;

/// <summary>A corner mark found in a photo: its centre and the size of one module, in image pixels.</summary>
internal sealed record FoundMark(double X, double Y, double Module, int Hits);

/// <summary>
/// Finds the card's corner marks: the picture is split into dark and light by comparing each pixel with its
/// neighbourhood, then every row is scanned for the dark–light–dark–light–dark runs of a mark (1:1:3:1:1), and each hit
/// is confirmed down its column and again across. Hits on the same mark are merged. This is done with neighbourhoods of
/// several sizes: in one much larger than the mark, a small mark on a dark screen has a mean far below its gray edges, so
/// its light rings read fat and its dark ones thin (a laptop beside a monitor, first real photos of two, 2026-12-20).
/// </summary>
internal static class MarkFinder
{
    /// <summary>Marks smaller than this (module in pixels) cannot be told from noise.</summary>
    public const double MinModule = 2.5;

    private const int MaxCandidates = 400;

    /// <summary>Half the neighbourhood's side, as a share of the picture's short side.</summary>
    private static readonly int[] Neighbourhoods = [16, 32, 64];

    public static IReadOnlyList<FoundMark> Find(PhotoImage image, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        var best = new List<FoundMark>();
        foreach (var part in Neighbourhoods)
        {
            foreach (var mark in Find(image, part, cancel))
            {
                // The same mark again: the neighbourhood that saw more of its rows places it better.
                var same = best.FindIndex(b => Math.Abs(b.X - mark.X) < 2 * b.Module && Math.Abs(b.Y - mark.Y) < 2 * b.Module && Math.Abs(b.Module - mark.Module) < b.Module);
                if (same < 0)
                {
                    best.Add(mark);
                }
                else if (mark.Hits > best[same].Hits)
                {
                    best[same] = mark;
                }
            }
        }

        return best;
    }

    private static IReadOnlyList<FoundMark> Find(PhotoImage image, int part, CancellationToken cancel)
    {
        int w = image.Width, h = image.Height;
        var dark = Threshold(image, part);
        var found = new List<(double X, double Y, double Module, int Hits)>();
        for (var y = 0; y < h; y++)
        {
            cancel.ThrowIfCancellationRequested();
            var runs = Runs(dark, w, y);
            for (var r = 0; r + 4 < runs.Count; r++)
            {
                if (!runs[r].Dark)
                {
                    continue;
                }

                var counts = new[] { runs[r].Length, runs[r + 1].Length, runs[r + 2].Length, runs[r + 3].Length, runs[r + 4].Length };
                if (Ratio(counts) is null)
                {
                    continue;
                }

                var cx = runs[r + 2].Start + (runs[r + 2].Length / 2);
                if (Cross(dark, w, h, cx, y, 0, 1, counts.Sum() * 2) is not { } vertical)
                {
                    continue;
                }

                var cy = (int)Math.Round(y + vertical.Offset);
                if (Cross(dark, w, h, cx, cy, 1, 0, counts.Sum() * 2) is not { } horizontal)
                {
                    continue;
                }

                var x = cx + horizontal.Offset;
                var module = (vertical.Module + horizontal.Module) / 2;
                if (module < MinModule)
                {
                    continue;
                }

                Merge(found, x, cy, module);
                if (found.Count > MaxCandidates)
                {
                    return []; // A picture of noise, not of the card.
                }
            }
        }

        return [.. found.Select(f => new FoundMark(f.X, f.Y, f.Module, f.Hits))];
    }

    private static void Merge(List<(double X, double Y, double Module, int Hits)> found, double x, double y, double module)
    {
        for (var i = 0; i < found.Count; i++)
        {
            var f = found[i];
            if (Math.Abs(f.X - x) < 2 * f.Module && Math.Abs(f.Y - y) < 2 * f.Module && Math.Abs(f.Module - module) < f.Module)
            {
                var n = f.Hits + 1;
                found[i] = (((f.X * f.Hits) + x) / n, ((f.Y * f.Hits) + y) / n, ((f.Module * f.Hits) + module) / n, n);
                return;
            }
        }

        found.Add((x, y, module, 1));
    }

    /// <summary>Dark where the pixel is darker than 90 % of the mean of its neighbourhood (an integral-image box mean).</summary>
    internal static bool[] Threshold(PhotoImage image, int part = 16)
    {
        int w = image.Width, h = image.Height;
        var sum = new double[(w + 1) * (h + 1)];
        var lum = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            double row = 0;
            for (var x = 0; x < w; x++)
            {
                var (r, g, b) = image[x, y];
                var v = (r + g + b) / 3;
                lum[(y * w) + x] = v;
                row += v;
                sum[((y + 1) * (w + 1)) + x + 1] = sum[(y * (w + 1)) + x + 1] + row;
            }
        }

        var half = Math.Max(4, Math.Min(w, h) / part);
        var dark = new bool[w * h];
        for (var y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - half), y1 = Math.Min(h, y + half + 1);
            for (var x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - half), x1 = Math.Min(w, x + half + 1);
                var area = (x1 - x0) * (y1 - y0);
                var mean = (sum[(y1 * (w + 1)) + x1] - sum[(y0 * (w + 1)) + x1] - sum[(y1 * (w + 1)) + x0] + sum[(y0 * (w + 1)) + x0]) / area;
                dark[(y * w) + x] = lum[(y * w) + x] < mean * 0.9;
            }
        }

        return dark;
    }

    private static List<(int Start, int Length, bool Dark)> Runs(bool[] dark, int w, int y)
    {
        var runs = new List<(int, int, bool)>();
        var start = 0;
        for (var x = 1; x <= w; x++)
        {
            if (x == w || dark[(y * w) + x] != dark[(y * w) + start])
            {
                runs.Add((start, x - start, dark[(y * w) + start]));
                start = x;
            }
        }

        return runs;
    }

    /// <summary>
    /// The module of runs in the ratio 1:1:3:1:1; null when they are not. Bright light spills over the dark rings in a
    /// photo: light runs read too long and dark ones too short by the same amount (13 and 6 pixels instead of 9.5 in the
    /// first real photos of a laptop beside a monitor). A dark run together with the light one next to it keeps its
    /// length, so the pairs are compared: 2, 4, 4 and 2 modules, each within half a module for every two.
    /// </summary>
    private static double? Ratio(int[] c)
    {
        if (c.Sum() < 7)
        {
            return null;
        }

        double[] pairs = [c[0] + c[1], c[1] + c[2], c[2] + c[3], c[3] + c[4]];
        var module = pairs.Sum() / 12;
        var close = Math.Abs(pairs[0] - (2 * module)) < module / 2 && Math.Abs(pairs[3] - (2 * module)) < module / 2
            && Math.Abs(pairs[1] - (4 * module)) < module && Math.Abs(pairs[2] - (4 * module)) < module;

        // The spill itself is limited: no ring may all but vanish, and it thins or fattens all of them alike.
        var spill = (c[1] + c[3] - c[0] - c[4]) / 4.0;
        return close && Math.Abs(spill) < 0.6 * module && Math.Abs(c[2] + spill - (3 * module)) < module ? module : null;
    }

    /// <summary>
    /// Walks from a point both ways along (dx, dy) counting the mark's five runs; returns how far the middle of the centre
    /// run is from the start point, and the module, when the runs have the mark's ratio.
    /// </summary>
    private static (double Offset, double Module)? Cross(bool[] dark, int w, int h, int x, int y, int dx, int dy, int maxRun)
    {
        bool In(int t) => x + (t * dx) is var px && y + (t * dy) is var py && px >= 0 && py >= 0 && px < w && py < h;
        bool Dark(int t) => dark[((y + (t * dy)) * w) + x + (t * dx)];
        if (!In(0) || !Dark(0))
        {
            return null;
        }

        var c = new int[5];
        var t = 0;
        while (In(t) && Dark(t) && c[2] <= maxRun)
        {
            c[2]++;
            t--;
        }

        var back = -t - 1;
        foreach (var (part, wantDark) in new[] { (1, false), (0, true) })
        {
            while (In(t) && Dark(t) == wantDark && c[part] <= maxRun)
            {
                c[part]++;
                t--;
            }

            if (!In(t) || c[part] == 0 || c[part] > maxRun)
            {
                return null;
            }
        }

        t = 1;
        var forward = 0;
        while (In(t) && Dark(t) && c[2] <= maxRun)
        {
            c[2]++;
            forward++;
            t++;
        }

        foreach (var (part, wantDark) in new[] { (3, false), (4, true) })
        {
            while (In(t) && Dark(t) == wantDark && c[part] <= maxRun)
            {
                c[part]++;
                t++;
            }

            if (!In(t) || c[part] == 0 || c[part] > maxRun)
            {
                return null;
            }
        }

        return Ratio(c) is { } module ? ((forward - back) / 2.0, module) : null;
    }
}
