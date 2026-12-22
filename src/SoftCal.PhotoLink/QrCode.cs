using System.Text;

namespace SoftCal.PhotoLink;

/// <summary>
/// A QR code (ISO/IEC 18004) for a short text: byte mode, error correction level M, versions 1 to 6 (up to 106 bytes),
/// which is all a local web address needs.
/// </summary>
public sealed class QrCode
{
    /// <summary>Per version: data codewords, error correction codewords per block, blocks (all of equal size at level M).</summary>
    private static readonly (int Data, int Ecc, int Blocks)[] Versions =
        [(16, 10, 1), (28, 16, 1), (44, 26, 1), (64, 18, 2), (86, 24, 2), (108, 16, 4)];

    private readonly bool[,] _dark;
    private readonly bool[,] _fixed;

    private QrCode(int version)
    {
        Version = version;
        Size = (4 * version) + 17;
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
    }

    public int Version { get; }

    /// <summary>Modules per side, without the quiet zone (four light modules all round, which the drawing must add).</summary>
    public int Size { get; }

    public int Mask { get; private set; }

    /// <summary>Whether the module in this column and row is dark.</summary>
    public bool this[int x, int y] => _dark[y, x];

    /// <summary>Encodes the text in the smallest version that holds it; the mask is the one that reads best (lowest
    /// penalty), unless given.</summary>
    public static QrCode Encode(string text, int? mask = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mask is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(mask));
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var index = Array.FindIndex(Versions, v => bytes.Length <= v.Data - 2);
        if (index < 0)
        {
            throw new ArgumentException("The text is too long for this QR code.", nameof(text));
        }

        var code = new QrCode(index + 1);
        code.DrawFixed();
        code.DrawData(Codewords(bytes, Versions[index]));
        code.Mask = mask ?? Enumerable.Range(0, 8).MinBy(code.PenaltyWith);
        code.Apply(code.Mask);
        return code;
    }

    private static byte[] Codewords(byte[] bytes, (int Data, int Ecc, int Blocks) v)
    {
        // Mode 0100 (bytes), an 8-bit count, the bytes, a 0000 terminator: everything sits half a byte off.
        var data = new byte[v.Data];
        data[0] = (byte)(0x40 | (bytes.Length >> 4));
        data[1] = (byte)(bytes.Length << 4);
        for (var i = 0; i < bytes.Length; i++)
        {
            data[i + 1] |= (byte)(bytes[i] >> 4);
            data[i + 2] = (byte)(bytes[i] << 4);
        }

        for (var i = bytes.Length + 2; i < data.Length; i++)
        {
            data[i] = (i - bytes.Length) % 2 == 0 ? (byte)0xEC : (byte)0x11;
        }

        var perBlock = v.Data / v.Blocks;
        var blocks = data.Chunk(perBlock).ToArray();
        var divisor = Divisor(v.Ecc);
        var ecc = blocks.Select(b => Remainder(b, divisor)).ToArray();
        return
        [
            .. Enumerable.Range(0, perBlock).SelectMany(i => blocks.Select(b => b[i])),
            .. Enumerable.Range(0, v.Ecc).SelectMany(i => ecc.Select(e => e[i])),
        ];
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[^1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = Multiply(root, 2);
        }

        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= Multiply(divisor[i], factor);
            }
        }

        return result;
    }

    /// <summary>The product in GF(2⁸) modulo x⁸ + x⁴ + x³ + x² + 1.</summary>
    private static byte Multiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    private void Set(int x, int y, bool dark)
    {
        _dark[y, x] = dark;
        _fixed[y, x] = true;
    }

    private void DrawFixed()
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }

        foreach (var (cx, cy) in new[] { (3, 3), (Size - 4, 3), (3, Size - 4) })
        {
            for (var dy = -4; dy <= 4; dy++)
            {
                for (var dx = -4; dx <= 4; dx++)
                {
                    var (x, y, ring) = (cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                    if (x >= 0 && y >= 0 && x < Size && y < Size)
                    {
                        Set(x, y, ring is not 2 and not 4);
                    }
                }
            }
        }

        if (Version > 1)
        {
            for (var dy = -2; dy <= 2; dy++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    Set(Size - 7 + dx, Size - 7 + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                }
            }
        }

        DrawFormat(0);
    }

    /// <summary>The 15 format bits (level M is 00, then the mask, then their BCH check), twice, and the dark module.</summary>
    private void DrawFormat(int mask)
    {
        var rem = mask;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }

        var bits = ((mask << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        for (var i = 0; i < 15; i++)
        {
            // Down the column beside the top-left mark (skipping the timing row), then back along the row below it.
            var (x, y) = i switch { < 6 => (8, i), 6 => (8, 7), 7 => (8, 8), 8 => (7, 8), _ => (14 - i, 8) };
            Set(x, y, Bit(i));
            (x, y) = i < 8 ? (Size - 1 - i, 8) : (8, Size - 15 + i);
            Set(x, y, Bit(i));
        }

        Set(8, Size - 8, true);
    }

    private void DrawData(byte[] codewords)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            var upward = ((right + 1) & 2) == 0;
            for (var step = 0; step < Size; step++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var (x, y) = (right - j, upward ? Size - 1 - step : step);
                    if (!_fixed[y, x] && i < codewords.Length * 8)
                    {
                        _dark[y, x] = ((codewords[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                        i++;
                    }
                }
            }
        }
    }

    /// <summary>Flips the data modules the mask selects (applying it twice undoes it) and writes its format bits.</summary>
    private void Apply(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var flip = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => ((x / 3) + (y / 2)) % 2 == 0,
                    5 => (x * y % 2) + (x * y % 3) == 0,
                    6 => ((x * y % 2) + (x * y % 3)) % 2 == 0,
                    _ => (((x + y) % 2) + (x * y % 3)) % 2 == 0,
                };
                _dark[y, x] ^= flip && !_fixed[y, x];
            }
        }

        DrawFormat(mask);
    }

    private int PenaltyWith(int mask)
    {
        Apply(mask);
        var penalty = 0;
        for (var turn = 0; turn < 2; turn++)
        {
            for (var a = 0; a < Size; a++)
            {
                var line = Enumerable.Range(0, Size).Select(b => turn == 0 ? _dark[a, b] : _dark[b, a]).ToArray();
                var run = 1;
                for (var b = 1; b <= Size; b++)
                {
                    if (b < Size && line[b] == line[b - 1])
                    {
                        run++;
                        continue;
                    }

                    penalty += run >= 5 ? run - 2 : 0;
                    run = 1;
                }

                // Anything that looks like a corner mark: 1011101 with four light modules on one side.
                for (var b = 0; b + 11 <= Size; b++)
                {
                    var window = string.Concat(line.Skip(b).Take(11).Select(d => d ? '1' : '0'));
                    penalty += window is "10111010000" or "00001011101" ? 40 : 0;
                }
            }
        }

        var dark = 0;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                dark += _dark[y, x] ? 1 : 0;
                if (x + 1 < Size && y + 1 < Size && _dark[y, x] == _dark[y, x + 1] && _dark[y, x] == _dark[y + 1, x] && _dark[y, x] == _dark[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        penalty += (int)(Math.Abs((dark * 100.0 / (Size * Size)) - 50) / 5) * 10;
        Apply(mask);
        return penalty;
    }
}
