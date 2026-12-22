namespace SoftCal.Imaging;

/// <summary>A plane-to-plane perspective mapping (3 × 3 matrix, last entry 1), fitted exactly to four point pairs.</summary>
internal sealed class Homography
{
    private readonly double[] _h;

    private Homography(double[] h) => _h = h;

    /// <summary>The mapping that takes each <paramref name="from"/> point to the matching <paramref name="to"/> point.</summary>
    public static Homography? Fit(IReadOnlyList<(double X, double Y)> from, IReadOnlyList<(double X, double Y)> to)
    {
        if (from.Count != 4 || to.Count != 4)
        {
            throw new ArgumentException("A homography needs exactly four point pairs.");
        }

        var a = new double[8, 9];
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = from[i];
            var (u, v) = to[i];
            double[] r1 = [x, y, 1, 0, 0, 0, -x * u, -y * u, u];
            double[] r2 = [0, 0, 0, x, y, 1, -x * v, -y * v, v];
            for (var k = 0; k < 9; k++)
            {
                a[2 * i, k] = r1[k];
                a[(2 * i) + 1, k] = r2[k];
            }
        }

        // Gaussian elimination with partial pivoting.
        for (var col = 0; col < 8; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 8; row++)
            {
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col]))
                {
                    pivot = row;
                }
            }

            if (Math.Abs(a[pivot, col]) < 1e-12)
            {
                return null; // Three points on a line: no mapping.
            }

            for (var k = 0; k < 9; k++)
            {
                (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            }

            for (var row = 0; row < 8; row++)
            {
                if (row == col)
                {
                    continue;
                }

                var factor = a[row, col] / a[col, col];
                for (var k = col; k < 9; k++)
                {
                    a[row, k] -= factor * a[col, k];
                }
            }
        }

        var h = new double[9];
        for (var i = 0; i < 8; i++)
        {
            h[i] = a[i, 8] / a[i, i];
        }

        h[8] = 1;
        return h.All(double.IsFinite) ? new Homography(h) : null;
    }

    public (double X, double Y) Map(double x, double y)
    {
        var w = (_h[6] * x) + (_h[7] * y) + _h[8];
        return (((_h[0] * x) + (_h[1] * y) + _h[2]) / w, ((_h[3] * x) + (_h[4] * y) + _h[5]) / w);
    }
}
