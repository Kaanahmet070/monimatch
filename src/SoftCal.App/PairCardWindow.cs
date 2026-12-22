using SoftCal.App.Services;
using SoftCal.Imaging;
using SoftCal.Windows.Displays;

namespace SoftCal.App;

/// <summary>One screen's card while two screens are matched, drawn through the correction being tried: only the picture's
/// pixels change, nothing in Windows. Any key or click closes it.</summary>
internal sealed class PairCardWindow : FullScreenPixels
{
    private readonly byte[] _card;
    private ScreenTint _tint;

    public PairCardWindow(DisplayMonitor monitor, PhotoCard card, ScreenTint tint)
        : this(monitor, card.Render(), tint)
    {
    }

    private PairCardWindow(DisplayMonitor monitor, byte[] card, ScreenTint tint)
        : base(monitor, PreviewScene.Through(card, tint.Curves()))
    {
        (_card, _tint) = (card, tint);
        KeyDown += (_, _) => Close();
        MouseDown += (_, _) => Close();
    }

    public void Set(ScreenTint tint)
    {
        if (tint != _tint)
        {
            _tint = tint;
            SetPixels(PreviewScene.Through(_card, tint.Curves()));
        }
    }
}
