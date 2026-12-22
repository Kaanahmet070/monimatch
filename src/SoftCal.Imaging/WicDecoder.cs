using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SoftCal.Imaging;

/// <summary>
/// Reads JPEG, PNG and TIFF (and HEIC when Windows has the HEIF and HEVC extensions) with the codecs built into Windows
/// (WIC, through WPF). The colour profile is ignored and no conversion changes the values: 8-bit and 16-bit samples are
/// read as stored and scaled to 0–1, so the result keeps the phone's encoding (<see cref="PhotoEncoding.DisplayReferred"/>).
/// </summary>
internal static class WicDecoder
{
    /// <summary>Rows copied at a time, so a 48 MP picture never needs a second full-size buffer.</summary>
    private const int Band = 64;

    public static PhotoImage Decode(byte[] file, int maxSide, CancellationToken cancel)
    {
        using var stream = new MemoryStream(file, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0)
        {
            throw new PhotoFormatException("The picture has no image.");
        }

        BitmapSource frame = decoder.Frames[0];
        var (wide, gray, bgr, alpha) = Read(frame.Format);
        if (wide is null)
        {
            // Palette, black-and-white, CMYK, float…: convert once to 8-bit RGB (no gamma change between 8-bit formats).
            frame = new FormatConvertedBitmap(frame, PixelFormats.Rgb24, null, 0);
            (wide, gray, bgr, alpha) = (false, false, false, false);
        }

        int width = frame.PixelWidth, height = frame.PixelHeight;
        var channels = gray ? 1 : alpha ? 4 : 3;
        var bytesPerSample = wide == true ? 2 : 1;
        var stride = checked(width * channels * bytesPerSample);
        var binner = new Binner(width, height, maxSide, 1, width, height, averageAsLight: true);
        var top = (float)(wide == true ? 65535 : 255);
        var buffer = new byte[checked(stride * Math.Min(Band, height))];
        for (var y0 = 0; y0 < height; y0 += Band)
        {
            cancel.ThrowIfCancellationRequested();
            var rows = Math.Min(Band, height - y0);
            frame.CopyPixels(new Int32Rect(0, y0, width, rows), buffer, stride, 0);
            for (var j = 0; j < rows; j++)
            {
                for (var x = 0; x < width; x++)
                {
                    var at = (j * stride) + (x * channels * bytesPerSample);
                    for (var c = 0; c < 3; c++)
                    {
                        var source = gray ? 0 : bgr ? 2 - c : c;
                        var p = at + (source * bytesPerSample);
                        int raw = bytesPerSample == 1 ? buffer[p] : buffer[p] | (buffer[p + 1] << 8);
                        binner.Add(x, y0 + j, c, raw / top, raw >= top);
                    }
                }
            }
        }

        return binner.Finish(PhotoEncoding.DisplayReferred);
    }

    /// <summary>How a pixel format lays out its samples; Wide null means "convert first".</summary>
    private static (bool? Wide, bool Gray, bool Bgr, bool Alpha) Read(PixelFormat format)
    {
        if (format == PixelFormats.Rgb24)
        {
            return (false, false, false, false);
        }

        if (format == PixelFormats.Bgr24)
        {
            return (false, false, true, false);
        }

        if (format == PixelFormats.Bgr32 || format == PixelFormats.Bgra32)
        {
            return (false, false, true, true);
        }

        if (format == PixelFormats.Gray8)
        {
            return (false, true, false, false);
        }

        if (format == PixelFormats.Gray16)
        {
            return (true, true, false, false);
        }

        if (format == PixelFormats.Rgb48)
        {
            return (true, false, false, false);
        }

        if (format == PixelFormats.Rgba64)
        {
            return (true, false, false, true);
        }

        return (null, false, false, false);
    }
}
