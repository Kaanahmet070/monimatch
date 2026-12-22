using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.Core.Color;
using SoftCal.Core.Displays;
using SoftCal.Imaging;
using SoftCal.Windows.Displays;
using SoftCal.Windows.Power;

namespace SoftCal.App;

/// <summary>
/// Making the screens look alike from the phone's photos: works the correction out and previews it in a picture.
/// Nothing is loaded or installed here.
/// </summary>
public partial class MainWindow
{
    /// <summary>Photos received within this long of the newest one belong to the same session.</summary>
    private static readonly TimeSpan MatchBatch = TimeSpan.FromHours(1);

    private readonly List<MatchPreviewWindow> _previews = [];
    private IReadOnlyList<(DisplayMonitor Monitor, ScreenPhotos Photos)> _matchPhotos = [];
    private ScreenMatchPlan? _matchPlan;
    private DisplayKeepAwake? _previewAwake;

    /// <summary>What a screen's correction does, in words.</summary>
    internal sealed record MatchRow(string Name, IReadOnlyList<string> Lines);

    private static string LinkFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SoftCal");

    private async void Match_Click(object sender, RoutedEventArgs e)
    {
        if (PhotoBusyNow)
        {
            return;
        }

        var screens = _monitors.Select((m, i) => (Monitor: m, Card: CardFor(m, i))).Where(s => s.Card is not null).Select(s => (s.Monitor, Card: s.Card!)).ToList();
        if (screens.Count < 2)
        {
            ShowMatchMessage(Loc.T("Mt_OneScreen"));
            return;
        }

        using var work = new CancellationTokenSource();
        _photoWork = work;
        MatchButton.IsEnabled = PickPhotoButton.IsEnabled = false;
        MatchBusy.Visibility = Visibility.Visible;
        try
        {
            // This run's photos when they are enough, else the last ones kept in the folder.
            var results = _linkResults is { } live && live.Count == screens.Count && live.All(r => r.Count(p => p.White is not null) >= ScreenMatch.MinPhotos)
                ? live
                : await MeasureKeptPhotosAsync([.. screens.Select(s => s.Card)], work.Token);
            _matchPhotos = [.. screens.Select((s, i) => (s.Monitor, new ScreenPhotos(DisplayLabel(s.Monitor), PrimariesOf(s.Monitor), results[i])))];
            var keep = MatchTargetList.SelectedIndex;
            MatchTargetList.ItemsSource = new[] { Loc.T("Mt_Middle") }.Concat(_matchPhotos.Select(p => Loc.F("Mt_FollowScreen", p.Photos.Name))).ToList();
            MatchTargetList.SelectedIndex = Math.Max(0, keep);
            ShowMatch();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMatchMessage(Loc.F("Pm_CouldNotOpen", ex.Message));
        }
        finally
        {
            _photoWork = null;
            MatchButton.IsEnabled = PickPhotoButton.IsEnabled = true;
            MatchBusy.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<IReadOnlyList<IReadOnlyList<PhotoToneResult>>> MeasureKeptPhotosAsync(PhotoCard[] cards, CancellationToken cancel)
    {
        var results = cards.Select(_ => new List<PhotoToneResult>()).ToList();
        var files = LastBatch(LinkFolder);
        for (var i = 0; i < files.Count; i++)
        {
            MatchStatusText.Text = Loc.F("Mt_Measuring", i + 1, files.Count);
            MatchStatusText.Visibility = Visibility.Visible;
            var file = files[i];
            var (screen, result) = await Task.Run(() =>
            {
                var import = PhotoImport.Load(file, cancel: cancel);
                return import.Image is null ? (-1, null) : PhotoTone.MeasureAny(import.Image, cards, import.Inspection.Suitability, cancel);
            }, cancel);
            if (screen >= 0 && result is { HasResult: true })
            {
                results[screen].Add(result);
            }
        }

        return results;
    }

    /// <summary>The RAW photos of the latest session in a folder, oldest first.</summary>
    internal static IReadOnlyList<string> LastBatch(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var files = new DirectoryInfo(folder).GetFiles("*.dng").OrderBy(f => f.LastWriteTimeUtc).ToList();
        return files.Count == 0 ? [] : [.. files.Where(f => files[^1].LastWriteTimeUtc - f.LastWriteTimeUtc <= MatchBatch).Select(f => f.FullName)];
    }

    private void MatchTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MatchTargetList.SelectedIndex >= 0 && _matchPlan is not null && !PhotoBusyNow)
        {
            ShowMatch();
        }
    }

    private void ShowMatch()
    {
        int? reference = MatchTargetList.SelectedIndex > 0 ? MatchTargetList.SelectedIndex - 1 : null;
        _matchPlan = ScreenMatch.Solve([.. _matchPhotos.Select(p => p.Photos)], reference);
        if (_matchPlan.Screens.Count == 0)
        {
            ShowMatchMessage(string.Join(" ", _matchPlan.Problems.Select(Loc.FromEnglish)));
            return;
        }

        MatchStatusText.Text = Loc.T("Mt_NothingInstalled");
        MatchStatusText.Visibility = Visibility.Visible;
        MatchRows.ItemsSource = _matchPlan.Screens.Select(Describe).ToList();
        MatchPanel.Visibility = Visibility.Visible;
    }

    internal static MatchRow Describe(ScreenCorrection screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        if (!screen.Changed)
        {
            return new MatchRow(screen.Name, [Loc.T("Mt_Follows")]);
        }

        static string Percent(double share) => Math.Max(0, (1 - share) * 100).ToString("0", CultureInfo.InvariantCulture);
        return new MatchRow(screen.Name,
        [
            Loc.F(screen.ToneCorrected ? "Mt_Tone" : "Mt_ToneKept", Number(screen.GammaNow)),
            Loc.F("Mt_White", Percent(screen.Drive.X), Percent(screen.Drive.Y), Percent(screen.Drive.Z)),
            Loc.F("Mt_Light", Percent(screen.LightKept)),
            .. screen.Notes.Select(Loc.FromEnglish),
        ]);
    }

    private void ShowMatchMessage(string message)
    {
        _matchPlan = null;
        MatchPanel.Visibility = Visibility.Collapsed;
        MatchStatusText.Text = message;
        MatchStatusText.Visibility = Visibility.Visible;
    }

    private void MatchPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_matchPlan is not { Screens.Count: > 0 } plan || _previews.Count > 0)
        {
            return;
        }

        _previewAwake = DisplayKeepAwake.Acquire("Soft Color Calibrator is showing a preview");
        var after = false;
        void Show() => _previews.ForEach(p => p.Set(after, Loc.T(after ? "Mt_After" : "Mt_Before")));
        for (var i = 0; i < plan.Screens.Count; i++)
        {
            var window = new MatchPreviewWindow(_matchPhotos[i].Monitor, plan.Screens[i].Curves);
            _previews.Add(window);
            window.Toggle += (_, _) =>
            {
                after = !after;
                Show();
            };
            window.Closed += (_, _) => ClosePreviews();
        }

        Show();
        foreach (var window in _previews.ToList())
        {
            window.Show();
        }

        _previews[^1].Activate();
    }

    private void ClosePreviews()
    {
        var open = _previews.ToList();
        _previews.Clear();
        open.ForEach(w => w.Close());
        _previewAwake?.Dispose();
        _previewAwake = null;
    }

    private static RgbPrimaries PrimariesOf(DisplayMonitor monitor)
    {
        if (monitor.Edid is { } bytes)
        {
            try
            {
                return Edid.Parse(bytes).Chromaticities;
            }
            catch (EdidFormatException)
            {
                // Fall through to sRGB.
            }
        }

        return RgbPrimaries.Srgb;
    }
}
