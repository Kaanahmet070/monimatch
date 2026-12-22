using SoftCal.Imaging;
using SoftCal.Windows.Displays;

namespace SoftCal.App;

/// <summary>
/// Shows a photo card full screen on one monitor, one card pixel to one screen pixel (scaling would blur the line
/// patches). Any key or click closes it. Nothing on the monitor is changed.
/// </summary>
internal sealed class PhotoCardWindow : FullScreenPixels
{
    public PhotoCardWindow(DisplayMonitor monitor, PhotoCard card)
        : base(monitor, Pixels(monitor, card))
    {
        KeyDown += (_, _) => Close();
        MouseDown += (_, _) => Close();
    }

    private static byte[] Pixels(DisplayMonitor monitor, PhotoCard card)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(card);
        return card.Width == monitor.Bounds.Width && card.Height == monitor.Bounds.Height
            ? card.Render()
            : throw new ArgumentException("The card must be laid out for this monitor's pixels.", nameof(card));
    }
}
