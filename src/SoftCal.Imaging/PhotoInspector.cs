using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace SoftCal.Imaging;

/// <summary>
/// Looks at a photo file before any pixel is decoded: what it is (by its bytes), its size and bits, whether its values
/// are linear, its capture settings, and whether SoftCal can measure with it. Reads only; never trusts the file name or
/// the file's own sizes and offsets beyond what the data holds.
/// </summary>
public static class PhotoInspector
{
    /// <summary>Larger files are refused before they are read (a 48 MP ProRAW DNG is about 75–100 MB).</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    /// <summary>Smaller pictures cannot hold the patterns with enough pixels per patch.</summary>
    public const int MinSide = 640;

    private static readonly string[] HeifBrands = ["heic", "heix", "hevc", "hevx", "heim", "heis", "mif1", "msf1"];

    /// <summary>Inspects a file on disk (read whole, up to <see cref="MaxBytes"/>).</summary>
    public static PhotoInspection Inspect(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var name = Path.GetFileName(path);
        var length = new FileInfo(path).Length;
        if (length > MaxBytes)
        {
            return Refused(name, length, PhotoFormat.Unknown, F($"The file is larger than {MaxBytes / (1024 * 1024)} MB."));
        }

        return Inspect(File.ReadAllBytes(path), name);
    }

    /// <summary>Inspects a photo's bytes; <paramref name="fileName"/> is only shown, never trusted.</summary>
    public static PhotoInspection Inspect(byte[] data, string fileName)
    {
        ArgumentNullException.ThrowIfNull(data);
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (data.Length == 0)
        {
            return Refused(name, 0, PhotoFormat.Unknown, "The file is empty.");
        }

        if (data.LongLength > MaxBytes)
        {
            return Refused(name, data.LongLength, PhotoFormat.Unknown, F($"The file is larger than {MaxBytes / (1024 * 1024)} MB."));
        }

        var format = Sniff(data);
        try
        {
            return format switch
            {
                PhotoFormat.Jpeg => Jpeg(data, name),
                PhotoFormat.Png => Png(data, name),
                PhotoFormat.Tiff => Tiff(data, name),
                PhotoFormat.Heic => Heic(data, name),
                _ => Refused(name, data.LongLength, PhotoFormat.Unknown, "This file is not a photo SoftCal can read (JPEG, PNG, TIFF, DNG or HEIC)."),
            };
        }
        catch (PhotoFormatException ex)
        {
            return Refused(name, data.LongLength, format, F($"The file is damaged or cut short: {ex.Message}"));
        }
    }

    /// <summary>The format by the file's first bytes. TIFF and DNG look alike here; <see cref="Tiff"/> tells them apart.</summary>
    public static PhotoFormat Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return PhotoFormat.Jpeg;
        }

        if (data.Length >= 8 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return PhotoFormat.Png;
        }

        if (data.Length >= 4 && ((data[0] == 'I' && data[1] == 'I' && data[2] is 42 or 43 && data[3] == 0) || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] is 42 or 43)))
        {
            return PhotoFormat.Tiff;
        }

        if (data.Length >= 12 && data[4..8].SequenceEqual("ftyp"u8) && HeifBrands.Contains(Encoding.ASCII.GetString(data[8..12])))
        {
            return PhotoFormat.Heic;
        }

        return PhotoFormat.Unknown;
    }

    private static PhotoInspection Jpeg(byte[] data, string name)
    {
        int? width = null, height = null, bits = null;
        var capture = PhotoCapture.None;
        var notes = new List<string>();
        var at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
            {
                throw new PhotoFormatException("A JPEG marker is missing.");
            }

            var marker = data[at + 1];
            if (marker == 0xFF)
            {
                at++; // Fill byte.
                continue;
            }

            if (marker is 0xD9 or 0xDA)
            {
                break; // End of image, or start of the compressed data: everything SoftCal reads comes before.
            }

            if (marker is >= 0xD0 and <= 0xD7 or 0x01)
            {
                at += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 2, 2));
            if (length < 2 || at + 2 + length > data.Length)
            {
                throw new PhotoFormatException("A JPEG segment runs past the end of the file.");
            }

            var body = data.AsSpan(at + 4, length - 2);
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC && body.Length >= 5)
            {
                bits = body[0];
                height = BinaryPrimitives.ReadUInt16BigEndian(body[1..3]);
                width = BinaryPrimitives.ReadUInt16BigEndian(body[3..5]);
            }
            else if (marker == 0xE1 && body.Length > 6 && body[..6].SequenceEqual("Exif\0\0"u8))
            {
                capture = Capture(TiffReader.Read(body[6..]));
            }
            else if (marker == 0xE2 && body.Length > 12 && body[..12].SequenceEqual("ICC_PROFILE\0"u8) && !notes.Contains(IccNote))
            {
                notes.Add(IccNote);
            }

            at += 2 + length;
        }

        if (width is null || height is null)
        {
            throw new PhotoFormatException("The JPEG has no frame header.");
        }

        return Judge(name, data.LongLength, PhotoFormat.Jpeg, width, height, bits, PhotoEncoding.DisplayReferred, "JPEG", capture, notes);
    }

    private const string IccNote = "It carries a color profile (iPhone photos are usually Display P3); SoftCal compares grays, which do not depend on it.";

    private static PhotoInspection Png(byte[] data, string name)
    {
        int? width = null, height = null, bits = null;
        var capture = PhotoCapture.None;
        var notes = new List<string>();
        var at = 8;
        for (var chunks = 0; at + 8 <= data.Length && chunks < 10_000; chunks++)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at, 4));
            var type = Encoding.ASCII.GetString(data, at + 4, 4);
            if (length > int.MaxValue || at + 12L + length > data.Length)
            {
                throw new PhotoFormatException("A PNG chunk runs past the end of the file.");
            }

            var body = data.AsSpan(at + 8, (int)length);
            switch (type)
            {
                case "IHDR" when body.Length >= 13:
                    width = (int)BinaryPrimitives.ReadUInt32BigEndian(body[..4]);
                    height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..8]);
                    bits = body[8];
                    break;
                case "eXIf":
                    capture = Capture(TiffReader.Read(body));
                    break;
                case "iCCP":
                    notes.Add(IccNote);
                    break;
                case "IEND":
                    at = data.Length;
                    continue;
            }

            at += 12 + (int)length;
        }

        if (width is null || height is null)
        {
            throw new PhotoFormatException("The PNG has no header chunk.");
        }

        notes.Add("A PNG is usually a screenshot or an exported copy: the camera's own file (DNG or JPEG) is better.");
        return Judge(name, data.LongLength, PhotoFormat.Png, width, height, bits, PhotoEncoding.DisplayReferred, "PNG", capture, notes);
    }

    private static PhotoInspection Tiff(byte[] data, string name)
    {
        var root = TiffReader.Read(data);
        var dng = root.Has(TiffReader.DngVersion);
        var main = TiffReader.MainImage(root);
        var photometric = (int?)main.Number(TiffReader.PhotometricInterpretation);
        var compression = (int?)main.Number(TiffReader.Compression);
        var encoding = dng && photometric is 32803 or 34892 ? PhotoEncoding.Linear : dng ? PhotoEncoding.Unknown : PhotoEncoding.DisplayReferred;
        var notes = new List<string>();
        if (dng)
        {
            var version = string.Join('.', root.Numbers(TiffReader.DngVersion).Take(4).Select(v => ((int)v).ToString(CultureInfo.InvariantCulture)));
            notes.Add(photometric switch
            {
                34892 => F($"DNG {version} with demosaiced linear data (as Apple ProRAW writes)."),
                32803 => F($"DNG {version} with the sensor's raw mosaic."),
                _ => F($"DNG {version} whose main image is not raw data (photometric {photometric?.ToString(CultureInfo.InvariantCulture) ?? "missing"})."),
            });
        }
        else
        {
            notes.Add("A TIFF from an app may hold processed or linear data; SoftCal treats it as processed.");
        }

        var inspection = Judge(
            name,
            data.LongLength,
            dng ? PhotoFormat.Dng : PhotoFormat.Tiff,
            (int?)main.Number(TiffReader.ImageWidth),
            (int?)main.Number(TiffReader.ImageLength),
            (int?)main.Number(TiffReader.BitsPerSample),
            encoding,
            CompressionName(compression),
            Capture(root),
            notes);

        if (dng && compression == 52546)
        {
            return inspection with
            {
                Suitability = PhotoSuitability.Rejected,
                Reasons = [.. inspection.Reasons, "This DNG is compressed with JPEG XL, which SoftCal cannot decode yet. Shoot ProRAW with the 'Lossless' setting if the phone offers it, or a JPEG for an estimate."],
            };
        }

        return dng && encoding != PhotoEncoding.Linear
            ? inspection with { Suitability = PhotoSuitability.Rejected, Reasons = [.. inspection.Reasons, "The DNG's main image is not linear raw data."] }
            : inspection;
    }

    private static PhotoInspection Heic(byte[] data, string name)
    {
        List<string> notes =
        [
            "Windows opens HEIC only with the HEIF and HEVC extensions (the HEVC one may be paid). Set the iPhone to 'Most Compatible' (JPEG) or use ProRAW instead.",
        ];
        return Judge(name, data.LongLength, PhotoFormat.Heic, null, null, null, PhotoEncoding.DisplayReferred, "HEVC", PhotoCapture.None, notes);
    }

    /// <summary>The rules every format shares: size, encoding and capture settings decide the suitability.</summary>
    private static PhotoInspection Judge(string name, long bytes, PhotoFormat format, int? width, int? height, int? bits, PhotoEncoding encoding, string? compression, PhotoCapture capture, List<string> notes)
    {
        var reasons = new List<string>();
        var suitability = encoding == PhotoEncoding.Linear ? PhotoSuitability.Measurable : PhotoSuitability.EstimateOnly;
        if (width is { } w && height is { } h && (w < MinSide || h < MinSide))
        {
            reasons.Add(F($"The picture is too small ({w} × {h}): at least {MinSide} pixels on each side are needed."));
            suitability = PhotoSuitability.Rejected;
        }

        if (encoding == PhotoEncoding.DisplayReferred && suitability != PhotoSuitability.Rejected)
        {
            reasons.Add("The phone processed this picture (tone curve, local contrast, noise reduction), so results are only an estimate. ProRAW (DNG) is measured.");
        }

        if (capture.ExposureSeconds is null || capture.Iso is null)
        {
            if (suitability == PhotoSuitability.Measurable)
            {
                suitability = PhotoSuitability.EstimateOnly;
                reasons.Add("The photo does not record its exposure time and ISO, so shots cannot be checked against each other.");
            }
            else if (format != PhotoFormat.Heic)
            {
                notes.Add("The photo does not record its exposure time and ISO.");
            }
        }

        if (capture.Make is not null && !capture.IsIPhone)
        {
            notes.Add(F($"Not taken with an iPhone ({capture.Make} {capture.Model}): the import is tuned for iPhone files."));
        }

        if (capture.ManualExposure == false)
        {
            notes.Add("The exposure was automatic: lock it (AE/AF lock) so every shot of a series is exposed the same.");
        }

        return new PhotoInspection(name, bytes, format, width, height, bits, encoding, compression, capture, suitability, reasons, notes);
    }

    private static PhotoCapture Capture(TiffDirectory root)
    {
        var exif = root.Exif;
        double? Number(ushort tag) => exif?.Number(tag) is { } v && double.IsFinite(v) ? v : root.Number(tag) is { } r && double.IsFinite(r) ? r : null;
        string? Text(ushort tag) => exif?.Text(tag) ?? root.Text(tag);
        return new PhotoCapture(
            Text(TiffReader.Make),
            Text(TiffReader.Model) ?? root.Text(TiffReader.UniqueCameraModel),
            Text(TiffReader.LensModel),
            Text(TiffReader.Software),
            Number(TiffReader.ExposureTime),
            Number(TiffReader.FNumber),
            Number(TiffReader.IsoSpeed),
            Number(TiffReader.FocalLength),
            Number(TiffReader.ExposureBias),
            Number(TiffReader.ExposureMode) is { } mode ? mode == 1 : null,
            Number(TiffReader.WhiteBalance) is { } wb ? wb == 1 : null,
            Text(TiffReader.DateTimeOriginal) ?? Text(TiffReader.DateTime),
            Number(TiffReader.Orientation) is { } o ? (int)o : null);
    }

    private static string? CompressionName(int? code) => code switch
    {
        null => null,
        1 => "none",
        5 => "LZW",
        7 => "lossless JPEG",
        8 or 32946 => "Deflate",
        34892 => "lossy JPEG",
        52546 => "JPEG XL",
        _ => F($"code {code}"),
    };

    private static PhotoInspection Refused(string name, long bytes, PhotoFormat format, string reason) =>
        new(name, bytes, format, null, null, null, PhotoEncoding.Unknown, null, PhotoCapture.None, PhotoSuitability.Rejected, [reason], []);

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
