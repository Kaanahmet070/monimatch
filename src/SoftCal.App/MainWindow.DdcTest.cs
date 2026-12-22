using SoftCal.App.Localization;
using System.Windows;
using SoftCal.App.Services;
using SoftCal.Windows.Ddc;
using SoftCal.Windows.Safety;

namespace SoftCal.App;

/// <summary>Step 1's Test button: shows the user, on the monitor itself, whether SoftCal can change its settings over
/// DDC/CI, before any measurement depends on it.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan DdcTestHold = TimeSpan.FromSeconds(2);

    private async void TestDdc_Click(object sender, RoutedEventArgs e)
    {
        if (Simulated || Busy || SelectedMonitor is not { } monitor)
        {
            return;
        }

        _applying = new CancellationTokenSource();
        TestDdcButton.IsEnabled = false;
        ReadDdcButton.IsEnabled = false;
        DdcStatus.Text = Loc.T("Code_DdcWatch");
        UpdateNavigation();
        var channels = DdcCiChannel.Open(monitor);
        try
        {
            if (channels.Count == 0)
            {
                Say(DdcTestOutcome.NoAnswer, false);
                return;
            }

            // A moment to look at the monitor before it changes.
            await Task.Delay(TimeSpan.FromSeconds(1), _applying.Token);
            Guardian.EnsureStarted();
            var result = await DdcTest.RunAsync(channels[0], AppSafety.Journal, DdcTestHold, _applying.Token);
            var seen = result.Outcome == DdcTestOutcome.Changed && MessageBox.Show(
                this,
                Loc.T(result.Darker ? "Code_DdcAskDarker" : "Code_DdcAskBrighter"),
                Loc.T("Code_DdcTestTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes) == MessageBoxResult.Yes;
            Say(result.Outcome, seen);
        }
#pragma warning disable CA1031 // An async void handler must never let an error crash the app; it is shown.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DdcStatus.Text = Loc.T("Code_DdcTestFailed");
            _profileNote = (Loc.F("Code_DdcTestStopped", ex.Message), true);
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }

            _applying.Dispose();
            _applying = null;
            TestDdcButton.IsEnabled = !Simulated;
            ReadDdcButton.IsEnabled = !Simulated;
            UpdateNavigation();
        }
    }

    /// <summary>The test's answer: short beside the buttons, what to do under the table.</summary>
    private void Say(DdcTestOutcome outcome, bool seen)
    {
        var byHand = Loc.T("Code_DdcByHand");
        (DdcStatus.Text, _profileNote) = outcome switch
        {
            DdcTestOutcome.Changed when seen => (Loc.T("Code_DdcWorksShort"), (Loc.T("Code_DdcWorks"), false)),
            DdcTestOutcome.Changed => (
                Loc.T("Code_DdcNoVisibleShort"),
                (Loc.T("Code_DdcNoVisible") + " " + byHand, true)),
            DdcTestOutcome.NoAnswer => (
                "DDC/CI: no answer.",
                (Loc.T("Code_DdcNoAnswer") + " " + byHand, true)),
            DdcTestOutcome.Unsupported => (
                Loc.T("Code_DdcNoBrightnessShort"),
                (Loc.T("Code_DdcNoBrightness") + " " + byHand, true)),
            DdcTestOutcome.Refused => (
                Loc.T("Code_DdcRefusedShort"),
                (Loc.T("Code_DdcRefused") + " " + byHand, true)),
            _ => (
                Loc.T("Code_DdcNotPutBackShort"),
                (Loc.T("Code_DdcNotPutBack"), true)),
        };
    }
}
