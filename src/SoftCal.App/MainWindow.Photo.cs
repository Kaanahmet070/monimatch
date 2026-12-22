using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using SoftCal.App.Localization;
using SoftCal.Imaging;
using SoftCal.Windows.Displays;

namespace SoftCal.App;

/// <summary>
/// Advanced: measuring from a photo (trial). The tone card is shown full screen on a monitor, the user photographs it
/// with the phone and opens the photo here; the result carries its status (measured / estimate / unavailable) and the
/// reasons. Nothing on the monitor or in Windows is changed.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource? _photoWork;

    private void PhotoNav_Click(object sender, RoutedEventArgs e) => GoToAdvanced(PhotoIndex);

    private void PreparePhoto()
    {
        var keep = PhotoMonitorList.SelectedIndex;
        PhotoMonitorList.ItemsSource = MonitorNames(_monitors);
        // First time: Windows' main display (the one the user works on), not step 1's choice, which prefers a second
        // screen for the camera.
        var primary = _monitors.ToList().FindIndex(m => m.IsPrimary);
        PhotoMonitorList.SelectedIndex = keep >= 0 && keep < _monitors.Count ? keep : Math.Max(0, primary);
        ShowCardButton.IsEnabled = _monitors.Count > 0;
    }

    private (DisplayMonitor Monitor, int Index)? PhotoMonitor =>
        PhotoMonitorList.SelectedIndex >= 0 && PhotoMonitorList.SelectedIndex < _monitors.Count
            ? (_monitors[PhotoMonitorList.SelectedIndex], PhotoMonitorList.SelectedIndex)
            : null;

    /// <summary>The tone card for a monitor: laid out for its pixels, numbered after it so that a photo of another
    /// monitor's card is recognised. Null for a screen the card does not fit (portrait, or smaller than 640 × 480).</summary>
    internal static PhotoCard? CardFor(DisplayMonitor monitor, int index)
    {
        var b = monitor.Bounds;
        return b.Width >= b.Height && b.Width >= 640 && b.Height >= 480 ? ToneCard.Create(b.Width, b.Height, (index % PhotoCard.MaxId) + 1) : null;
    }

    private void ShowCard_Click(object sender, RoutedEventArgs e)
    {
        if (PhotoMonitor is not var (monitor, index))
        {
            return;
        }

        if (CardFor(monitor, index) is not { } card)
        {
            MessageBox.Show(this, Loc.T("Pm_CardDoesNotFit"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        new PhotoCardWindow(monitor, card).Show();
    }

    private void PickPhoto_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Pm_PickTitle"),
            Filter = Loc.T("Pm_PickFilter") + "|*.dng;*.jpg;*.jpeg;*.heic;*.heif;*.png;*.tif;*.tiff",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            _ = MeasurePhotoAsync(dialog.FileName);
        }
    }

    private void Photo_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Photo_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && !PhotoBusyNow)
        {
            _ = MeasurePhotoAsync(files[0]);
        }
    }

    private bool PhotoBusyNow => _photoWork is not null;

    private async Task MeasurePhotoAsync(string path)
    {
        if (PhotoBusyNow)
        {
            return;
        }

        PhotoFileText.Text = Path.GetFileName(path);
        if (PhotoMonitor is not var (monitor, index) || CardFor(monitor, index) is not { } card)
        {
            ShowPhotoMessage(Loc.T("Pm_ChooseMonitor"));
            return;
        }

        using var work = new CancellationTokenSource();
        _photoWork = work;
        PhotoBusy.Visibility = Visibility.Visible;
        PickPhotoButton.IsEnabled = false;
        try
        {
            var (import, tone) = await Task.Run(() =>
            {
                var loaded = PhotoImport.Load(path, cancel: work.Token);
                var measured = loaded.Image is null ? null : PhotoTone.Measure(loaded.Image, card, loaded.Inspection.Suitability, work.Token);
                return (loaded, measured);
            }, work.Token);
            ShowPhotoResult(import, tone);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowPhotoMessage(Loc.F("Pm_CouldNotOpen", ex.Message));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _photoWork = null;
            PhotoBusy.Visibility = Visibility.Hidden;
            PickPhotoButton.IsEnabled = true;
        }
    }

    private void ShowPhotoMessage(string message)
    {
        PhotoStatusText.Text = Loc.T("Pm_StatusUnavailable");
        PhotoStatusText.Foreground = (System.Windows.Media.Brush)FindResource("BadBrush");
        PhotoGammaText.Text = string.Empty;
        PhotoLevelList.ItemsSource = null;
        PhotoMessageList.ItemsSource = new[] { message };
        PhotoResultCard.Visibility = Visibility.Visible;
    }

    private void ShowPhotoResult(PhotoImportResult import, PhotoToneResult? tone)
    {
        var status = tone?.Status ?? "unavailable";
        PhotoStatusText.Text = Loc.T(status switch
        {
            "measured_relative" => "Pm_StatusMeasured",
            "estimated" => "Pm_StatusEstimated",
            _ => "Pm_StatusUnavailable",
        });
        PhotoStatusText.Foreground = (System.Windows.Media.Brush)FindResource(status switch
        {
            "measured_relative" => "GoodBrush",
            "estimated" => "WarnBrush",
            _ => "BadBrush",
        });

        PhotoGammaText.Text = tone?.EffectiveGamma is not { } gamma
            ? string.Empty
            : tone.EffectiveGammaRange is { } range
                ? Loc.F("Pm_GammaEstimate", Number(gamma), Number(range.Low), Number(range.High))
                : Loc.F("Pm_Gamma", Number(gamma));
        PhotoLevelList.ItemsSource = tone?.Levels.Select(l => Loc.F(
            "Pm_Level",
            (l.Fraction * 100).ToString("0.#", CultureInfo.InvariantCulture),
            l.Code.ToString("0", CultureInfo.InvariantCulture),
            Loc.FromEnglish(l.Tint ?? "neutral"))).ToList();

        // The photo's own reasons first (why it is only an estimate, or refused), then the card's and the result's.
        var messages = import.Inspection.Reasons.Concat(import.Inspection.Notes)
            .Concat(tone?.Problems ?? []).Concat(tone?.Notes ?? [])
            .Where(m => !(import.Inspection.Suitability == PhotoSuitability.EstimateOnly && m == PhotoTone.ProcessedNote))
            .Distinct()
            .Select(Loc.FromEnglishSentences)
            .ToList();
        PhotoMessageList.ItemsSource = messages;
        PhotoResultCard.Visibility = Visibility.Visible;
    }

    private static string Number(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
