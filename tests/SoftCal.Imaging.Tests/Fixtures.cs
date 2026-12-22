using System.Buffers.Binary;
using System.Text;

namespace SoftCal.Imaging.Tests;

/// <summary>A TIFF directory to build: fields, an optional EXIF directory and one optional sub-directory.</summary>
internal sealed class Ifd
{
    public List<(ushort Tag, ushort Type, uint Count, byte[] Bytes)> Fields { get; } = [];

    public Ifd? Exif { get; set; }

    public Ifd? Sub { get; set; }

    public Ifd Short(ushort tag, params ushort[] values) => Add(tag, 3, values.Length, values.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) }));

    public Ifd Long(ushort tag, params uint[] values) => Add(tag, 4, values.Length, values.SelectMany(BitConverter.GetBytes));

    public Ifd Rational(ushort tag, uint numerator, uint denominator) => Add(tag, 5, 1, BitConverter.GetBytes(numerator).Concat(BitConverter.GetBytes(denominator)));

    public Ifd SRational(ushort tag, int numerator, int denominator) => Add(tag, 10, 1, BitConverter.GetBytes(numerator).Concat(BitConverter.GetBytes(denominator)));

    /// <summary>Signed fractions in ten-thousandths.</summary>
    public Ifd SRationals(ushort tag, params double[] values) =>
        Add(tag, 10, values.Length, values.SelectMany(v => BitConverter.GetBytes((int)Math.Round(v * 10000)).Concat(BitConverter.GetBytes(10000))));

    public Ifd Ascii(ushort tag, string text) => Add(tag, 2, text.Length + 1, Encoding.ASCII.GetBytes(text + "\0"));

    public Ifd Bytes(ushort tag, params byte[] values) => Add(tag, 1, values.Length, values);

    // Little-endian payloads; Build swaps them for big-endian files.
    private Ifd Add(ushort tag, ushort type, int count, IEnumerable<byte> bytes)
    {
        Fields.Add((tag, type, (uint)count, [.. bytes]));
        return this;
    }
}

/// <summary>Builds small, exact photo files in memory: TIFF/DNG structures, JPEG and PNG wrappers, a HEIC header.</summary>
internal static class Fixtures
{
    public static byte[] Tiff(Ifd root, bool little = true)
    {
        var offsets = new Dictionary<Ifd, int>();
        var position = 8;
        void Layout(Ifd d)
        {
            offsets[d] = position;
            position += 2 + (12 * Count(d)) + 4;
            foreach (var f in d.Fields.Where(f => f.Bytes.Length > 4))
            {
                position += f.Bytes.Length + (f.Bytes.Length & 1);
            }

            if (d.Exif is { } e)
            {
                Layout(e);
            }

            if (d.Sub is { } s)
            {
                Layout(s);
            }
        }

        Layout(root);
        var buffer = new byte[position];
        "II*\0"u8.CopyTo(buffer);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)offsets[root]);
        foreach (var (d, at) in offsets)
        {
            var fields = d.Fields.ToList();
            if (d.Exif is { } e)
            {
                fields.Add((34665, 4, 1, BitConverter.GetBytes((uint)offsets[e])));
            }

            if (d.Sub is { } s)
            {
                fields.Add((330, 4, 1, BitConverter.GetBytes((uint)offsets[s])));
            }

            fields.Sort((a, b) => a.Tag.CompareTo(b.Tag));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(at), (ushort)fields.Count);
            var data = at + 2 + (12 * fields.Count) + 4;
            for (var i = 0; i < fields.Count; i++)
            {
                var (tag, type, count, bytes) = fields[i];
                var entry = at + 2 + (12 * i);
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(entry), tag);
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(entry + 2), type);
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(entry + 4), count);
                if (bytes.Length <= 4)
                {
                    bytes.CopyTo(buffer, entry + 8);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(entry + 8), (uint)data);
                    bytes.CopyTo(buffer, data);
                    data += bytes.Length + (bytes.Length & 1);
                }
            }
        }

        return little ? buffer : ToBigEndian(root, buffer, offsets);
    }

    private static int Count(Ifd d) => d.Fields.Count + (d.Exif is null ? 0 : 1) + (d.Sub is null ? 0 : 1);

    /// <summary>The same file in Motorola byte order: header, entry headers and every numeric value swapped.</summary>
    private static byte[] ToBigEndian(Ifd root, byte[] little, Dictionary<Ifd, int> offsets)
    {
        var big = (byte[])little.Clone();
        "MM\0*"u8.CopyTo(big);
        BinaryPrimitives.WriteUInt32BigEndian(big.AsSpan(4), (uint)offsets[root]);
        foreach (var at in offsets.Values)
        {
            var count = BinaryPrimitives.ReadUInt16LittleEndian(little.AsSpan(at));
            BinaryPrimitives.WriteUInt16BigEndian(big.AsSpan(at), count);
            for (var i = 0; i < count; i++)
            {
                var entry = at + 2 + (12 * i);
                var type = BinaryPrimitives.ReadUInt16LittleEndian(little.AsSpan(entry + 2));
                var n = BinaryPrimitives.ReadUInt32LittleEndian(little.AsSpan(entry + 4));
                foreach (var k in new[] { 0, 2 })
                {
                    BinaryPrimitives.WriteUInt16BigEndian(big.AsSpan(entry + k), BinaryPrimitives.ReadUInt16LittleEndian(little.AsSpan(entry + k)));
                }

                BinaryPrimitives.WriteUInt32BigEndian(big.AsSpan(entry + 4), n);
                var (size, words) = type switch { 3 => (2, 1), 4 => (4, 1), 5 or 10 => (8, 2), _ => (1, 0) };
                var total = size * (int)n;
                var valueAt = total <= 4 ? entry + 8 : (int)BinaryPrimitives.ReadUInt32LittleEndian(little.AsSpan(entry + 8));
                if (total > 4)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(big.AsSpan(entry + 8), (uint)valueAt);
                }

                if (words == 0)
                {
                    continue;
                }

                var step = size / words;
                for (var p = valueAt; p < valueAt + total; p += step)
                {
                    if (step == 2)
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(big.AsSpan(p), BinaryPrimitives.ReadUInt16LittleEndian(little.AsSpan(p)));
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(big.AsSpan(p), BinaryPrimitives.ReadUInt32LittleEndian(little.AsSpan(p)));
                    }
                }
            }
        }

        return big;
    }

    /// <summary>The EXIF an iPhone writes for a 1× shot (manual exposure and white balance unless told otherwise).</summary>
    public static Ifd IPhoneExif(uint exposureDenominator = 120, ushort iso = 50, bool manual = true, ushort focalTenths = 686) => new Ifd()
        .Rational(33434, 1, exposureDenominator)
        .Rational(33437, 178, 100)
        .Short(34855, iso)
        .Ascii(36867, "2026:12:17 14:00:00")
        .SRational(37380, 0, 1)
        .Rational(37386, focalTenths, 100)
        .Short(41986, manual ? (ushort)1 : (ushort)0)
        .Short(41987, manual ? (ushort)1 : (ushort)0)
        .Ascii(42036, "iPhone 17 Pro Max back triple camera 6.86mm f/1.78");

    public static Ifd IPhoneRoot() => new Ifd().Ascii(271, "Apple").Ascii(272, "iPhone 17 Pro Max").Short(274, 1).Ascii(305, "26.2");

    public static byte[] Jpeg(int width, int height, byte[]? exifTiff, bool icc = true)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        if (exifTiff is not null)
        {
            Segment(bytes, 0xE1, [.. "Exif\0\0"u8.ToArray(), .. exifTiff]);
        }

        if (icc)
        {
            Segment(bytes, 0xE2, [.. "ICC_PROFILE\0"u8.ToArray(), 1, 1, 0, 0, 0, 0]);
        }

        Segment(bytes, 0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1]);
        Segment(bytes, 0xDA, [3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0]);
        bytes.AddRange([0x12, 0x34, 0x56, 0xFF, 0xD9]);
        return [.. bytes];
    }

    private static void Segment(List<byte> bytes, byte marker, byte[] body)
    {
        bytes.AddRange([0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2)]);
        bytes.AddRange(body);
    }

    public static byte[] Png(int width, int height, byte[]? exifTiff = null)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Chunk(bytes, "IHDR", [.. BigEndian((uint)width), .. BigEndian((uint)height), 8, 2, 0, 0, 0]);
        if (exifTiff is not null)
        {
            Chunk(bytes, "eXIf", exifTiff);
        }

        Chunk(bytes, "IDAT", [0, 0]);
        Chunk(bytes, "IEND", []);
        return [.. bytes];
    }

    private static void Chunk(List<byte> bytes, string type, byte[] body)
    {
        bytes.AddRange(BigEndian((uint)body.Length));
        bytes.AddRange(Encoding.ASCII.GetBytes(type));
        bytes.AddRange(body);
        bytes.AddRange([0, 0, 0, 0]); // CRC: not checked by the inspector.
    }

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public static byte[] Heic() => [0, 0, 0, 24, .. "ftypheic"u8.ToArray(), 0, 0, 0, 0, .. "mif1heic"u8.ToArray(), 0, 0, 0, 8, .. "meta"u8.ToArray()];

    /// <summary>A ProRAW-like DNG: a small preview in IFD0, the full linear image in a sub-directory.</summary>
    public static byte[] ProRaw(ushort compression = 7, ushort photometric = 34892, bool exif = true, bool little = true)
    {
        var root = IPhoneRoot().Long(254, 1).Long(256, 1008).Long(257, 756).Bytes(50706, 1, 6, 0, 0).Ascii(50708, "iPhone 17 Pro Max");
        root.Exif = exif ? IPhoneExif() : null;
        root.Sub = new Ifd().Long(254, 0).Long(256, 8064).Long(257, 6048).Short(258, 16, 16, 16).Short(259, compression).Short(262, photometric).Short(277, 3);
        return Tiff(root, little);
    }

    public static byte[] IPhoneJpeg(int width = 4032, int height = 3024, uint exposureDenominator = 120, ushort iso = 50, bool manual = true, ushort focalTenths = 686, bool little = true)
    {
        var root = IPhoneRoot();
        root.Exif = IPhoneExif(exposureDenominator, iso, manual, focalTenths);
        return Jpeg(width, height, Tiff(root, little));
    }
}
