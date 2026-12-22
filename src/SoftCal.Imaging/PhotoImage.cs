using SoftCal.Core.Color;

namespace SoftCal.Imaging;

/// <summary>
/// A photo's pixels, reduced by averaging square blocks (bins) so a 48 MP shot fits in memory: red, green and blue from
/// 0 (black, or the DNG's black level) to 1 (white level), plus whether any source pixel in a block was clipped. Linear
/// for DNG; as the phone encoded them otherwise (see <see cref="Encoding"/>).
/// </summary>
public sealed class PhotoImage
{
    private readonly float[] _rgb;
    private readonly bool[] _clipped;

    internal PhotoImage(int width, int height, int scale, int sourceWidth, int sourceHeight, PhotoEncoding encoding, float[] rgb, bool[] clipped)
    {
        Width = width;
        Height = height;
        Scale = scale;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        Encoding = encoding;
        _rgb = rgb;
        _clipped = clipped;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Source pixels per side of one block (1 = full size; a raw mosaic counts its 2 × 2 cells as one).</summary>
    public int Scale { get; }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    public PhotoEncoding Encoding { get; }

    /// <summary>Takes the pixels to a color space two photos share, undoing the white balance the phone gave each; null
    /// when the file does not say how (every processed photo). XYZ by the phone's own data, so only good for comparing.</summary>
    internal Matrix3? ToCommonColor { get; init; }

    public (float R, float G, float B) this[int x, int y]
    {
        get
        {
            var i = Index(x, y) * 3;
            return (_rgb[i], _rgb[i + 1], _rgb[i + 2]);
        }
    }

    /// <summary>A source pixel in this block reached the white level (or the format's largest value).</summary>
    public bool IsClipped(int x, int y) => _clipped[Index(x, y)];

    private int Index(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        return (y * Width) + x;
    }
}

/// <summary>
/// Collects source samples into blocks: each sample lands on a virtual pixel (a raw mosaic's 2 × 2 cell, or the pixel
/// itself), and blocks of <c>factor</c> × <c>factor</c> virtual pixels average per channel. Edge pixels that do not fill
/// a whole block are dropped, so every block averages the same area. A processed photo's values are averaged as light
/// (through the inverse sRGB curve) and the average is encoded back: averaging the encoded values would darken a block
/// that holds both lit and dark lines of a line patch (a 48 MP photo resolves them), which the card reading relies on.
/// </summary>
internal sealed class Binner
{
    private readonly float[] _sum;
    private readonly int[] _count;
    private readonly bool[] _clipped;
    private readonly int _factor;
    private readonly bool _asLight;

    public Binner(int virtualWidth, int virtualHeight, int maxSide, int cellSize, int sourceWidth, int sourceHeight, bool averageAsLight = false)
    {
        _asLight = averageAsLight;
        if (virtualWidth < 1 || virtualHeight < 1)
        {
            throw new PhotoFormatException("The image has no pixels.");
        }

        _factor = Math.Max(1, (int)Math.Ceiling(Math.Max(virtualWidth, virtualHeight) / (double)Math.Max(1, maxSide)));
        Width = virtualWidth / _factor;
        Height = virtualHeight / _factor;
        if (Width < 1 || Height < 1)
        {
            throw new PhotoFormatException("The image is too narrow to read.");
        }

        Scale = _factor * cellSize;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        _sum = new float[Width * Height * 3];
        _count = new int[Width * Height * 3];
        _clipped = new bool[Width * Height];
    }

    public int Width { get; }

    public int Height { get; }

    public int Scale { get; }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    /// <summary>Adds one sample (0–1) of a channel (0 red, 1 green, 2 blue) at a virtual pixel.</summary>
    public void Add(int vx, int vy, int channel, float value, bool clipped)
    {
        var bx = vx / _factor;
        var by = vy / _factor;
        if (bx >= Width || by >= Height)
        {
            return;
        }

        var block = (by * Width) + bx;
        _sum[(block * 3) + channel] += _asLight && _factor > 1 ? SrgbCurve.ToLight(value) : value;
        _count[(block * 3) + channel]++;
        _clipped[block] |= clipped;
    }

    public PhotoImage Finish(PhotoEncoding encoding, Matrix3? toCommonColor = null)
    {
        var rgb = new float[_sum.Length];
        for (var i = 0; i < rgb.Length; i++)
        {
            if (_count[i] == 0)
            {
                throw new PhotoFormatException("Part of the image has no samples of one color.");
            }

            var mean = _sum[i] / _count[i];
            rgb[i] = _asLight && _factor > 1 ? SrgbCurve.FromLight(mean) : mean;
        }

        return new PhotoImage(Width, Height, Scale, SourceWidth, SourceHeight, encoding, rgb, _clipped) { ToCommonColor = toCommonColor };
    }
}
