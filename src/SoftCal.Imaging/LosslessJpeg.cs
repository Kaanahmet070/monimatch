using System.Buffers.Binary;

namespace SoftCal.Imaging;

/// <summary>
/// A decoder for lossless JPEG (ITU T.81, process 14, the "ljpeg92" DNG and Apple ProRAW use): Huffman-coded differences
/// from one of seven predictors, any number of components, restart intervals and a point transform. Returns the samples
/// row by row, components interleaved. Every read is bounded; a broken stream ends in <see cref="PhotoFormatException"/>.
/// </summary>
internal static class LosslessJpeg
{
    /// <summary>A decoded frame: its size, component count, precision and samples (row-major, interleaved).</summary>
    public sealed record Frame(int Width, int Height, int Components, int Precision, ushort[] Samples);

    private const long MaxSamples = 1L << 28;

    public static Frame Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            throw new PhotoFormatException("A lossless JPEG tile does not start with its marker.");
        }

        var tables = new HuffmanTable?[4];
        int precision = 0, width = 0, height = 0, components = 0, restart = 0;
        var at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
            {
                throw new PhotoFormatException("A lossless JPEG marker is missing.");
            }

            var marker = data[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(at + 2, 2));
            if (length < 2 || at + 2 + length > data.Length)
            {
                throw new PhotoFormatException("A lossless JPEG segment runs past its end.");
            }

            var body = data.Slice(at + 4, length - 2);
            switch (marker)
            {
                case 0xC3:
                    if (body.Length < 6)
                    {
                        throw new PhotoFormatException("The lossless JPEG frame header is cut short.");
                    }

                    precision = body[0];
                    height = BinaryPrimitives.ReadUInt16BigEndian(body[1..3]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(body[3..5]);
                    components = body[5];
                    if (precision is < 2 or > 16 || width == 0 || height == 0 || components is < 1 or > 4 || body.Length < 6 + (3 * components))
                    {
                        throw new PhotoFormatException("The lossless JPEG frame header is not valid.");
                    }

                    break;
                case 0xC4:
                    ReadTables(body, tables);
                    break;
                case 0xDD:
                    restart = body.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(body[..2]) : 0;
                    break;
                case 0xDA:
                    if (components == 0)
                    {
                        throw new PhotoFormatException("The lossless JPEG has no frame header before its data.");
                    }

                    return Scan(data[(at + 2 + length)..], body, tables, width, height, components, precision, restart);
                case >= 0xC0 and <= 0xCF:
                    throw new PhotoFormatException("The DNG tile is not lossless JPEG.");
            }

            at += 2 + length;
        }

        throw new PhotoFormatException("The lossless JPEG has no image data.");
    }

    private static void ReadTables(ReadOnlySpan<byte> body, HuffmanTable?[] tables)
    {
        var at = 0;
        while (at + 17 <= body.Length)
        {
            var id = body[at] & 0x0F;
            if (id > 3 || (body[at] >> 4) != 0)
            {
                throw new PhotoFormatException("A lossless JPEG Huffman table is not valid.");
            }

            var counts = body.Slice(at + 1, 16);
            var total = 0;
            foreach (var c in counts)
            {
                total += c;
            }

            if (at + 17 + total > body.Length)
            {
                throw new PhotoFormatException("A lossless JPEG Huffman table is cut short.");
            }

            tables[id] = new HuffmanTable(counts, body.Slice(at + 17, total));
            at += 17 + total;
        }
    }

    private static Frame Scan(ReadOnlySpan<byte> data, ReadOnlySpan<byte> header, HuffmanTable?[] tables, int width, int height, int components, int precision, int restart)
    {
        if (header.Length < 1 + (2 * header[0]) + 3 || header[0] != components)
        {
            throw new PhotoFormatException("The lossless JPEG scan does not cover every component.");
        }

        var table = new HuffmanTable[components];
        for (var c = 0; c < components; c++)
        {
            var id = header[2 + (2 * c)] >> 4;
            table[c] = (id < tables.Length ? tables[id] : null) ?? throw new PhotoFormatException("The lossless JPEG names a missing Huffman table.");
        }

        var predictor = header[1 + (2 * components)];
        var transform = header[3 + (2 * components)] & 0x0F;
        if (predictor is < 1 or > 7 || transform >= precision)
        {
            throw new PhotoFormatException("The lossless JPEG predictor is not valid.");
        }

        var rowLength = width * components;
        // A sample costs at least one bit, so a short stream cannot ask for a huge tile.
        if ((long)rowLength * height > Math.Min(MaxSamples, 8L * (data.Length + (1 << 16))))
        {
            throw new PhotoFormatException("The lossless JPEG tile is too large.");
        }

        if (restart > 0 && restart % width != 0)
        {
            throw new PhotoFormatException("The lossless JPEG restarts in the middle of a line, which SoftCal does not read.");
        }

        var samples = new ushort[rowLength * height];
        var initial = 1 << (precision - transform - 1);
        var reader = new BitReader(data);
        var linesPerRestart = restart / width;
        for (var y = 0; y < height; y++)
        {
            var firstLine = y == 0;
            if (linesPerRestart > 0 && y > 0 && y % linesPerRestart == 0)
            {
                reader.Restart();
                firstLine = true;
            }

            var row = y * rowLength;
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < components; c++)
                {
                    var i = row + (x * components) + c;
                    int prediction;
                    if (firstLine)
                    {
                        prediction = x == 0 ? initial : samples[i - components];
                    }
                    else if (x == 0)
                    {
                        prediction = samples[i - rowLength];
                    }
                    else
                    {
                        int a = samples[i - components], b = samples[i - rowLength], d = samples[i - rowLength - components];
                        prediction = predictor switch
                        {
                            1 => a,
                            2 => b,
                            3 => d,
                            4 => a + b - d,
                            5 => a + ((b - d) >> 1),
                            6 => b + ((a - d) >> 1),
                            _ => (a + b) >> 1,
                        };
                    }

                    samples[i] = (ushort)(prediction + reader.Difference(table[c]));
                }
            }
        }

        if (transform > 0)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (ushort)(samples[i] << transform);
            }
        }

        return new Frame(width, height, components, precision, samples);
    }

    /// <summary>A Huffman table as a 16-bit lookup: the next 16 bits give the code's length and symbol at once.</summary>
    private sealed class HuffmanTable
    {
        private readonly byte[] _length = new byte[1 << 16];
        private readonly byte[] _symbol = new byte[1 << 16];

        public HuffmanTable(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> symbols)
        {
            var code = 0;
            var k = 0;
            for (var bits = 1; bits <= 16; bits++)
            {
                for (var n = 0; n < counts[bits - 1]; n++, k++, code++)
                {
                    if (code >= 1 << bits)
                    {
                        throw new PhotoFormatException("A lossless JPEG Huffman table has too many codes.");
                    }

                    var first = code << (16 - bits);
                    var span = 1 << (16 - bits);
                    _length.AsSpan(first, span).Fill((byte)bits);
                    _symbol.AsSpan(first, span).Fill(symbols[k]);
                }

                code <<= 1;
            }
        }

        public (int Length, int Symbol) Lookup(int next16) => (_length[next16], _symbol[next16]);
    }

    /// <summary>Reads bits MSB first, skipping the stuffed 0x00 after 0xFF; past a marker or the end it feeds zeros.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;
        private ulong _buffer;
        private int _bits;
        private int _zeros;

        public int Difference(HuffmanTable table)
        {
            Fill();
            var (length, ssss) = table.Lookup((int)(_buffer >> 48));
            if (length == 0)
            {
                throw new PhotoFormatException("The lossless JPEG data has an unknown code.");
            }

            Consume(length);
            if (ssss == 0)
            {
                return 0;
            }

            if (ssss >= 16)
            {
                return 32768;
            }

            Fill();
            var v = (int)(_buffer >> (64 - ssss));
            Consume(ssss);
            return v < 1 << (ssss - 1) ? v - (1 << ssss) + 1 : v;
        }

        /// <summary>At a restart interval: drop the partial byte and step over the RSTn marker.</summary>
        public void Restart()
        {
            _buffer = 0;
            _bits = 0;
            while (_at + 1 < _data.Length && !(_data[_at] == 0xFF && _data[_at + 1] is >= 0xD0 and <= 0xD7))
            {
                _at++;
            }

            _at = Math.Min(_data.Length, _at + 2);
        }

        private void Consume(int n)
        {
            _buffer <<= n;
            _bits -= n;
        }

        private void Fill()
        {
            while (_bits <= 56)
            {
                byte next = 0;
                if (_at < _data.Length && !(_data[_at] == 0xFF && _at + 1 < _data.Length && _data[_at + 1] != 0x00))
                {
                    next = _data[_at++];
                    if (next == 0xFF)
                    {
                        _at++; // The stuffed zero.
                    }
                }
                else if (++_zeros > 1 << 16)
                {
                    throw new PhotoFormatException("The lossless JPEG data ends too early.");
                }

                _buffer |= (ulong)next << (56 - _bits);
                _bits += 8;
            }
        }
    }
}
