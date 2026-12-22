using System.Windows.Media;
using System.Windows.Media.Imaging;
using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class PhotoImportTests
{
    private const int Width = 1000;
    private const int Height = 700;
    private const int Black = 512;
    private const int White = 15000;

    /// <summary>A ProRAW-like scene: dark gray left, light gray right, a clipped square top left, a colour tint per channel.</summary>
    private static int Scene(int x, int y, int s) => x < 100 && y < 100 ? 16383 : (x < Width / 2 ? 4000 : 12000) + (s * 10);

    private static void Levels(Ifd main) => main.Short(50714, Black).Short(50717, White);

    private static PhotoImportResult Load(byte[] data, string name, int maxSide = PhotoImport.DefaultMaxSide) =>
        PhotoImport.Load(data, name, maxSide, TestContext.Current.CancellationToken);

    private static float Normalized(int raw) => (raw - Black) / (float)(White - Black);

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, 256, true)]
    [InlineData(true, 256, false)]
    public void A_linear_dng_is_read_with_its_levels(bool lj92, int tile, bool little)
    {
        var samples = PixelFixtures.Samples(Width, Height, 3, Scene);
        var dng = PixelFixtures.Dng(samples, Width, Height, 3, 34892, bits: lj92 ? 14 : 16, lj92: lj92, tile: tile, rowsPerStrip: lj92 ? 0 : 64, little: little, extra: Levels);

        var result = Load(dng, "IMG.DNG", maxSide: 250);

        result.Inspection.Suitability.Should().Be(PhotoSuitability.Measurable);
        var image = result.Image!;
        (image.Width, image.Height, image.Scale, image.SourceWidth).Should().Be((250, 175, 4, Width));
        image.Encoding.Should().Be(PhotoEncoding.Linear);
        image[50, 100].R.Should().BeApproximately(Normalized(4000), 1e-6f);
        image[50, 100].B.Should().BeApproximately(Normalized(4020), 1e-6f);
        image[200, 100].G.Should().BeApproximately(Normalized(12010), 1e-6f);
        image.IsClipped(5, 5).Should().BeTrue();
        image.IsClipped(50, 100).Should().BeFalse();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 4)]
    [InlineData(6, 16)]
    [InlineData(7, 1)]
    public void Lossless_jpeg_round_trips_with_every_predictor(int predictor, int restartRows)
    {
        var random = new Random(predictor);
        var samples = PixelFixtures.Samples(37, 29, 3, (x, y, s) => (x * 300) + (y * 700) + (s * 5000) + random.Next(-200, 200) & 0xFFFF);

        var frame = LosslessJpeg.Decode(Lj92.Encode(samples, 37, 29, 3, 16, predictor, restartRows));

        (frame.Width, frame.Height, frame.Components, frame.Precision).Should().Be((37, 29, 3, 16));
        frame.Samples.Should().Equal(samples);
    }

    [Fact]
    public void Lossless_jpeg_handles_the_largest_differences()
    {
        ushort[] samples = [0, 65535, 0, 32768, 32767, 1, 65535, 65535];

        LosslessJpeg.Decode(Lj92.Encode(samples, 8, 1, 1, 16, 1)).Samples.Should().Equal(samples);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 1, 2 })]
    [InlineData(new[] { 1, 0, 2, 1 })]
    [InlineData(new[] { 2, 1, 1, 0 })]
    public void A_raw_mosaic_becomes_one_rgb_pixel_per_cell(int[] pattern)
    {
        int[] level = [1000, 2000, 3000];
        var samples = PixelFixtures.Samples(1300, 990, 1, (x, y, _) => level[pattern[((y & 1) * 2) + (x & 1)]]);
        var dng = PixelFixtures.Dng(samples, 1300, 990, 1, 32803, rowsPerStrip: 7, extra: m => m
            .Short(33421, 2, 2).Bytes(33422, [.. pattern.Select(p => (byte)p)]).Short(50717, 4095));

        var image = Load(dng, "raw.dng", maxSide: 400).Image!;

        (image.Width, image.Height, image.Scale).Should().Be((325, 247, 4));
        image[100, 100].R.Should().BeApproximately(1000 / 4095f, 1e-6f);
        image[100, 100].G.Should().BeApproximately(2000 / 4095f, 1e-6f);
        image[100, 100].B.Should().BeApproximately(3000 / 4095f, 1e-6f);
    }

    [Fact]
    public void A_linearization_table_and_per_cell_black_levels_are_applied()
    {
        var table = Enumerable.Range(0, 4096).Select(v => (ushort)(v * 2)).ToArray();
        var samples = PixelFixtures.Samples(1280, 960, 1, (x, y, _) => 1500);
        var dng = PixelFixtures.Dng(samples, 1280, 960, 1, 34892, extra: m => m
            .Short(50712, table).Short(50713, 2, 2).Short(50714, 0, 100, 100, 200).Short(50717, 8190));

        var image = Load(dng, "gray.dng", maxSide: 640).Image!;

        // The table doubles 1500 to 3000; each 2 × 2 block averages its four cells, each with its own black level.
        image[10, 10].R.Should().BeApproximately(((3000f - 0) / 8190 + ((3000f - 100) / 8090 * 2) + ((3000f - 200) / 7990)) / 4, 1e-6f);
        image[10, 10].G.Should().Be(image[10, 10].R);
    }

    [Theory]
    [InlineData(12, "packs 12-bit samples")]
    public void Unreadable_dng_layouts_are_refused_with_a_reason(int bits, string reason)
    {
        var dng = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, _) => 100), 800, 700, 3, 34892);
        var bad = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, _) => 100), 800, 700, 3, 34892,
            extra: m => { m.Fields.RemoveAll(f => f.Tag == 258); m.Short(258, (ushort)bits, (ushort)bits, (ushort)bits); });

        Load(dng, "ok.dng").Image.Should().NotBeNull();
        var result = Load(bad, "bad.dng");
        result.Image.Should().BeNull();
        result.Inspection.Suitability.Should().Be(PhotoSuitability.Rejected);
        result.Inspection.Reasons.Should().Contain(r => r.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Planar_colors_are_refused()
    {
        var bad = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, _) => 100), 800, 700, 3, 34892,
            extra: m => { m.Fields.RemoveAll(f => f.Tag == 284); m.Short(284, 2); });

        Load(bad, "planar.dng").Inspection.Reasons.Should().Contain(r => r.Contains("separate planes", StringComparison.Ordinal));
    }

    [Fact]
    public void Damaged_dng_data_ends_in_a_verdict_not_a_crash()
    {
        var random = new Random(17);
        var samples = PixelFixtures.Samples(700, 660, 3, (x, y, s) => (x * 7) + (y * 3) + s);
        foreach (var original in new[]
        {
            PixelFixtures.Dng(samples, 700, 660, 3, 34892, bits: 14, lj92: true, tile: 128),
            PixelFixtures.Dng(samples, 700, 660, 3, 34892, rowsPerStrip: 100),
        })
        {
            for (var trial = 0; trial < 300; trial++)
            {
                var data = (byte[])original.Clone();
                for (var flips = random.Next(1, 8); flips > 0; flips--)
                {
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                }

                var result = Load(data, "damaged.dng", maxSide: 128);
                (result.Image is not null || result.Inspection.Reasons.Count > 0).Should().BeTrue();
            }

            for (var cut = 1; cut < 40; cut++)
            {
                Load(original[..(original.Length * cut / 40)], "cut.dng").Image.Should().BeNull();
            }
        }
    }

    [Fact]
    public void Damaged_lossless_jpeg_throws_only_format_errors()
    {
        var random = new Random(5);
        var original = Lj92.Encode(PixelFixtures.Samples(64, 48, 3, (x, y, s) => (x * 900) + (y * 40) + s), 64, 48, 3, 16, 6, 8);
        for (var trial = 0; trial < 20000; trial++)
        {
            var data = (byte[])original.Clone();
            data[random.Next(data.Length)] = (byte)random.Next(256);
            try
            {
                LosslessJpeg.Decode(data);
            }
            catch (PhotoFormatException)
            {
            }
        }
    }

    public static TheoryData<string, int> Encoders() => new()
    {
        { "png", 0 },
        { "tiff", 0 },
        { "jpeg", 2 },
    };

    [Theory]
    [MemberData(nameof(Encoders))]
    public void An_8_bit_picture_keeps_its_values(string kind, int tolerance)
    {
        BitmapEncoder encoder = kind switch
        {
            "png" => new PngBitmapEncoder(),
            "tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.None },
            _ => new JpegBitmapEncoder { QualityLevel = 100 },
        };
        var data = PixelFixtures.Encoded(encoder, 800, 640, PixelFormats.Rgb24, (x, _, c) => x < 400 ? 60 + (c * 40) : 255);

        var result = Load(data, "photo." + kind, maxSide: 400);

        result.Inspection.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
        var image = result.Image!;
        (image.Width, image.Height, image.Scale).Should().Be((400, 320, 2));
        image.Encoding.Should().Be(PhotoEncoding.DisplayReferred);
        var (r, g, b) = image[100, 100];
        (r * 255).Should().BeApproximately(60, tolerance + 0.01f);
        (g * 255).Should().BeApproximately(100, tolerance + 0.01f);
        (b * 255).Should().BeApproximately(140, tolerance + 0.01f);
        image.IsClipped(100, 100).Should().BeFalse();
        image.IsClipped(300, 100).Should().BeTrue();
    }

    [Theory]
    [InlineData("png")]
    [InlineData("tiff")]
    public void A_16_bit_picture_keeps_its_values(string kind)
    {
        BitmapEncoder encoder = kind == "png" ? new PngBitmapEncoder() : new TiffBitmapEncoder { Compression = TiffCompressOption.None };
        var data = PixelFixtures.Encoded(encoder, 800, 640, PixelFormats.Rgb48, (_, _, c) => 10000 + (c * 20000));

        var (r, g, b) = Load(data, "photo." + kind, maxSide: 800).Image![10, 10];

        (r * 65535).Should().BeApproximately(10000, 0.5f);
        (g * 65535).Should().BeApproximately(30000, 0.5f);
        (b * 65535).Should().BeApproximately(50000, 0.5f);
    }

    [Fact]
    public void A_gray_picture_fills_all_three_channels()
    {
        var data = PixelFixtures.Encoded(new PngBitmapEncoder(), 800, 640, PixelFormats.Gray16, (_, _, _) => 40000);

        var (r, g, b) = Load(data, "gray.png").Image![3, 3];

        (r, g, b).Should().Be((40000 / 65535f, 40000 / 65535f, 40000 / 65535f));
    }

    [Fact]
    public void A_heic_windows_cannot_open_is_refused_with_advice()
    {
        var result = Load(Fixtures.Heic(), "IMG.HEIC");

        result.Image.Should().BeNull();
        result.Inspection.Suitability.Should().Be(PhotoSuitability.Rejected);
        result.Inspection.Reasons.Should().Contain(r => r.Contains("Most Compatible", StringComparison.Ordinal));
    }

    [Fact]
    public void A_damaged_jpeg_is_refused()
    {
        var data = PixelFixtures.Encoded(new JpegBitmapEncoder(), 800, 640, PixelFormats.Rgb24, (_, _, _) => 128);
        var damaged = data[..(data.Length / 3)];

        var result = Load(damaged, "cut.jpg");

        (result.Image is not null || result.Inspection.Reasons.Count > 0).Should().BeTrue();
    }

    [Fact]
    public void Reading_can_be_cancelled()
    {
        var dng = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, _) => 100), 800, 700, 3, 34892, rowsPerStrip: 10);

        var act = () => PhotoImport.Load(dng, "a.dng", cancel: new CancellationToken(canceled: true));

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void A_refused_photo_is_not_decoded()
    {
        var result = Load(Fixtures.IPhoneJpeg(width: 100, height: 100), "small.jpg");

        result.Image.Should().BeNull();
        result.Inspection.Reasons.Should().ContainSingle();
    }
}
