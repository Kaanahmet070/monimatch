using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.PhotoLink;
using SoftCal.Windows.Power;

namespace SoftCal.App;

/// <summary>
/// The phone connection of the measure-from-photo screen: a QR code opens a page of this PC in the phone's browser; the
/// phone opens the cards and sends the photos, results show on both. It listens only between the two presses of the
/// button (or until half an hour passes without use).
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan LinkIdle = TimeSpan.FromMinutes(30);

    private readonly List<PhotoCardWindow> _linkCards = [];
    private PhotoLinkSession? _link;
    private DispatcherTimer? _linkTimer;
    private DisplayKeepAwake? _linkAwake;
    private DateTime _linkStarted;
    private IReadOnlyList<IReadOnlyList<SoftCal.Imaging.PhotoToneResult>>? _linkResults;

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (_link is not null)
        {
            CloseLink();
            return;
        }

        ClosePair();
        var screens = _monitors
            .Select((m, i) => (Monitor: m, Card: CardFor(m, i)))
            .Where(s => s.Card is not null)
            .Select(s => (s.Monitor, Screen: new PhotoLinkScreen(DisplayLabel(s.Monitor), s.Card!)))
            .ToList();
        if (screens.Count == 0)
        {
            ShowLinkStatus(Loc.T("Pm_CardDoesNotFit"));
            return;
        }

        if (LinkAddress() is not { } address)
        {
            ShowLinkStatus(Loc.T("Pl_NoNetwork"));
            return;
        }

        PhotoLinkSession link;
        try
        {
            link = new PhotoLinkSession([.. screens.Select(s => s.Screen)], address, LinkFolder) { KeepPhotos = LinkKeepBox.IsChecked == true };
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            ShowLinkStatus(Loc.F("Pl_CouldNotStart", ex.Message));
            return;
        }

        _link = link;
        _linkStarted = DateTime.UtcNow;
        link.Changed += (_, _) => Dispatcher.BeginInvoke(() => ShowLinkState(link));
        link.CardsRequested += (_, show) => Dispatcher.BeginInvoke(() =>
        {
            CloseLinkCards();
            if (show && _link == link)
            {
                ShowLinkCards(link, [.. screens.Select(s => (s.Monitor, s.Screen.Card))]);
            }
        });
        var code = QrCode.Encode(link.Url.AbsoluteUri);
        LinkQrImage.Source = QrImage(code);
        LinkQrImage.Width = LinkQrImage.Height = code.Size * 6;
        LinkUrlText.Text = link.Url.AbsoluteUri;
        LinkPanel.Visibility = Visibility.Visible;
        LinkButton.Content = Loc.T("Main_LinkStopButton_Content");
        _linkTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => LinkTick(), Dispatcher);
        ShowLinkState(link);
        LinkTick();
    }

    private void LinkKeep_Click(object sender, RoutedEventArgs e) => _link?.KeepPhotos = LinkKeepBox.IsChecked == true;

    /// <summary>The address the phone is sent to: <c>SOFTCAL_PHOTOLINK_ADDRESS</c> (for trying it on this PC alone, e.g.
    /// 127.0.0.1, which needs no firewall permission), else the PC's address on the router.</summary>
    private static IPAddress? LinkAddress() =>
        IPAddress.TryParse(Environment.GetEnvironmentVariable("SOFTCAL_PHOTOLINK_ADDRESS"), out var given)
            && (IPAddress.IsLoopback(given) || LocalNetwork.IsPrivate(given))
            ? given
            : LocalNetwork.Addresses().FirstOrDefault()?.Address;

    private void LinkTick()
    {
        if (_link is not { } link)
        {
            return;
        }

        var quiet = DateTime.UtcNow - (link.LastSeen ?? _linkStarted);
        if (quiet > LinkIdle && !link.Busy)
        {
            CloseLink();
            ShowLinkStatus(Loc.T("Pl_Stopped"));
            return;
        }

        ShowLinkStatus(Loc.T(link.LastSeen is null ? "Pl_Waiting" : quiet < TimeSpan.FromSeconds(6) ? "Pl_Connected" : "Pl_Away"));
    }

    private void ShowLinkStatus(string text)
    {
        LinkStatusText.Text = text;
        LinkStatusText.Visibility = Visibility.Visible;
    }

    private void ShowLinkState(PhotoLinkSession link)
    {
        if (_link != link)
        {
            return;
        }

        var state = link.Snapshot();
        _linkResults = link.Results;
        LinkPhotoList.ItemsSource = state.Photos;
        LinkScreenList.ItemsSource = state.Screens;
        LinkScreenList.Visibility = state.Screens.Any(s => s.Gamma.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        LinkCompareText.Text = state.Compare;
        LinkCompareText.Visibility = state.Compare.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A card on every screen at once; closing any of them (a key or a click) closes them all.</summary>
    private void ShowLinkCards(PhotoLinkSession link, IReadOnlyList<(SoftCal.Windows.Displays.DisplayMonitor Monitor, SoftCal.Imaging.PhotoCard Card)> cards)
    {
        _linkAwake = DisplayKeepAwake.Acquire("Soft Color Calibrator is showing a card to photograph");
        foreach (var (monitor, card) in cards)
        {
            var window = new PhotoCardWindow(monitor, card);
            _linkCards.Add(window);
            window.Closed += (_, _) => CloseLinkCards();
            window.Show();
        }

        link.SetCardsShown(true);
    }

    private void CloseLinkCards()
    {
        var open = _linkCards.ToList();
        _linkCards.Clear();
        foreach (var window in open)
        {
            window.Close();
        }

        _linkAwake?.Dispose();
        _linkAwake = null;
        _link?.SetCardsShown(false);
    }

    /// <summary>Stops listening and closes the cards; the results stay on this screen.</summary>
    private void CloseLink()
    {
        CloseLinkCards();
        _linkTimer?.Stop();
        _linkTimer = null;
        _link?.Dispose();
        _link = null;
        LinkPanel.Visibility = Visibility.Collapsed;
        LinkStatusText.Visibility = Visibility.Collapsed;
        LinkButton.Content = Loc.T("Main_LinkButton_Content");
    }

    private static BitmapSource QrImage(QrCode code)
    {
        // Eight pixels to a module, so that scaling the picture to the screen keeps the modules even.
        const int Scale = 8;
        var side = code.Size * Scale;
        var pixels = new byte[side * side];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                pixels[(y * side) + x] = code[x / Scale, y / Scale] ? (byte)0 : (byte)255;
            }
        }

        var image = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, pixels, side);
        image.Freeze();
        return image;
    }
}
