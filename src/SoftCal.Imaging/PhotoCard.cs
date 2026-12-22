namespace SoftCal.Imaging;

/// <summary>
/// What a patch of the card shows: a solid colour (8-bit codes), or horizontal lines of that colour on black,
/// <see cref="LinesOn"/> rows lit then <see cref="LinesOff"/> rows dark. A camera blurs lines into their average light, so
/// a 1-on-1-off patch is a reference for "half of the colour's light" whatever the camera does to its values.
/// </summary>
public sealed record PatchFill(byte R, byte G, byte B, int LinesOn = 0, int LinesOff = 0)
{
    public bool IsLines => LinesOff > 0;

    /// <summary>The share of the colour's light the patch gives off: 1 for solid, On/(On+Off) for lines.</summary>
    public double LitFraction => IsLines ? LinesOn / (double)(LinesOn + LinesOff) : 1;

    public static PatchFill Gray(byte code) => new(code, code, code);

    public static PatchFill GrayLines(byte code, int on, int off) => new(code, code, code, on, off);
}

/// <summary>A patch on the card: its name, what it shows, and where (screen pixels, top-left origin).</summary>
public sealed record CardPatch(string Name, PatchFill Fill, int X, int Y, int Width, int Height);

/// <summary>
/// A full-screen card to photograph: four corner marks (dark–light–dark squares in a light frame, as QR codes use) so the
/// card is found at any angle or rotation, a white square beside the top-left mark that tells which corner is which, a
/// 12-cell identity strip along the bottom (10-bit card number + two check cells), and a grid of patches on black.
/// Drawn at the screen's own resolution: line patches must land on whole pixel rows.
/// </summary>
public sealed class PhotoCard
{
    /// <summary>Card numbers run from 0 to <see cref="MaxId"/>.</summary>
    public const int MaxId = (1 << DataBits) - 1;

    internal const int DataBits = 10;
    internal const int IdCells = DataBits + 2;

    private PhotoCard(int width, int height, int id, int module, IReadOnlyList<CardPatch> patches)
    {
        Width = width;
        Height = height;
        Id = id;
        Module = module;
        Patches = patches;
    }

    public int Width { get; }

    public int Height { get; }

    public int Id { get; }

    /// <summary>The unit of the marks and the identity strip, in screen pixels (1/60 of the height).</summary>
    public int Module { get; }

    public IReadOnlyList<CardPatch> Patches { get; }

    /// <summary>Lays out a card for a screen of <paramref name="width"/> × <paramref name="height"/> pixels, its patches
    /// row by row in <paramref name="columns"/> columns (by default as many as keep the cells near square).</summary>
    public static PhotoCard Create(int width, int height, int id, IReadOnlyList<(string Name, PatchFill Fill)> patches, int? columns = null)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 640);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 480);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 16384);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 16384);
        ArgumentOutOfRangeException.ThrowIfNegative(id);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id, MaxId);
        ArgumentOutOfRangeException.ThrowIfLessThan(patches.Count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(patches.Count, 100);
        if (width < height)
        {
            throw new ArgumentException("The card is laid out for a landscape screen.", nameof(width));
        }

        var m = height / 60;
        int left = 12 * m, top = 12 * m, right = width - (12 * m), bottom = height - (10 * m);
        int areaWidth = right - left, areaHeight = bottom - top, gap = m, gapAcross = m / 2;
        if (columns is { } c)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(c, 1, nameof(columns));
        }

        var across = Math.Min(columns ?? Math.Max(1, (int)Math.Ceiling(Math.Sqrt(patches.Count * areaWidth / (double)areaHeight))), patches.Count);
        var rows = (patches.Count + across - 1) / across;
        var cellWidth = (areaWidth - ((across - 1) * gapAcross)) / across;
        var cellHeight = (areaHeight - ((rows - 1) * gap)) / rows;
        if (cellWidth < 4 * m || cellHeight < 4 * m)
        {
            throw new ArgumentException("Too many patches for this screen.", nameof(patches));
        }

        var placed = patches.Select((p, i) => new CardPatch(
            p.Name,
            p.Fill ?? throw new ArgumentException("A patch has no fill.", nameof(patches)),
            left + (i % across * (cellWidth + gapAcross)),
            top + (i / across * (cellHeight + gap)),
            cellWidth,
            cellHeight)).ToList();
        return new PhotoCard(width, height, id, m, placed);
    }

    /// <summary>The centres of the corner marks: top-left, top-right, bottom-right, bottom-left.</summary>
    internal (double X, double Y)[] MarkCenters
    {
        get
        {
            var near = 5.5 * Module;
            return [(near, near), (Width - near, near), (Width - near, Height - near), (near, Height - near)];
        }
    }

    /// <summary>The spots beside each mark, clockwise from it; only the top-left one is lit.</summary>
    internal (double X, double Y)[] OrientationSpots
    {
        get
        {
            var c = MarkCenters;
            var d = 8.0 * Module;
            return [(c[0].X + d, c[0].Y), (c[1].X, c[1].Y + d), (c[2].X - d, c[2].Y), (c[3].X, c[3].Y - d)];
        }
    }

    /// <summary>The identity cells along the bottom (top-left corner of each, side 2 modules).</summary>
    internal (int X, int Y)[] IdentityCells
    {
        get
        {
            var size = 2 * Module;
            var x0 = (Width / 2) - (IdCells * size / 2);
            return [.. Enumerable.Range(0, IdCells).Select(i => (x0 + (i * size), Height - (7 * Module)))];
        }
    }

    /// <summary>The 12 identity cells for a card number: 10 data bits (least significant first) and two checks.</summary>
    internal static bool[] IdentityBits(int id)
    {
        var bits = new bool[IdCells];
        bool even = false, odd = false;
        for (var i = 0; i < DataBits; i++)
        {
            bits[i] = ((id >> i) & 1) == 1;
            if (i % 2 == 0)
            {
                even ^= bits[i];
            }
            else
            {
                odd ^= bits[i];
            }
        }

        bits[DataBits] = even;
        bits[DataBits + 1] = !odd; // Inverted, so an all-dark (unreadable) strip never passes.
        return bits;
    }

    /// <summary>The card number the cells spell, or null when the checks fail.</summary>
    internal static int? IdentityFromBits(IReadOnlyList<bool> bits)
    {
        var id = 0;
        for (var i = 0; i < DataBits; i++)
        {
            id |= bits[i] ? 1 << i : 0;
        }

        return IdentityBits(id).SequenceEqual(bits) ? id : null;
    }

    /// <summary>The card as 8-bit RGB pixels, row by row, ready to show full screen at 1:1.</summary>
    public byte[] Render()
    {
        var pixels = new byte[Width * Height * 3];
        var m = Module;
        foreach (var (cx, cy) in MarkCenters)
        {
            int x = (int)(cx - (3.5 * m)), y = (int)(cy - (3.5 * m));
            Fill(pixels, x - m, y - m, 9 * m, 9 * m, 255, 255, 255);
            Fill(pixels, x, y, 7 * m, 7 * m, 0, 0, 0);
            Fill(pixels, x + m, y + m, 5 * m, 5 * m, 255, 255, 255);
            Fill(pixels, x + (2 * m), y + (2 * m), 3 * m, 3 * m, 0, 0, 0);
        }

        var spot = OrientationSpots[0];
        Fill(pixels, (int)(spot.X - (1.5 * m)), (int)(spot.Y - (1.5 * m)), 3 * m, 3 * m, 255, 255, 255);
        var bits = IdentityBits(Id);
        var cells = IdentityCells;
        for (var i = 0; i < cells.Length; i++)
        {
            if (bits[i])
            {
                Fill(pixels, cells[i].X, cells[i].Y, 2 * m, 2 * m, 255, 255, 255);
            }
        }

        foreach (var patch in Patches)
        {
            var f = patch.Fill;
            for (var row = 0; row < patch.Height; row++)
            {
                if (!f.IsLines || row % (f.LinesOn + f.LinesOff) < f.LinesOn)
                {
                    Fill(pixels, patch.X, patch.Y + row, patch.Width, 1, f.R, f.G, f.B);
                }
            }
        }

        return pixels;
    }

    private void Fill(byte[] pixels, int x, int y, int w, int h, byte r, byte g, byte b)
    {
        for (var j = Math.Max(0, y); j < Math.Min(Height, y + h); j++)
        {
            for (var i = Math.Max(0, x); i < Math.Min(Width, x + w); i++)
            {
                var at = ((j * Width) + i) * 3;
                pixels[at] = r;
                pixels[at + 1] = g;
                pixels[at + 2] = b;
            }
        }
    }
}
