using System.IO;
using System.Runtime.InteropServices;

namespace SoftCal.Imaging;

/// <summary>A photo after import: what it is and how far it can be trusted, and its pixels when they could be read.</summary>
public sealed record PhotoImportResult(PhotoInspection Inspection, PhotoImage? Image);

/// <summary>
/// The one way in for a phone photo: inspect it (<see cref="PhotoInspector"/>), then read its pixels, reduced to at most
/// <see cref="DefaultMaxSide"/> pixels a side. A photo that is refused, or whose pixels cannot be read, comes back with
/// no image and a reason; nothing here throws for a bad file.
/// </summary>
public static class PhotoImport
{
    /// <summary>Enough for the patterns' patches (a 48 MP ProRAW becomes about 2016 × 1512).</summary>
    public const int DefaultMaxSide = 2048;

    public static PhotoImportResult Load(string path, int maxSide = DefaultMaxSide, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var inspection = PhotoInspector.Inspect(path);
        return inspection.Suitability == PhotoSuitability.Rejected
            ? new PhotoImportResult(inspection, null)
            : Decode(File.ReadAllBytes(path), inspection, maxSide, cancel);
    }

    public static PhotoImportResult Load(byte[] data, string fileName, int maxSide = DefaultMaxSide, CancellationToken cancel = default)
    {
        var inspection = PhotoInspector.Inspect(data, fileName);
        return inspection.Suitability == PhotoSuitability.Rejected
            ? new PhotoImportResult(inspection, null)
            : Decode(data, inspection, maxSide, cancel);
    }

    private static PhotoImportResult Decode(byte[] data, PhotoInspection inspection, int maxSide, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, 16);
        try
        {
            var image = inspection.Format == PhotoFormat.Dng
                ? DngDecoder.Decode(data, maxSide, cancel)
                : WicDecoder.Decode(data, maxSide, cancel);
            return new PhotoImportResult(inspection, image);
        }
        catch (PhotoFormatException ex)
        {
            return Refuse(inspection, $"The pixels could not be read: {ex.Message}");
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or COMException or ArgumentException or OverflowException or InvalidOperationException or IOException)
        {
            // Windows' own codecs report a damaged or unknown picture with one of these.
            return Refuse(inspection, inspection.Format == PhotoFormat.Heic
                ? "Windows could not open this HEIC picture (it needs the HEIF and HEVC extensions). Set the iPhone to 'Most Compatible' (JPEG) or use ProRAW."
                : "Windows could not decode this picture; it may be damaged.");
        }
    }

    private static PhotoImportResult Refuse(PhotoInspection inspection, string reason) =>
        new(inspection with { Suitability = PhotoSuitability.Rejected, Reasons = [.. inspection.Reasons, reason] }, null);
}
