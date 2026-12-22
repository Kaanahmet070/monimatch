using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AwesomeAssertions;
using SoftCal.App.Localization;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>The window is laid out without being shown. With SOFTCAL_SCREENS set to a folder (and only this class run:
/// the language is one for the whole process) its pictures are saved there, in every language.</summary>
public sealed class HomeScreenTests
{
    [Fact]
    public void Each_step_of_the_home_screen_fits_the_window()
    {
        var folder = Environment.GetEnvironmentVariable("SOFTCAL_SCREENS");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                foreach (var language in folder is null ? [Loc.Language] : Loc.SupportedLanguages)
                {
                    if (folder is not null)
                    {
                        Loc.Initialize(language, null);
                    }

                    Lay(language, folder);
                }

                if (folder is not null)
                {
                    ChangeLanguage();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(60)).Should().BeTrue();
        failure.Should().BeNull();
    }

    /// <summary>With real windows, beyond the edge of the screens.</summary>
    private static void ChangeLanguage()
    {
        Loc.Initialize("tr", null);
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
        window.Show();
        var next = window.Reopen("de");
        window.IsVisible.Should().BeFalse("the earlier window closes");
        (next.IsVisible, next.Left, next.Width).Should().Be((true, -20000, window.Width));
        next.PairButton.Content.Should().Be(Loc.Lookup("Eq_Start", System.Globalization.CultureInfo.GetCultureInfo("de")));
        next.LanguageBox.SelectedItem.Should().Be("Deutsch");
        next.Close();
    }

    private static void Lay(string language, string? folder)
    {
        var window = new MainWindow();
        var size = new Size(1044, 701);
        foreach (var stage in Enum.GetValues<MainWindow.HomeStage>())
        {
            window.PairStatusText.Text = Loc.T(stage == MainWindow.HomeStage.Done ? "Eq_Done" : "Eq_Scan");
            window.PairDetailText.Text = stage == MainWindow.HomeStage.Done ? Loc.F("Eq_DoneText", 104, 4) : Loc.T("Eq_Paused");
            window.PairStatusText.Visibility = window.PairDetailText.Visibility = stage == MainWindow.HomeStage.Prepare ? Visibility.Collapsed : Visibility.Visible;
            window.ShowHome(stage, "good");
            window.TintPicture(stage == MainWindow.HomeStage.Done ? 0 : 1, animate: false);
            Picture(window, size, folder is null ? null : Path.Combine(folder, $"{language}-{stage}.png"));
            var end = window.PairButton.TranslatePoint(new Point(0, window.PairButton.ActualHeight), (UIElement)window.Content);
            window.PairButton.ActualWidth.Should().BeGreaterThan(100);
            end.Y.Should().BeLessThan(size.Height, "{0} needs no scrolling", stage);
        }

        if (folder is not null)
        {
            window.HomeView.Visibility = Visibility.Collapsed;
            window.ExpertView.Visibility = Visibility.Visible;
            Picture(window, size, Path.Combine(folder, $"{language}-Expert.png"));
        }

        window.Close();
    }

    private static void Picture(MainWindow window, Size size, string? file)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
        if (file is null)
        {
            return;
        }

        var target = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var context = back.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(size));
        }

        target.Render(back);
        target.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
