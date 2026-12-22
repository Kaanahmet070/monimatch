using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SoftCal.App.Localization;
using SoftCal.App.Services;

namespace SoftCal.App;

/// <summary>The home screen: two screens matched in three steps (prepare, scan, done), with one thing to do on each. The
/// older one-monitor tools open from its corner.</summary>
public partial class MainWindow
{
    internal enum HomeStage
    {
        Prepare,
        Scan,
        Done,
    }

    private bool _listingLanguages;

    private bool AtHome => HomeView.Visibility == Visibility.Visible;

    /// <summary>Shows what belongs to <paramref name="stage"/>; <paramref name="tone"/> is that of the result.</summary>
    internal void ShowHome(HomeStage stage, string tone = "")
    {
        var steps = new[] { HomeStep1, HomeStep2, HomeStep3 };
        for (var i = 0; i < steps.Length; i++)
        {
            var current = i == (int)stage;
            var circle = (Border)steps[i].Children[0];
            circle.Background = (Brush)FindResource(current ? "AccentBrush" : "LineBrush");
            circle.SetValue(TextElement.ForegroundProperty, current ? Brushes.White : (Brush)FindResource("TextDimBrush"));
            var label = (TextBlock)steps[i].Children[1];
            label.Foreground = (Brush)FindResource(current ? "TextBrush" : "TextDimBrush");
            label.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }

        HomeIntro.Visibility = HomeReady.Visibility = Shown(stage == HomeStage.Prepare);
        PairPanel.Visibility = Shown(stage == HomeStage.Scan);
        HomePicture.Visibility = Shown(stage != HomeStage.Scan);
        PairButton.Content = Loc.T(stage switch
        {
            HomeStage.Scan => "Eq_Cancel",
            HomeStage.Done => "Home_Again",
            _ => "Eq_Start",
        });
        PairButton.Style = (Style)FindResource(stage == HomeStage.Prepare ? "HomeButton" : "HomeQuietButton");
        ExpertButton.IsEnabled = LanguageBox.IsEnabled = stage != HomeStage.Scan;
        TintPicture(stage == HomeStage.Done && tone == "good" ? 0 : 1, animate: stage == HomeStage.Done);

        static Visibility Shown(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void TintPicture(double opacity, bool animate)
    {
        foreach (var tint in new[] { HomeTintLeft, HomeTintRight })
        {
            tint.BeginAnimation(OpacityProperty, animate && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(opacity, TimeSpan.FromSeconds(1.2)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } }
                : null);
            tint.Opacity = opacity;
        }
    }

    private void Expert_Click(object sender, RoutedEventArgs e)
    {
        if (Busy)
        {
            return;
        }

        ClosePair();
        HomeView.Visibility = Visibility.Collapsed;
        ExpertView.Visibility = Visibility.Visible;
        OnEnter(_step);
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (Busy)
        {
            return;
        }

        OnLeave(_step);
        CloseAim();
        CloseLink();
        ExpertView.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        ShowPairText(string.Empty, string.Empty);
        ShowHome(HomeStage.Prepare);
        ShowPairUndo();
    }

    private void ShowLanguages()
    {
        _listingLanguages = true;
        LanguageBox.ItemsSource = Loc.SupportedLanguages.Select(Loc.NativeName).ToList();
        LanguageBox.SelectedIndex = Loc.SupportedLanguages.ToList().IndexOf(Loc.Language);
        _listingLanguages = false;
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_listingLanguages || LanguageBox.SelectedIndex < 0 || Busy)
        {
            return;
        }

        var language = Loc.SupportedLanguages[LanguageBox.SelectedIndex];
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(Path.Combine(AppPaths.Root, "language.txt"), language);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not kept for the next start; this window still changes.
            AppPaths.WriteErrorLog(ex);
        }

        Reopen(language);
    }

    /// <summary>Texts are read when a window is made: another language is a new window in the same place.</summary>
    internal MainWindow Reopen(string language)
    {
        Loc.Initialize(language, null);
        var place = RestoreBounds;
        var next = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = place.Left, Top = place.Top, Width = place.Width, Height = place.Height };
        next.Show();
        next.WindowState = WindowState;
        Close();
        return next;
    }
}
