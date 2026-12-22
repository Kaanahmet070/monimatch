using System.IO;
using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class PhotoInspectorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_iPhone_jpeg_is_read_and_only_estimated(bool littleEndian)
    {
        var photo = PhotoInspector.Inspect(Fixtures.IPhoneJpeg(little: littleEndian), "IMG_0001.JPG");

        photo.Format.Should().Be(PhotoFormat.Jpeg);
        (photo.Width, photo.Height, photo.BitsPerSample).Should().Be((4032, 3024, 8));
        photo.Encoding.Should().Be(PhotoEncoding.DisplayReferred);
        photo.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
        photo.Status.Should().Be("estimated");
        photo.Capture.IsIPhone.Should().BeTrue();
        photo.Capture.Model.Should().Be("iPhone 17 Pro Max");
        photo.Capture.ExposureSeconds.Should().BeApproximately(1.0 / 120, 1e-12);
        photo.Capture.Iso.Should().Be(50);
        photo.Capture.FNumber.Should().BeApproximately(1.78, 1e-12);
        photo.Capture.FocalLengthMm.Should().BeApproximately(6.86, 1e-12);
        photo.Capture.ExposureBias.Should().Be(0);
        photo.Capture.ManualExposure.Should().BeTrue();
        photo.Capture.ManualWhiteBalance.Should().BeTrue();
        photo.Capture.TakenAt.Should().Be("2026:12:17 14:00:00");
        photo.Capture.Orientation.Should().Be(1);
        photo.Reasons.Should().ContainSingle().Which.Should().Contain("only an estimate");
        photo.Notes.Should().Contain(n => n.Contains("color profile", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_proraw_dng_is_linear_and_measured(bool littleEndian)
    {
        var photo = PhotoInspector.Inspect(Fixtures.ProRaw(little: littleEndian), "IMG_0002.DNG");

        photo.Format.Should().Be(PhotoFormat.Dng);
        (photo.Width, photo.Height, photo.BitsPerSample).Should().Be((8064, 6048, 16));
        photo.Encoding.Should().Be(PhotoEncoding.Linear);
        photo.Compression.Should().Be("lossless JPEG");
        photo.Suitability.Should().Be(PhotoSuitability.Measurable);
        photo.Status.Should().Be("measured_relative");
        photo.Reasons.Should().BeEmpty();
        photo.Notes.Should().Contain("DNG 1.6.0.0 with demosaiced linear data (as Apple ProRAW writes).");
        photo.Capture.IsIPhone.Should().BeTrue();
    }

    [Fact]
    public void A_raw_mosaic_dng_is_measured_too()
    {
        var photo = PhotoInspector.Inspect(Fixtures.ProRaw(photometric: 32803), "raw.dng");

        photo.Suitability.Should().Be(PhotoSuitability.Measurable);
        photo.Notes.Should().Contain(n => n.Contains("raw mosaic", StringComparison.Ordinal));
    }

    [Fact]
    public void A_jpeg_xl_dng_is_refused_with_advice()
    {
        var photo = PhotoInspector.Inspect(Fixtures.ProRaw(compression: 52546), "IMG.DNG");

        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Status.Should().Be("unavailable");
        photo.Compression.Should().Be("JPEG XL");
        photo.Reasons.Should().ContainSingle().Which.Should().Contain("JPEG XL");
    }

    [Fact]
    public void A_dng_whose_main_image_is_not_raw_is_refused()
    {
        var photo = PhotoInspector.Inspect(Fixtures.ProRaw(photometric: 2), "IMG.DNG");

        photo.Encoding.Should().Be(PhotoEncoding.Unknown);
        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Reasons.Should().Contain("The DNG's main image is not linear raw data.");
    }

    [Fact]
    public void A_dng_without_exposure_settings_is_only_estimated()
    {
        var photo = PhotoInspector.Inspect(Fixtures.ProRaw(exif: false), "IMG.DNG");

        photo.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
        photo.Reasons.Should().ContainSingle().Which.Should().Contain("exposure time and ISO");
    }

    [Fact]
    public void A_heic_is_recognised_and_advised_against()
    {
        var photo = PhotoInspector.Inspect(Fixtures.Heic(), "IMG_0003.HEIC");

        photo.Format.Should().Be(PhotoFormat.Heic);
        photo.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
        photo.Notes.Should().ContainSingle().Which.Should().Contain("Most Compatible");
    }

    [Fact]
    public void A_png_is_only_estimated_and_its_exif_is_read()
    {
        var root = Fixtures.IPhoneRoot();
        root.Exif = Fixtures.IPhoneExif();
        var photo = PhotoInspector.Inspect(Fixtures.Png(1920, 1080, Fixtures.Tiff(root)), "shot.png");

        photo.Format.Should().Be(PhotoFormat.Png);
        (photo.Width, photo.Height).Should().Be((1920, 1080));
        photo.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
        photo.Capture.Iso.Should().Be(50);
        photo.Notes.Should().Contain(n => n.Contains("screenshot", StringComparison.Ordinal));
    }

    [Fact]
    public void A_plain_tiff_is_treated_as_processed()
    {
        var root = Fixtures.IPhoneRoot().Long(256, 4032).Long(257, 3024).Short(258, 8, 8, 8).Short(259, 1).Short(262, 2);
        root.Exif = Fixtures.IPhoneExif();
        var photo = PhotoInspector.Inspect(Fixtures.Tiff(root), "export.tif");

        photo.Format.Should().Be(PhotoFormat.Tiff);
        photo.Encoding.Should().Be(PhotoEncoding.DisplayReferred);
        photo.Compression.Should().Be("none");
        photo.Suitability.Should().Be(PhotoSuitability.EstimateOnly);
    }

    [Fact]
    public void The_file_name_is_not_trusted()
    {
        var photo = PhotoInspector.Inspect(Fixtures.Png(1920, 1080), @"..\..\evil\photo.jpg");

        photo.Format.Should().Be(PhotoFormat.Png);
        photo.FileName.Should().Be("photo.jpg");
    }

    [Fact]
    public void A_small_picture_is_refused()
    {
        var photo = PhotoInspector.Inspect(Fixtures.IPhoneJpeg(width: 320, height: 240), "thumb.jpg");

        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Reasons.Should().ContainSingle().Which.Should().Contain("too small (320 × 240)");
    }

    [Fact]
    public void Automatic_exposure_and_other_cameras_are_noted()
    {
        var photo = PhotoInspector.Inspect(Fixtures.IPhoneJpeg(manual: false), "a.jpg");
        photo.Notes.Should().Contain(n => n.Contains("AE/AF lock", StringComparison.Ordinal));

        var root = new Ifd().Ascii(271, "samsung").Ascii(272, "SM-G981B");
        root.Exif = Fixtures.IPhoneExif();
        var samsung = PhotoInspector.Inspect(Fixtures.Jpeg(4000, 3000, Fixtures.Tiff(root)), "s20.jpg");
        samsung.Capture.IsIPhone.Should().BeFalse();
        samsung.Notes.Should().Contain("Not taken with an iPhone (samsung SM-G981B): the import is tuned for iPhone files.");
    }

    [Theory]
    [InlineData(new byte[0], "The file is empty.")]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }, "not a photo")]
    [InlineData(new byte[] { (byte)'M', (byte)'M', 0, 43, 0, 8, 0, 0 }, "BigTIFF")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "no frame header")]
    public void Unusable_files_are_refused_with_a_reason(byte[] data, string reason)
    {
        var photo = PhotoInspector.Inspect(data, "x");

        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Reasons.Should().ContainSingle().Which.Should().Contain(reason);
    }

    [Fact]
    public void Looping_directories_are_refused()
    {
        var photo = PhotoInspector.Inspect(Fixtures.Tiff(new Ifd().Long(256, 4000).Long(330, 8)), "loop.dng");

        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Reasons.Should().ContainSingle().Which.Should().Contain("loop back");
    }

    [Fact]
    public void A_field_pointing_outside_the_file_is_refused()
    {
        var data = Fixtures.ProRaw();
        var photo = PhotoInspector.Inspect(data[..(data.Length - 40)], "cut.dng");

        photo.Suitability.Should().Be(PhotoSuitability.Rejected);
        photo.Reasons.Should().ContainSingle().Which.Should().StartWith("The file is damaged or cut short:");
    }

    [Fact]
    public void Every_truncation_of_every_format_ends_in_a_verdict_not_a_crash()
    {
        foreach (var file in new[] { Fixtures.IPhoneJpeg(), Fixtures.ProRaw(), Fixtures.ProRaw(little: false), Fixtures.Png(1920, 1080), Fixtures.Heic() })
        {
            for (var length = 0; length <= file.Length; length++)
            {
                var photo = PhotoInspector.Inspect(file[..length], "cut");
                (photo.Suitability != PhotoSuitability.Rejected || photo.Reasons.Count > 0).Should().BeTrue();
            }
        }
    }

    [Fact]
    public void Random_damage_ends_in_a_verdict_not_a_crash()
    {
        var random = new Random(20261217);
        foreach (var original in new[] { Fixtures.IPhoneJpeg(), Fixtures.ProRaw(), Fixtures.ProRaw(little: false), Fixtures.Png(1920, 1080) })
        {
            for (var trial = 0; trial < 2000; trial++)
            {
                var data = (byte[])original.Clone();
                for (var flips = random.Next(1, 6); flips > 0; flips--)
                {
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                }

                var photo = PhotoInspector.Inspect(data, "damaged");
                (photo.Suitability != PhotoSuitability.Rejected || photo.Reasons.Count > 0).Should().BeTrue();
            }
        }
    }

    [Fact]
    public void A_file_on_disk_is_inspected_by_its_bytes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"softcal-{Guid.NewGuid():N}.heic");
        File.WriteAllBytes(path, Fixtures.ProRaw());
        try
        {
            var photo = PhotoInspector.Inspect(path);
            photo.Format.Should().Be(PhotoFormat.Dng);
            photo.Bytes.Should().Be(new FileInfo(path).Length);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
