using System.Buffers.Binary;
using System.Text;

namespace SoftCal.Imaging;

/// <summary>A TIFF/EXIF structure that cannot be read safely (truncated, out of bounds, looping, too large).</summary>
public sealed class PhotoFormatException : Exception
{
    public PhotoFormatException()
    {
    }

    public PhotoFormatException(string message)
        : base(message)
    {
    }

    public PhotoFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>One field of a TIFF directory, its values already read (numbers as doubles, text as a string).</summary>
internal sealed record TiffEntry(ushort Tag, ushort Type, uint Count, IReadOnlyList<double> Numbers, string? Text, uint RawValue);

/// <summary>A TIFF directory (IFD): its fields by tag, and the directories it points to.</summary>
internal sealed class TiffDirectory
{
    public Dictionary<ushort, TiffEntry> Entries { get; } = [];

    public List<TiffDirectory> SubDirectories { get; } = [];

    public TiffDirectory? Exif { get; set; }

    /// <summary>The file's byte order (Intel, "II"), which uncompressed pixel data follows too.</summary>
    public bool LittleEndian { get; init; }

    /// <summary>The values of a field when all of them were read (none were cut by the reader's cap), else null.</summary>
    public IReadOnlyList<double>? Complete(ushort tag) => Entries.TryGetValue(tag, out var e) && e.Numbers.Count == e.Count ? e.Numbers : null;

    public double? Number(ushort tag) => Entries.TryGetValue(tag, out var e) && e.Numbers.Count > 0 ? e.Numbers[0] : null;

    public IReadOnlyList<double> Numbers(ushort tag) => Entries.TryGetValue(tag, out var e) ? e.Numbers : [];

    public string? Text(ushort tag) => Entries.TryGetValue(tag, out var e) ? e.Text : null;

    public bool Has(ushort tag) => Entries.ContainsKey(tag);
}

/// <summary>
/// A bounded TIFF reader for the structures photos carry: the EXIF block of a JPEG and the whole of a DNG or TIFF. Every
/// offset is checked against the data, directories are followed at most once each and only so deep, and values are
/// capped, so a hostile or broken file ends in <see cref="PhotoFormatException"/> and never in a crash or a hang.
/// Pixel data is not read.
/// </summary>
internal static class TiffReader
{
    public const ushort NewSubfileType = 254;
    public const ushort ImageWidth = 256;
    public const ushort ImageLength = 257;
    public const ushort BitsPerSample = 258;
    public const ushort Compression = 259;
    public const ushort PhotometricInterpretation = 262;
    public const ushort StripOffsets = 273;
    public const ushort RowsPerStrip = 278;
    public const ushort StripByteCounts = 279;
    public const ushort PlanarConfiguration = 284;
    public const ushort TileWidth = 322;
    public const ushort TileLength = 323;
    public const ushort TileOffsets = 324;
    public const ushort TileByteCounts = 325;
    public const ushort CfaRepeatPatternDim = 33421;
    public const ushort CfaPattern = 33422;
    public const ushort LinearizationTable = 50712;
    public const ushort BlackLevelRepeatDim = 50713;
    public const ushort BlackLevel = 50714;
    public const ushort WhiteLevel = 50717;
    public const ushort Make = 271;
    public const ushort Model = 272;
    public const ushort Orientation = 274;
    public const ushort SamplesPerPixel = 277;
    public const ushort Software = 305;
    public const ushort DateTime = 306;
    public const ushort SubIfds = 330;
    public const ushort ExposureTime = 33434;
    public const ushort FNumber = 33437;
    public const ushort ExifIfd = 34665;
    public const ushort IsoSpeed = 34855;
    public const ushort DateTimeOriginal = 36867;
    public const ushort ExposureBias = 37380;
    public const ushort FocalLength = 37386;
    public const ushort ColorSpace = 40961;
    public const ushort ExposureMode = 41986;
    public const ushort WhiteBalance = 41987;
    public const ushort FocalLength35 = 41989;
    public const ushort LensModel = 42036;
    public const ushort DngVersion = 50706;
    public const ushort UniqueCameraModel = 50708;
    public const ushort BaselineExposure = 50730;
    public const ushort AsShotNeutral = 50728;
    public const ushort ColorMatrix1 = 50721;
    public const ushort ColorMatrix2 = 50722;
    public const ushort AnalogBalance = 50727;

    private const int MaxEntries = 1024;
    private const int MaxDirectories = 64;
    private const int MaxDepth = 4;
    private const int MaxBytesKept = 4096;
    private const int MaxNumbers = 1 << 20;

    /// <summary>The first directory (IFD0), with its sub-directories and EXIF directory, of TIFF data.</summary>
    public static TiffDirectory Read(ReadOnlySpan<byte> data) => Read(data.ToArray());

    public static TiffDirectory Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 8)
        {
            throw new PhotoFormatException("The TIFF header is cut short.");
        }

        var little = data[0] == (byte)'I' && data[1] == (byte)'I';
        if (!little && !(data[0] == (byte)'M' && data[1] == (byte)'M'))
        {
            throw new PhotoFormatException("The data does not start with a TIFF byte-order mark.");
        }

        var context = new Context(data, little);
        var magic = context.U16(2);
        if (magic == 43)
        {
            throw new PhotoFormatException("BigTIFF files are not supported.");
        }

        if (magic != 42)
        {
            throw new PhotoFormatException("The TIFF header has the wrong magic number.");
        }

        return context.Directory(context.U32(4), 0) ?? throw new PhotoFormatException("The TIFF file has no image directory.");
    }

    /// <summary>The full-size image of a TIFF or DNG: the largest primary-image directory (IFD0 or a sub-directory).</summary>
    public static TiffDirectory MainImage(TiffDirectory root) =>
        new[] { root }.Concat(root.SubDirectories)
            .Where(d => d.Has(ImageWidth) && ((int?)d.Number(NewSubfileType) ?? 0) == 0)
            .OrderByDescending(d => (d.Number(ImageWidth) ?? 0) * (d.Number(ImageLength) ?? 0))
            .FirstOrDefault() ?? root;

    private sealed class Context(byte[] data, bool little)
    {
        private readonly HashSet<uint> _visited = [];

        public ushort U16(long at)
        {
            Check(at, 2);
            var span = data.AsSpan((int)at, 2);
            return little ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);
        }

        public uint U32(long at)
        {
            Check(at, 4);
            var span = data.AsSpan((int)at, 4);
            return little ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);
        }

        private ulong U64(long at)
        {
            Check(at, 8);
            var span = data.AsSpan((int)at, 8);
            return little ? BinaryPrimitives.ReadUInt64LittleEndian(span) : BinaryPrimitives.ReadUInt64BigEndian(span);
        }

        private void Check(long at, long length)
        {
            if (at < 0 || length < 0 || at + length > data.Length)
            {
                throw new PhotoFormatException("A TIFF field points outside the file.");
            }
        }

        public TiffDirectory? Directory(uint offset, int depth)
        {
            if (offset == 0)
            {
                return null;
            }

            if (depth > MaxDepth || _visited.Count >= MaxDirectories)
            {
                throw new PhotoFormatException("The TIFF directories nest too deeply or are too many.");
            }

            if (!_visited.Add(offset))
            {
                throw new PhotoFormatException("The TIFF directories loop back on themselves.");
            }

            var count = U16(offset);
            if (count > MaxEntries)
            {
                throw new PhotoFormatException("A TIFF directory has too many fields.");
            }

            Check(offset + 2, (count * 12L) + 4);
            var directory = new TiffDirectory { LittleEndian = little };
            for (var i = 0; i < count; i++)
            {
                var entry = Entry(offset + 2 + (i * 12L));
                if (entry is not null)
                {
                    directory.Entries[entry.Tag] = entry;
                }
            }

            foreach (var sub in directory.Numbers(SubIfds))
            {
                if (Directory((uint)sub, depth + 1) is { } child)
                {
                    directory.SubDirectories.Add(child);
                }
            }

            if (directory.Number(ExifIfd) is { } exif)
            {
                directory.Exif = Directory((uint)exif, depth + 1);
            }

            // IFD1 and later (thumbnails, or the main image after a preview) count as sub-directories.
            if (depth == 0 && Directory(U32(offset + 2 + (count * 12L)), depth + 1) is { } next)
            {
                directory.SubDirectories.Add(next);
            }

            return directory;
        }

        private TiffEntry? Entry(long at)
        {
            var tag = U16(at);
            var type = U16(at + 2);
            var count = U32(at + 4);
            var size = type switch
            {
                1 or 2 or 6 or 7 => 1,
                3 or 8 => 2,
                4 or 9 or 11 or 13 => 4,
                5 or 10 or 12 => 8,
                _ => 0,
            };
            if (size == 0)
            {
                return null; // An unknown type is skipped, as TIFF readers must.
            }

            var total = (long)size * count;
            var raw = U32(at + 8);
            var valueAt = total <= 4 ? at + 8 : raw;
            if (type is 2 or 7 or 1 or 6)
            {
                // Bytes: text, or undefined data (only its length is kept beyond a short prefix).
                var length = (int)Math.Min(total, MaxBytesKept);
                Check(valueAt, length);
                var bytes = data.AsSpan((int)valueAt, length);
                var text = type == 2 ? Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ') : null;
                var numbers = type is 1 or 6 ? bytes.ToArray().Select(b => (double)(type == 6 ? (sbyte)b : b)).ToArray() : [];
                return new TiffEntry(tag, type, count, numbers, text, raw);
            }

            var n = (int)Math.Min(count, MaxNumbers);
            Check(valueAt, (long)size * n);
            var values = new double[n];
            for (var i = 0; i < n; i++)
            {
                var p = valueAt + ((long)i * size);
                values[i] = type switch
                {
                    3 => U16(p),
                    8 => (short)U16(p),
                    4 or 13 => U32(p),
                    9 => (int)U32(p),
                    5 => Ratio(U32(p), U32(p + 4)),
                    10 => Ratio((int)U32(p), (int)U32(p + 4)),
                    11 => BitConverter.Int32BitsToSingle((int)U32(p)),
                    _ => BitConverter.Int64BitsToDouble((long)U64(p)),
                };
            }

            return new TiffEntry(tag, type, count, values, null, raw);
        }

        private static double Ratio(double numerator, double denominator) => denominator == 0 ? double.NaN : numerator / denominator;
    }
}
