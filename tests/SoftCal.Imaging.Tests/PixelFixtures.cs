using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SoftCal.Imaging.Tests;

/// <summary>A lossless JPEG (process 14) encoder for tests: one fixed Huffman table, any predictor, optional restarts.</summary>
internal static class Lj92
{
    public static byte[] Encode(ushort[] samples, int width, int height, int components, int precision, int predictor, int restartRows = 0)
    {
        var output = new List<byte> { 0xFF, 0xD8 };
        Segment(output, 0xC3, [(byte)precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components, .. Enumerable.Range(0, components).SelectMany(c => new byte[] { (byte)(c + 1), 0x11, 0 })]);
        Segment(output, 0xC4, [0x00, 0, 0, 0, 0, 17, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. Enumerable.Range(0, 17).Select(s => (byte)s)]);
        if (restartRows > 0)
        {
            var interval = restartRows * width;
            Segment(output, 0xDD, [(byte)(interval >> 8), (byte)interval]);
        }

        Segment(output, 0xDA, [(byte)components, .. Enumerable.Range(0, components).SelectMany(c => new byte[] { (byte)(c + 1), 0x00 }), (byte)predictor, 0, 0]);
        var bits = new BitWriter(output);
        var row = width * components;
        var initial = 1 << (precision - 1);
        for (var y = 0; y < height; y++)
        {
            var firstLine = y == 0;
            if (restartRows > 0 && y > 0 && y % restartRows == 0)
            {
                bits.Flush();
                output.AddRange([0xFF, (byte)(0xD0 + ((y / restartRows) - 1) % 8)]);
                firstLine = true;
            }

            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < components; c++)
                {
                    var i = (y * row) + (x * components) + c;
                    int prediction;
                    if (firstLine)
                    {
                        prediction = x == 0 ? initial : samples[i - components];
                    }
                    else if (x == 0)
                    {
                        prediction = samples[i - row];
                    }
                    else
                    {
                        int a = samples[i - components], b = samples[i - row], d = samples[i - row - components];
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

                    var diff = (((samples[i] - prediction) % 65536) + 65536) % 65536;
                    if (diff >= 32768)
                    {
                        diff -= 65536;
                    }

                    var ssss = diff == 0 ? 0 : diff == -32768 ? 16 : 32 - int.LeadingZeroCount(Math.Abs(diff));
                    bits.Write(ssss, 5);
                    if (ssss is > 0 and < 16)
                    {
                        bits.Write(diff > 0 ? diff : diff + (1 << ssss) - 1, ssss);
                    }
                }
            }
        }

        bits.Flush();
        output.AddRange([0xFF, 0xD9]);
        return [.. output];
    }

    private static void Segment(List<byte> output, byte marker, byte[] body)
    {
        output.AddRange([0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2)]);
        output.AddRange(body);
    }

    private sealed class BitWriter(List<byte> output)
    {
        private int _buffer;
        private int _count;

        public void Write(int value, int bits)
        {
            for (var b = bits - 1; b >= 0; b--)
            {
                _buffer = (_buffer << 1) | ((value >> b) & 1);
                if (++_count == 8)
                {
                    Emit();
                }
            }
        }

        public void Flush()
        {
            while (_count != 0)
            {
                Write(1, 1);
            }
        }

        private void Emit()
        {
            output.Add((byte)_buffer);
            if (_buffer == 0xFF)
            {
                output.Add(0);
            }

            _buffer = 0;
            _count = 0;
        }
    }
}

/// <summary>DNG files with real pixel data, and pictures written by Windows' own encoders.</summary>
internal static class PixelFixtures
{
    /// <summary>Samples of a picture (row-major, interleaved) from a function of (x, y, sample).</summary>
    public static ushort[] Samples(int width, int height, int spp, Func<int, int, int, int> value)
    {
        var samples = new ushort[width * height * spp];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var s = 0; s < spp; s++)
                {
                    samples[(((y * width) + x) * spp) + s] = (ushort)value(x, y, s);
                }
            }
        }

        return samples;
    }

    /// <summary>The samples of one tile or strip, padded with zeros past the picture's edge.</summary>
    public static ushort[] Cut(ushort[] samples, int width, int height, int spp, int x0, int y0, int w, int h)
    {
        var piece = new ushort[w * h * spp];
        for (var j = 0; j < h; j++)
        {
            for (var i = 0; i < w; i++)
            {
                if (x0 + i < width && y0 + j < height)
                {
                    Array.Copy(samples, (((y0 + j) * width) + x0 + i) * spp, piece, ((j * w) + i) * spp, spp);
                }
            }
        }

        return piece;
    }

    public static byte[] Bytes16(ushort[] samples, bool little) =>
        [.. samples.SelectMany(v => little ? new[] { (byte)v, (byte)(v >> 8) } : [(byte)(v >> 8), (byte)v])];

    /// <summary>
    /// A DNG whose main image is a sub-directory holding <paramref name="samples"/>: tiled (lossless JPEG or not) or in
    /// strips. <paramref name="extra"/> adds or overrides tags of the main image.
    /// </summary>
    public static byte[] Dng(ushort[] samples, int width, int height, int spp, ushort photometric, int bits = 16, bool lj92 = false,
        int tile = 0, int rowsPerStrip = 0, int predictor = 1, int restartRows = 0, bool little = true, Action<Ifd>? extra = null, Action<Ifd>? rootExtra = null)
    {
        var main = new Ifd().Long(254, 0).Long(256, (uint)width).Long(257, (uint)height)
            .Short(258, [.. Enumerable.Repeat((ushort)bits, spp)]).Short(259, lj92 ? (ushort)7 : (ushort)1)
            .Short(262, photometric).Short(277, (ushort)spp).Short(284, 1);
        extra?.Invoke(main);

        var pieces = new List<byte[]>();
        var (pw, ph) = tile > 0 ? (tile, tile) : (width, rowsPerStrip > 0 ? rowsPerStrip : height);
        for (var y0 = 0; y0 < height; y0 += ph)
        {
            for (var x0 = 0; x0 < width; x0 += pw)
            {
                var h = tile > 0 ? ph : Math.Min(ph, height - y0);
                var piece = Cut(samples, width, height, spp, x0, y0, pw, h);
                pieces.Add(lj92 ? Lj92.Encode(piece, pw, h, spp, bits, predictor, restartRows)
                    : bits == 8 ? [.. piece.Select(v => (byte)v)] : Bytes16(piece, little));
            }
        }

        if (tile > 0)
        {
            main.Long(322, (uint)tile).Long(323, (uint)tile);
        }
        else
        {
            main.Long(278, (uint)ph);
        }

        ushort offsetsTag = tile > 0 ? (ushort)324 : (ushort)273, countsTag = tile > 0 ? (ushort)325 : (ushort)279;
        main.Long(offsetsTag, new uint[pieces.Count]).Long(countsTag, [.. pieces.Select(p => (uint)p.Length)]);
        var root = Fixtures.IPhoneRoot().Long(254, 1).Long(256, 256).Long(257, 192).Bytes(50706, 1, 6, 0, 0);
        root.Exif = Fixtures.IPhoneExif();
        root.Sub = main;
        rootExtra?.Invoke(root);
        var header = Fixtures.Tiff(root, little);

        var at = (uint)header.Length;
        var offsets = new uint[pieces.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            offsets[i] = at;
            at += (uint)pieces[i].Length;
        }

        main.Fields.RemoveAll(f => f.Tag == offsetsTag);
        main.Long(offsetsTag, offsets);
        return [.. Fixtures.Tiff(root, little), .. pieces.SelectMany(p => p)];
    }

    /// <summary>A picture written by Windows' own encoder (PNG, JPEG or TIFF) in the given pixel format.</summary>
    public static byte[] Encoded(BitmapEncoder encoder, int width, int height, PixelFormat format, Func<int, int, int, int> value)
    {
        var channels = format.BitsPerPixel / (format == PixelFormats.Gray16 || format == PixelFormats.Rgb48 ? 16 : 8);
        var wide = format == PixelFormats.Gray16 || format == PixelFormats.Rgb48;
        var stride = width * channels * (wide ? 2 : 1);
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < channels; c++)
                {
                    var v = value(x, y, c);
                    var at = (y * stride) + (((x * channels) + c) * (wide ? 2 : 1));
                    pixels[at] = (byte)v;
                    if (wide)
                    {
                        pixels[at + 1] = (byte)(v >> 8);
                    }
                }
            }
        }

        var source = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
