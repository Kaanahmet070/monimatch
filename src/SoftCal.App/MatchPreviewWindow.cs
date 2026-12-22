using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SoftCal.App.Services;
using SoftCal.Core.Calibration;
using SoftCal.Windows.Displays;

namespace SoftCal.App;

/// <summary>
/// One screen of the before/after preview: the same test picture on every screen, its pixels changed the way the
/// correction would change them. Only this picture changes; no color profile or curve is loaded.
/// </summary>
internal sealed class MatchPreviewWindow : FullScreenPixels
{
    private readonly byte[] _before;
    private readonly byte[] _after;
    private readonly TextBlock _label;

    public MatchPreviewWindow(DisplayMonitor monitor, CalibrationCurves curves)
        : this(monitor, PreviewScene.Render(monitor.Bounds.Width, monitor.Bounds.Height), curves)
    {
    }

    private MatchPreviewWindow(DisplayMonitor monitor, byte[] scene, CalibrationCurves curves)
        : base(monitor, scene)
    {
        (_before, _after) = (scene, PreviewScene.Through(scene, curves));
        _label = new TextBlock
        {
            FontSize = 20,
            Foreground = Brushes.White,
            Background = Brushes.Black,
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        Layers.Children.Add(_label);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Space)
            {
                Toggle?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Close();
            }
        };
        MouseDown += (_, _) => Toggle?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user asked for the other state (space or a click): all screens change together.</summary>
    public event EventHandler? Toggle;

    public void Set(bool after, string label)
    {
        SetPixels(after ? _after : _before);
        _label.Text = label;
    }
}
