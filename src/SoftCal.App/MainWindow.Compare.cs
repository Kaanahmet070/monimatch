using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.Core.Analysis;

namespace SoftCal.App;

/// <summary>The full report's before/after view: this report against an earlier one of the same monitor.</summary>
public partial class MainWindow
{
    private DisplayReport? _compareWith;

    /// <summary>The earlier reports of this monitor, newest first; the newest of the same profile is preselected.</summary>
    private void ListEarlierReports(DisplayReport current)
    {
        _compareWith = null;
        var folder = System.IO.Path.Combine(AppPaths.Reports, current.DisplayKey ?? "simulated");
        var earlier = new List<EarlierReport>();
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.GetFiles(folder, "*.json").Where(f => ReportFile().IsMatch(System.IO.Path.GetFileName(f))).OrderDescending())
            {
                try
                {
                    if (ReportWriter.FromJson(File.ReadAllText(file)) is { } report && report.CreatedUtc != current.CreatedUtc)
                    {
                        earlier.Add(new EarlierReport(report));
                    }
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
                {
                    // An unreadable or older-format report is simply not offered.
                }
            }
        }

        CompareList.ItemsSource = earlier;
        CompareList.SelectedItem = earlier.FirstOrDefault(r => string.Equals(r.Report.Profile ?? string.Empty, current.Profile ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            ?? earlier.FirstOrDefault();
        if (earlier.Count == 0)
        {
            ComparisonTable.ItemsSource = new[] { new ComparisonItem(Loc.T("Rep_NoEarlier"), string.Empty, string.Empty, string.Empty) };
        }
    }

    private void Compare_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_report is null || CompareList.SelectedItem is not EarlierReport before)
        {
            return;
        }

        _compareWith = before.Report;
        ComparisonTable.ItemsSource = ReportComparison.Compare(before.Report, _report).Select(ToItem).ToList();
        DrawTone();
    }

    /// <summary>The earlier report's tone curve, drawn under this one's in gray.</summary>
    private void DrawEarlierTone(Func<double, double, System.Windows.Point> at)
    {
        if (_compareWith is null)
        {
            return;
        }

        var earlier = new Polyline { Stroke = Brushes.Gray, StrokeThickness = 1.5 };
        earlier.Points.Add(at(0, 0));
        foreach (var p in _compareWith.Tone.Points)
        {
            earlier.Points.Add(at(p.Code, p.Fraction));
        }

        earlier.Points.Add(at(255, 1));
        ToneCanvas.Children.Add(earlier);
    }

    [GeneratedRegex(@"^\d{8}-\d{6}\.json$")]
    private static partial Regex ReportFile();

    /// <summary>An earlier report as listed: when, which profile, and its gamma.</summary>
    internal sealed record EarlierReport(DisplayReport Report)
    {
        public override string ToString() => Loc.F(
            "Rep_EarlierItem",
            Report.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                + (string.IsNullOrWhiteSpace(Report.Profile) ? string.Empty : " — " + Report.Profile),
            Report.Tone.EffectiveGamma.ToString("0.00", CultureInfo.InvariantCulture));
    }

    /// <summary>A comparison row as shown: the engine's English (K7) in the chosen language.</summary>
    private static ComparisonItem ToItem(ComparisonRow row) => new(Loc.FromEnglish(row.Quantity), Loc.FromEnglish(row.Before), Loc.FromEnglish(row.After), row.Verdict switch
    {
        ComparisonVerdict.Better => Loc.T("Rep_Better"),
        ComparisonVerdict.Worse => Loc.T("Rep_Worse"),
        ComparisonVerdict.Same => Loc.T("Rep_Same"),
        _ => string.Empty,
    });

    internal sealed record ComparisonItem(string Quantity, string Before, string After, string Verdict);
}
