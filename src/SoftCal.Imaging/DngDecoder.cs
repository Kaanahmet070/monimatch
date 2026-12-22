using System.Buffers.Binary;
using SoftCal.Core.Color;

namespace SoftCal.Imaging;

/// <summary>
/// Reads a DNG's main image into a <see cref="PhotoImage"/>: demosaiced linear data (Apple ProRAW) or a raw 2 × 2 colour
/// mosaic (each cell becomes one RGB pixel, its two greens averaged), stored in strips or tiles, uncompressed (8 or 16 bits)
/// or lossless JPEG. The linearization table, black level and white level are applied, so values run from 0 (black) to 1
/// (white level). Colour matrices are not applied: SoftCal compares grays, and keeps the camera's own channels.
/// </summary>
internal static class DngDecoder
{
    public static PhotoImage Decode(byte[] file, int maxSide, CancellationToken cancel)
    {
        var root = TiffReader.Read(file);
        if (!root.Has(TiffReader.DngVersion))
        {
            throw new PhotoFormatException("The file is not a DNG.");
        }

        var image = TiffReader.MainImage(root);
        var layout = Layout.Of(image);
        var binner = layout.Cfa is null
            ? new Binner(layout.Width, layout.Height, maxSide, 1, layout.Width, layout.Height)
            : new Binner(layout.Width / 2, layout.Height / 2, maxSide, 2, layout.Width, layout.Height);

        for (var piece = 0; piece < layout.Offsets.Count; piece++)
        {
            cancel.ThrowIfCancellationRequested();
            var (x0, y0, w, h) = layout.Piece(piece);
            var offset = (long)layout.Offsets[piece];
            var count = (long)layout.Counts[piece];
            if (offset < 0 || count <= 0 || offset + count > file.Length)
            {
                throw new PhotoFormatException("A DNG tile or strip lies outside the file.");
            }

            var bytes = file.AsSpan((int)offset, (int)count);
            if (layout.Compression == 7)
            {
                var frame = LosslessJpeg.Decode(bytes);
                if ((long)frame.Width * frame.Height * frame.Components < (long)w * h * layout.Samples)
                {
                    throw new PhotoFormatException("A DNG tile holds fewer samples than it should.");
                }

                Place(layout, binner, frame.Samples, x0, y0, w, h);
            }
            else
            {
                Place(layout, binner, Uncompressed(bytes, w, h, layout, image.LittleEndian), x0, y0, w, h);
            }
        }

        return binner.Finish(PhotoEncoding.Linear, ToCommonColor(root));
    }

    /// <summary>The DNG's model is camera = AnalogBalance · ColorMatrix · XYZ; this is its inverse. ProRAW keeps the
    /// white balance it already applied in AnalogBalance. The matrix for daylight (the second) is the nearer one to a
    /// screen's white.</summary>
    private static Matrix3? ToCommonColor(TiffDirectory root)
    {
        if ((root.Complete(TiffReader.ColorMatrix2) ?? root.Complete(TiffReader.ColorMatrix1)) is not { Count: 9 } m)
        {
            return null;
        }

        var gains = root.Complete(TiffReader.AnalogBalance) ?? [1, 1, 1];
        if (gains.Count != 3 || !gains.All(g => double.IsFinite(g) && g > 0) || !m.All(double.IsFinite))
        {
            return null;
        }

        try
        {
            return (Matrix3.Diagonal(new Vec3(gains[0], gains[1], gains[2]))
                * new Matrix3(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8])).Inverse();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static ushort[] Uncompressed(ReadOnlySpan<byte> bytes, int w, int h, Layout layout, bool little)
    {
        var n = (long)w * h * layout.Samples;
        var size = layout.Bits / 8;
        if (bytes.Length < n * size)
        {
            throw new PhotoFormatException("A DNG strip is shorter than its pixels.");
        }

        var samples = new ushort[n];
        for (var i = 0; i < n; i++)
        {
            samples[i] = size == 1 ? bytes[i]
                : little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 2, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(i * 2, 2));
        }

        return samples;
    }

    /// <summary>Puts a decoded tile or strip (rows of <paramref name="w"/> pixels) where it belongs, normalized.</summary>
    private static void Place(Layout layout, Binner binner, ushort[] samples, int x0, int y0, int w, int h)
    {
        var spp = layout.Samples;
        for (var j = 0; j < h; j++)
        {
            var y = y0 + j;
            if (y >= layout.Height)
            {
                break;
            }

            for (var i = 0; i < w; i++)
            {
                var x = x0 + i;
                if (x >= layout.Width)
                {
                    continue;
                }

                for (var s = 0; s < spp; s++)
                {
                    var raw = samples[(((j * w) + i) * spp) + s];
                    var (value, clipped) = layout.Normalize(raw, x, y, s);
                    if (layout.Cfa is { } cfa)
                    {
                        binner.Add(x / 2, y / 2, cfa[((y & 1) * 2) + (x & 1)], value, clipped);
                    }
                    else if (spp == 1)
                    {
                        binner.Add(x, y, 0, value, clipped);
                        binner.Add(x, y, 1, value, clipped);
                        binner.Add(x, y, 2, value, clipped);
                    }
                    else
                    {
                        binner.Add(x, y, s, value, clipped);
                    }
                }
            }
        }
    }

    /// <summary>What the main image's tags say about where its pixels are and how to read them.</summary>
    private sealed class Layout
    {
        public int Width { get; private init; }

        public int Height { get; private init; }

        public int Samples { get; private init; }

        public int Bits { get; private init; }

        public int Compression { get; private init; }

        public int[]? Cfa { get; private init; }

        public required IReadOnlyList<double> Offsets { get; init; }

        public required IReadOnlyList<double> Counts { get; init; }

        private int TileWidth { get; init; }

        private int TileHeight { get; init; }

        private int Across { get; init; }

        private bool Tiled { get; init; }

        private ushort[]? Table { get; init; }

        private double[] Black { get; init; } = [0];

        private int BlackRows { get; init; } = 1;

        private int BlackColumns { get; init; } = 1;

        private double[] White { get; init; } = [65535];

        /// <summary>A tile always holds its full size (padded at the edges); the last strip holds only the rows left.</summary>
        public (int X, int Y, int W, int H) Piece(int index)
        {
            var (x, y) = (index % Across * TileWidth, index / Across * TileHeight);
            return (x, y, TileWidth, Tiled ? TileHeight : Math.Min(TileHeight, Height - y));
        }

        public (float Value, bool Clipped) Normalize(ushort raw, int x, int y, int sample)
        {
            double v = Table is { } table ? table[Math.Min(raw, table.Length - 1)] : raw;
            var black = Black.Length == 1 ? Black[0]
                : Black[(((y % BlackRows * BlackColumns) + (x % BlackColumns)) * Samples) + sample];
            var white = White.Length == 1 ? White[0] : White[sample];
            return ((float)((v - black) / (white - black)), v >= white);
        }

        public static Layout Of(TiffDirectory d)
        {
            int width = Int(d, TiffReader.ImageWidth), height = Int(d, TiffReader.ImageLength);
            var samples = (int?)d.Number(TiffReader.SamplesPerPixel) ?? 1;
            var bits = (int?)d.Number(TiffReader.BitsPerSample) ?? 16;
            var compression = (int?)d.Number(TiffReader.Compression) ?? 1;
            var photometric = (int?)d.Number(TiffReader.PhotometricInterpretation);
            if (width < 2 || height < 2 || width > 100_000 || height > 100_000)
            {
                throw new PhotoFormatException("The DNG's image size is not valid.");
            }

            if (((int?)d.Number(TiffReader.PlanarConfiguration) ?? 1) != 1)
            {
                throw new PhotoFormatException("The DNG stores its colors in separate planes, which SoftCal does not read.");
            }

            if (compression == 1 && bits is not (8 or 16))
            {
                throw new PhotoFormatException($"The DNG packs {bits}-bit samples, which SoftCal does not read yet.");
            }

            if (compression is not (1 or 7))
            {
                throw new PhotoFormatException(compression == 52546
                    ? "The DNG is compressed with JPEG XL, which SoftCal cannot decode yet."
                    : "The DNG uses a compression SoftCal does not read.");
            }

            int[]? cfa = null;
            if (photometric == 32803)
            {
                var dim = d.Numbers(TiffReader.CfaRepeatPatternDim);
                var pattern = d.Numbers(TiffReader.CfaPattern);
                if (samples != 1 || dim.Count != 2 || dim[0] != 2 || dim[1] != 2 || pattern.Count != 4
                    || pattern.Any(p => p is < 0 or > 2) || pattern.Count(p => p == 1) != 2 || !pattern.Contains(0) || !pattern.Contains(2))
                {
                    throw new PhotoFormatException("The DNG's color mosaic is not a 2 × 2 red/green/blue pattern.");
                }

                cfa = [.. pattern.Select(p => (int)p)];
            }
            else if (photometric != 34892 || samples is not (1 or 3))
            {
                throw new PhotoFormatException("The DNG's main image is not linear raw data.");
            }

            var tiled = d.Has(TiffReader.TileOffsets);
            var tileWidth = tiled ? Int(d, TiffReader.TileWidth) : width;
            var tileHeight = tiled ? Int(d, TiffReader.TileLength) : Math.Min(height, (int?)d.Number(TiffReader.RowsPerStrip) is { } r and > 0 ? r : height);
            if (tileWidth < 1 || tileHeight < 1)
            {
                throw new PhotoFormatException("The DNG's tile size is not valid.");
            }

            var across = (width + tileWidth - 1) / tileWidth;
            var down = (height + tileHeight - 1) / tileHeight;
            var offsets = d.Complete(tiled ? TiffReader.TileOffsets : TiffReader.StripOffsets);
            var counts = d.Complete(tiled ? TiffReader.TileByteCounts : TiffReader.StripByteCounts);
            if (offsets is null || counts is null || offsets.Count != (long)across * down || counts.Count != offsets.Count)
            {
                throw new PhotoFormatException("The DNG's tile or strip list does not match its size.");
            }

            var table = d.Complete(TiffReader.LinearizationTable);
            var black = d.Complete(TiffReader.BlackLevel) ?? [0];
            var repeat = d.Numbers(TiffReader.BlackLevelRepeatDim);
            int blackRows = repeat.Count == 2 ? (int)repeat[0] : 1, blackColumns = repeat.Count == 2 ? (int)repeat[1] : 1;
            if (black.Count != 1 && (blackRows < 1 || blackColumns < 1 || black.Count != blackRows * blackColumns * samples))
            {
                throw new PhotoFormatException("The DNG's black levels do not match its pattern.");
            }

            var white = d.Complete(TiffReader.WhiteLevel) ?? [(1 << bits) - 1];
            if ((white.Count != 1 && white.Count != samples) || white.Any(w => w <= black.Max()))
            {
                throw new PhotoFormatException("The DNG's white level is not above its black level.");
            }

            return new Layout
            {
                Width = width,
                Height = height,
                Samples = samples,
                Bits = bits,
                Compression = compression,
                Cfa = cfa,
                Offsets = offsets,
                Counts = counts,
                TileWidth = tileWidth,
                TileHeight = tileHeight,
                Across = across,
                Tiled = tiled,
                Table = table is { Count: > 0 } ? [.. table.Select(v => (ushort)Math.Clamp(v, 0, 65535))] : null,
                Black = [.. black],
                BlackRows = blackRows,
                BlackColumns = blackColumns,
                White = [.. white],
            };
        }

        private static int Int(TiffDirectory d, ushort tag) =>
            d.Number(tag) is { } v && v is >= 0 and <= int.MaxValue ? (int)v : throw new PhotoFormatException("The DNG lacks a required size field.");
    }
}
