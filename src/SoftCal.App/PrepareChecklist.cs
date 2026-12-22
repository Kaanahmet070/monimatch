using SoftCal.App.Localization;
using SoftCal.Windows.OsState;

namespace SoftCal.App;

/// <summary>How one line of the "before you start" list stands.</summary>
internal enum PrepareState
{
    /// <summary>Checked by SoftCal and fine.</summary>
    Ok,

    /// <summary>Checked by SoftCal and the user must change it (the finding below says how).</summary>
    Fix,

    /// <summary>Checked by SoftCal, which deals with it itself while measuring.</summary>
    Handled,

    /// <summary>Cannot be checked by SoftCal: the user looks after it.</summary>
    Manual,

    /// <summary>Not checked (the simulator).</summary>
    NotChecked,
}

/// <summary>One line of the list, with its mark.</summary>
internal sealed record PrepareRow(string Text, PrepareState State)
{
    public string Glyph => State switch
    {
        PrepareState.Ok => "✓",
        PrepareState.Fix => "✗",
        PrepareState.Handled => "↺",
        PrepareState.NotChecked => "–",
        _ => "•",
    };
}

/// <summary>
/// The "before you start" list on step 1: what SoftCal reads from Windows (Night light, a color filter, HDR, automatic
/// brightness, Energy saver), each marked from the preflight findings, then what only the user can see to (warm-up,
/// room light, the monitor's own picture modes, the phone). It reads the findings and changes nothing.
/// </summary>
internal static class PrepareChecklist
{
    // The preflight's own sentences (WindowsColorState.cs), matched to tell the two Power findings and HDR apart.
    internal const string HdrOn = "HDR is on.";
    internal const string AutoBrightnessPrefix = "Automatic brightness";
    internal const string EnergySaverPrefix = "Energy saver";

    /// <param name="findings">The preflight's findings, or null when nothing was read (the simulator).</param>
    public static IReadOnlyList<PrepareRow> Build(IReadOnlyList<PreflightFinding>? findings)
    {
        var rows = new List<PrepareRow>
        {
            Checked(findings, f => f.Area == "Night light", "Prep_NightLightOff"),
            Checked(findings, f => f.Area == "Color filters", "Prep_ColorFilterOff"),
            findings is null ? new(Loc.T("Prep_HdrOff"), PrepareState.NotChecked)
                : findings.Any(f => f.Message == HdrOn) ? new(Loc.T("Prep_HdrHandled"), PrepareState.Handled)
                : new(Loc.T("Prep_HdrOff"), PrepareState.Ok),
            Checked(findings, f => f.Area == "Power" && f.Message.StartsWith(AutoBrightnessPrefix, StringComparison.Ordinal), "Prep_AutoBrightnessOff"),
            Checked(findings, f => f.Area == "Power" && f.Message.StartsWith(EnergySaverPrefix, StringComparison.Ordinal), "Prep_EnergySaverOff"),
            new(Loc.T("Prep_WarmUp"), PrepareState.Manual),
            new(Loc.T("Prep_RoomLight"), PrepareState.Manual),
            new(Loc.T("Prep_MonitorModes"), PrepareState.Manual),
            new(Loc.T("Prep_Phone"), PrepareState.Manual),
        };
        return rows;
    }

    /// <summary>A Windows check: fine, or the finding's own sentence (its fix and button are in the list below).</summary>
    private static PrepareRow Checked(IReadOnlyList<PreflightFinding>? findings, Func<PreflightFinding, bool> match, string okKey)
    {
        if (findings is null)
        {
            return new(Loc.T(okKey), PrepareState.NotChecked);
        }

        var finding = findings.FirstOrDefault(f => match(f) && f.Severity != FindingSeverity.Info);
        return finding is null ? new(Loc.T(okKey), PrepareState.Ok) : new(Loc.FromEnglish(finding.Message), PrepareState.Fix);
    }
}
