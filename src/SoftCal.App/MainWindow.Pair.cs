using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.Core.Displays;
using SoftCal.Icc;
using SoftCal.Imaging;
using SoftCal.PhotoLink;
using SoftCal.Windows.AdvancedColor;
using SoftCal.Windows.Displays;
using SoftCal.Windows.Gamma;
using SoftCal.Windows.NightLight;
using SoftCal.Windows.Power;

namespace SoftCal.App;

/// <summary>
/// Same colors on two screens, from one button: the phone scans a code and looks at both screens, live or in two or three
/// photos, and the correction that came out best is installed (the text beside the button says so). Undo puts back what
/// was there.
/// </summary>
public partial class MainWindow
{
    /// <summary>Marks the calibrations this made, so that undo touches no others.</summary>
    private const string PairTarget = "pair match";

    /// <summary>How long the phone can still read the result.</summary>
    private static readonly TimeSpan PairAfter = TimeSpan.FromMinutes(3);

    private readonly List<PairCardWindow> _pairCards = [];
    private readonly List<GammaRampGuard> _pairRamps = [];
    private PairMatchSession? _pair;
    private IReadOnlyList<(DisplayMonitor Monitor, PhotoCard Card, string Key)> _pairScreens = [];
    private IDisposable? _pairHold;
    private DisplayKeepAwake? _pairAwake;
    private DispatcherTimer? _pairTimer;
    private DateTime _pairStarted;
    private DateTime? _pairEnded;

    /// <summary>In the app's own folder, not in Pictures: OneDrive often syncs that one, and these photos stay on the PC.</summary>
    private static string PairFolder => Path.Combine(AppPaths.Root, "eslesme");

    private static bool PairFailure(Exception ex) =>
        ex is SocketException or IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or System.Security.SecurityException or IccFormatException;

    private void Pair_Click(object sender, RoutedEventArgs e)
    {
        // After a result the button starts again; before one it cancels.
        if (_pair is not null)
        {
            var ended = _pairEnded is not null;
            ClosePair();
            if (!ended)
            {
                ShowPairText(string.Empty, Loc.T("Eq_Cancelled"));
                ShowHome(HomeStage.Prepare);
                return;
            }
        }

        if (Busy || PhotoBusyNow)
        {
            return;
        }

        CloseLink();
        ShowHome(HomeStage.Prepare);
        try
        {
            if (PairObstacle() is { } obstacle)
            {
                ShowPairText(obstacle, string.Empty);
            }
            else
            {
                StartPair();
            }
        }
        catch (Exception ex) when (PairFailure(ex))
        {
            ClosePair();
            ShowHome(HomeStage.Prepare);
            ShowPairText(Loc.F("Eq_CouldNotStart", ex.Message), string.Empty);
        }
    }

    /// <summary>What must change before the screens can be matched; null when nothing (then the screens are chosen).</summary>
    private string? PairObstacle()
    {
        var two = _monitors.Where(m => m.Bounds.Width >= m.Bounds.Height && m.Bounds.Width >= 640 && m.Bounds.Height >= 480)
            .OrderByDescending(m => m.IsPrimary).Take(2).ToList();
        if (two.Count < 2)
        {
            return Loc.T("Eq_TwoScreens");
        }

        if (Redirected is { } package)
        {
            return Loc.F("Cal_NotDoneRedirected", package);
        }

        if (NightLightReader.Read().Active == true)
        {
            return Loc.T("Eq_NightLight");
        }

        if (two.Any(m => DisplayConfigAdvancedColorDevice.For(m) is { } device && device.Read() is { } state && AdvancedColorSwitches.From(state).AnyOn))
        {
            return Loc.T("Eq_Hdr");
        }

        var keys = two.Select(m => PairKey(m) ?? m.DeviceName).ToList();
        if (keys[0] == keys[1])
        {
            keys = [.. two.Select(m => m.DeviceName)];
        }

        _pairScreens = [.. two.Select((m, i) => (m, PairMatch.Card(m.Bounds.Width, m.Bounds.Height, 101 + i), keys[i]))];
        return null;
    }

    private void StartPair()
    {
        if (LinkAddress() is not { } address)
        {
            ShowPairText(Loc.T("Pl_NoNetwork"), string.Empty);
            return;
        }

        // A correction loaded before would be photographed too: the curves are linear until the end (journaled).
        AppSafety.RecoverBeforeRun();
        _pairHold = CalibrationLoaderProcess.HoldCurves();
        foreach (var (monitor, _, _) in _pairScreens)
        {
            var device = new GdiGammaRampDevice(monitor.DeviceName);
            if (!device.Read().IsIdentity)
            {
                var guard = GammaRampGuard.Begin(device, AppSafety.Journal);
                _pairRamps.Add(guard);
                guard.Apply(GammaRamp.Identity());
            }
        }

        PairMatchSession.Clear(PairFolder);
        Directory.CreateDirectory(PairFolder);
        var pair = new PairMatchSession([.. _pairScreens.Select(s => s.Card)], address, PairFolder, names: [.. _pairScreens.Select(s => DisplayLabel(s.Monitor))]);
        _pair = pair;
        _pairStarted = DateTime.UtcNow;
        _pairEnded = null;
        pair.Changed += (_, _) => Dispatcher.BeginInvoke(() => ShowPairState(pair));
        pair.CardsRequested += (_, _) => Dispatcher.BeginInvoke(() => ShowPairCards(pair));
        pair.Solved += (_, _) => Dispatcher.BeginInvoke(() => _ = InstallPairAsync(pair));
        var code = QrCode.Encode(pair.Url.AbsoluteUri);
        PairQrImage.Source = QrImage(code);
        PairQrImage.Width = PairQrImage.Height = code.Size * 6;
        ShowHome(HomeStage.Scan);
        PairUndoButton.Visibility = Visibility.Collapsed;
        ShowPairText(Loc.T("Eq_Scan"), _pairRamps.Count > 0 ? Loc.T("Eq_Paused") : string.Empty);
        _pairTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => PairTick(), Dispatcher);
    }

    /// <summary>Stops listening once the phone has had time to read the result, or after half an hour without use.</summary>
    private void PairTick()
    {
        if (_pair is not { } pair || Busy)
        {
            return;
        }

        if (_pairEnded is { } ended)
        {
            if (DateTime.UtcNow - ended > PairAfter)
            {
                ClosePair();
            }
        }
        else if (DateTime.UtcNow - (pair.LastSeen ?? _pairStarted) > LinkIdle)
        {
            ClosePair();
            ShowHome(HomeStage.Prepare);
            ShowPairText(Loc.T("Pl_Stopped"), string.Empty);
        }
    }

    /// <summary>Both cards, through the corrections being tried. Closing one (a key or a click) closes both; the phone
    /// can open them again.</summary>
    private void ShowPairCards(PairMatchSession pair)
    {
        if (_pair != pair || _pairCards.Count > 0 || _pairEnded is not null || Busy)
        {
            return;
        }

        _pairAwake = DisplayKeepAwake.Acquire("Soft Color Calibrator is matching two screens");
        var shown = pair.Shown;
        for (var i = 0; i < _pairScreens.Count; i++)
        {
            var window = new PairCardWindow(_pairScreens[i].Monitor, _pairScreens[i].Card, shown[i]);
            _pairCards.Add(window);
            window.Closed += (_, _) => ClosePairCards();
            window.Show();
        }

        pair.SetCardsShown(true);
        ShowPairState(pair);
    }

    private void ClosePairCards()
    {
        var open = _pairCards.ToList();
        _pairCards.Clear();
        open.ForEach(w => w.Close());
        _pairAwake?.Dispose();
        _pairAwake = null;
        _pair?.SetCardsShown(false);
    }

    private void ShowPairState(PairMatchSession pair)
    {
        if (_pair != pair)
        {
            return;
        }

        var shown = pair.Shown;
        for (var i = 0; i < _pairCards.Count; i++)
        {
            _pairCards[i].Set(shown[i]);
        }

        var state = pair.Snapshot();
        ShowPairText(state.Title, string.Join(Environment.NewLine, state.Differences.Prepend(state.Detail).Where(t => t.Length > 0)));
    }

    private async Task InstallPairAsync(PairMatchSession pair)
    {
        if (_pair != pair || pair.Result is not var (first, best, tints) || Busy)
        {
            return;
        }

        ClosePairCards();
        string title, detail, tone;
        _calibrating = new CancellationTokenSource();
        PairButton.IsEnabled = false;
        try
        {
            ReleasePairRamps();
            if (tints.All(t => t == ScreenTint.None))
            {
                (title, detail, tone) = first <= PairMatch.Close
                    ? (Loc.T("Eq_AlreadySame"), Loc.F("Eq_AlreadySameText", PairMatchSession.Percent(first)), "good")
                    : (Loc.T("Eq_NoBetter"), Loc.T("Eq_NoBetterText"), "warn");
            }
            else if (await InstallTintsAsync(tints) is { } failure)
            {
                (title, detail, tone) = (Loc.T("Eq_NotInstalled"), failure, "bad");
            }
            else
            {
                var close = best <= 2 * PairMatch.Close;
                (title, detail, tone) = (Loc.T(close ? "Eq_Done" : "Eq_DonePartly"),
                    Loc.F(close ? "Eq_DoneText" : "Eq_DonePartlyText", PairMatchSession.Percent(first), PairMatchSession.Percent(best)), close ? "good" : string.Empty);
            }
        }
        catch (Exception ex) when (PairFailure(ex))
        {
            (title, detail, tone) = (Loc.T("Eq_NotInstalled"), ex.Message, "bad");
        }
        finally
        {
            _calibrating?.Dispose();
            _calibrating = null;
            PairButton.IsEnabled = true;
        }

        _pairEnded = DateTime.UtcNow;
        pair.Finish(title, detail, tone);
        ShowPairText(title, detail);
        ShowHome(HomeStage.Done, tone);
        ShowPairUndo();
        Activate();
    }

    /// <summary>Installs both corrections, or neither: then the screens keep the ones they had. Returns why not.</summary>
    private async Task<string?> InstallTintsAsync(IReadOnlyList<ScreenTint> tints)
    {
        var (failure, earlier) = await new PairInstall<InstalledCalibration>(
            i => CalibrationInstaller.Current(_pairScreens[i].Key),
            i => InstallTintAsync(i, tints[i]),
            async (i, record) => (await CalibrationInstaller.InstallSavedAsync(_pairScreens[i].Monitor, record.DisplayKey, record.Profile,
                record.ProfileFile, record.Target, record.TrialStamp, CancellationToken.None)).Record is not null,
            (i, record) => CalibrationInstaller.RevertAsync(record, _pairScreens[i].Monitor, restoreLoader: false, CancellationToken.None),
            PairFailure).RunAsync(tints.Count);
        return failure is null ? null : earlier switch
        {
            EarlierCorrections.Kept => failure + " " + Loc.T("Eq_EarlierKept"),
            EarlierCorrections.Lost => failure + " " + Loc.T("Eq_EarlierLost"),
            _ => failure,
        };
    }

    private async Task<string?> InstallTintAsync(int screen, ScreenTint tint)
    {
        // Through its curves each screen follows about the usual gamma; the photos compare the screens, not with a standard.
        IReadOnlyList<double> tone = [.. Enumerable.Range(0, 256).Select(i => Math.Pow(i / 255.0, ScreenMatch.TargetGamma))];
        var (monitor, _, key) = _pairScreens[screen];
        var curves = tint.Curves();
        var now = DateTime.Now;
        var fileName = CalibrationProfile.FileName(DisplayLabel(monitor), FormattableString.Invariant($"pair {screen + 1} {now:ss}"), now);
        var profile = IccProfile.ForDisplay(Path.GetFileNameWithoutExtension(fileName), PrimariesOf(monitor), [tone, tone, tone],
            new VideoCardGamma(curves.Ramp(0), curves.Ramp(1), curves.Ramp(2)), now.ToUniversalTime());
        var (record, log) = await CalibrationInstaller.InstallAsync(monitor, key, null, profile, fileName, curves, PairTarget, null, CancellationToken.None);
        if (record is null)
        {
            return log.Count > 0 ? Loc.FromEnglishSentences(log[^1]) : Loc.T("Eq_NotLoaded");
        }

        return CalibrationInstaller.Check(record, monitor).Loaded ? null : Loc.T("Eq_NotLoaded");
    }

    /// <summary>The matched screens connected now, with what was installed on each.</summary>
    private List<(DisplayMonitor Monitor, InstalledCalibration Record)> PairInstalled()
    {
        var records = CalibrationInstaller.All().Where(r => r.Target == PairTarget).ToList();
        return [.. _monitors.Select(m => (Monitor: m, Record: records.FirstOrDefault(r => r.DisplayKey == PairKey(m) || r.DisplayKey == m.DeviceName)))
            .Where(p => p.Record is not null).Select(p => (p.Monitor, p.Record!))];
    }

    private async Task UndoPairAsync()
    {
        foreach (var (monitor, record) in PairInstalled())
        {
            await CalibrationInstaller.RevertAsync(record, monitor, restoreLoader: false, CancellationToken.None);
        }
    }

    private async void PairUndo_Click(object sender, RoutedEventArgs e)
    {
        if (Busy)
        {
            return;
        }

        ClosePair();
        _calibrating = new CancellationTokenSource();
        PairButton.IsEnabled = PairUndoButton.IsEnabled = false;
        try
        {
            await UndoPairAsync();
            ShowHome(HomeStage.Prepare);
            ShowPairText(Loc.T("Eq_Undone"), string.Empty);
        }
        catch (Exception ex) when (PairFailure(ex))
        {
            ShowPairText(Loc.F("Cal_RemoveStopped", ex.Message), string.Empty);
        }
        finally
        {
            _calibrating?.Dispose();
            _calibrating = null;
            PairButton.IsEnabled = PairUndoButton.IsEnabled = true;
            ShowPairUndo();
        }
    }

    private void ShowPairUndo() => PairUndoButton.Visibility = PairInstalled().Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPairText(string title, string detail)
    {
        PairStatusText.Text = title;
        PairStatusText.Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PairDetailText.Text = detail;
        PairDetailText.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Puts back the curves that were loaded before the photos.</summary>
    private void ReleasePairRamps()
    {
        _pairRamps.ForEach(r => r.Dispose());
        _pairRamps.Clear();
    }

    /// <summary>Ends the session: cards, server and held curves; the text stays.</summary>
    private void ClosePair()
    {
        ClosePairCards();
        _pairTimer?.Stop();
        _pairTimer = null;
        _pair?.Dispose();
        _pair = null;
        ReleasePairRamps();
        _pairHold?.Dispose();
        _pairHold = null;
        PairPanel.Visibility = Visibility.Collapsed;
        ShowPairUndo();
    }

    private static string? PairKey(DisplayMonitor monitor)
    {
        try
        {
            return monitor.Edid is { } bytes ? DisplayKey.FromEdid(Edid.Parse(bytes)).Value : null;
        }
        catch (EdidFormatException)
        {
            return null;
        }
    }
}
