using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SoftCal.Windows.Displays;

namespace SoftCal.App;

/// <summary>A picture over a whole monitor, one picture pixel to one screen pixel. Nothing on the monitor is changed.</summary>
internal class FullScreenPixels : Window
{
    private readonly DisplayMonitor _monitor;
    private readonly Image _image;

    protected FullScreenPixels(DisplayMonitor monitor, byte[] rgb)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.None;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Title = "SoftCal";
        _image = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        Layers = new Grid { Children = { _image } };
        Content = Layers;
        SetPixels(rgb);
        SourceInitialized += (_, _) => WindowMover.Cover(new WindowInteropHelper(this).Handle, _monitor);
        Loaded += (_, _) => Fit(VisualTreeHelper.GetDpi(this));
        DpiChanged += (_, e) => Fit(e.NewDpi);
    }

    protected Grid Layers { get; }

    protected void SetPixels(byte[] rgb)
    {
        var (width, height) = (_monitor.Bounds.Width, _monitor.Bounds.Height);
        var pixels = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, rgb, width * 3);
        pixels.Freeze();
        _image.Source = pixels;
    }

    /// <summary>Sizes the image in device-independent units so that it lands on exactly the monitor's pixels.</summary>
    private void Fit(DpiScale dpi)
    {
        _image.Width = _monitor.Bounds.Width / dpi.DpiScaleX;
        _image.Height = _monitor.Bounds.Height / dpi.DpiScaleY;
    }
}
