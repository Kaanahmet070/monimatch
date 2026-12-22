namespace SoftCal.Imaging;

/// <summary>What a file really is, judged by its first bytes (never by its name).</summary>
public enum PhotoFormat
{
    Unknown,
    Jpeg,
    Png,
    Tiff,
    Dng,
    Heic,
}

/// <summary>How the pixel values relate to the light that reached the sensor.</summary>
public enum PhotoEncoding
{
    /// <summary>Not known (unreadable, or a format whose pixels are not described).</summary>
    Unknown,

    /// <summary>Proportional to light (a raw or linear DNG): what SoftCal can measure with.</summary>
    Linear,

    /// <summary>Processed for viewing by the phone: tone curve, local contrast, noise reduction. Usable only as an
    /// estimate, since that processing is not known and differs from scene to scene.</summary>
    DisplayReferred,
}

/// <summary>How far a photo can be trusted for measuring, mapped to the result status (measured_relative /
/// estimated / unavailable).</summary>
public enum PhotoSuitability
{
    /// <summary>Linear data with its capture settings: results are <c>measured_relative</c>.</summary>
    Measurable,

    /// <summary>Processed data, or settings missing: results are only <c>estimated</c>.</summary>
    EstimateOnly,

    /// <summary>Cannot be used: results are <c>unavailable</c>, with the reasons.</summary>
    Rejected,
}

/// <summary>The capture settings a photo records (EXIF / DNG tags); null when absent.</summary>
public sealed record PhotoCapture(
    string? Make,
    string? Model,
    string? Lens,
    string? Software,
    double? ExposureSeconds,
    double? FNumber,
    double? Iso,
    double? FocalLengthMm,
    double? ExposureBias,
    bool? ManualExposure,
    bool? ManualWhiteBalance,
    string? TakenAt,
    int? Orientation)
{
    public static PhotoCapture None { get; } = new(null, null, null, null, null, null, null, null, null, null, null, null, null);

    /// <summary>Taken with an Apple iPhone (by the EXIF maker and model).</summary>
    public bool IsIPhone => string.Equals(Make, "Apple", StringComparison.OrdinalIgnoreCase) && Model?.StartsWith("iPhone", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// A photo as SoftCal sees it before decoding any pixel: format, size, bits, encoding, capture settings, and whether it
/// can be measured. <see cref="Reasons"/> and <see cref="Notes"/> are English sentences (shown translated, K7).
/// </summary>
public sealed record PhotoInspection(
    string FileName,
    long Bytes,
    PhotoFormat Format,
    int? Width,
    int? Height,
    int? BitsPerSample,
    PhotoEncoding Encoding,
    string? Compression,
    PhotoCapture Capture,
    PhotoSuitability Suitability,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Notes)
{
    /// <summary>The result status a measurement from this photo carries.</summary>
    public string Status => Suitability switch
    {
        PhotoSuitability.Measurable => "measured_relative",
        PhotoSuitability.EstimateOnly => "estimated",
        _ => "unavailable",
    };
}
