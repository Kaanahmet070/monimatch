using AwesomeAssertions;
using SoftCal.Windows.Displays;
using SoftCal.Windows.NightLight;
using SoftCal.Windows.OsState;
using SoftCal.Windows.Power;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>The "before you start" list marks each Windows check from the real preflight rules.</summary>
public sealed class PrepareChecklistTests
{
    private static readonly ColorFilterState NoFilters = new(false, null);
    private static readonly PowerState Mains = new(false, false, null, null);
    private static readonly AdvancedColorState Sdr = new("RGB", 8, true, false, false, "SDR", false, false, false);
    private static readonly AdvancedColorState Hdr = new("RGB", 10, true, true, false, "HDR", true, true, false);

    private static NightLightReport NightLight(bool? active, bool? schedule = false) => new([], active, 2631, schedule, "test");

    private static DisplayColorState Display(AdvancedColorState advanced) =>
        new(@"\\.\DISPLAY1", "Test", null, advanced, true, true, "RGB, full (VESA) range, 8 bpc", null);

    private static PrepareState[] States(IReadOnlyList<PreflightFinding>? findings) =>
        PrepareChecklist.Build(findings).Select(r => r.State).ToArray();

    [Fact]
    public void A_clean_system_marks_every_check_ok_and_leaves_the_rest_to_the_user()
    {
        var findings = WindowsColorStateProbe.Evaluate(NightLight(false), NoFilters, Mains, false, [Display(Sdr)]);

        States(findings).Should().Equal(
            PrepareState.Ok, PrepareState.Ok, PrepareState.Ok, PrepareState.Ok, PrepareState.Ok,
            PrepareState.Manual, PrepareState.Manual, PrepareState.Manual, PrepareState.Manual);
    }

    [Fact]
    public void What_must_be_changed_is_marked_and_hdr_is_left_to_softcal()
    {
        var findings = WindowsColorStateProbe.Evaluate(
            NightLight(true), new ColorFilterState(true, 0), new PowerState(true, true, false, true), false, [Display(Hdr)]);

        States(findings).Take(5).Should().Equal(
            PrepareState.Fix, PrepareState.Fix, PrepareState.Handled, PrepareState.Fix, PrepareState.Fix);
    }

    [Fact]
    public void A_night_light_schedule_is_something_to_change()
    {
        var findings = WindowsColorStateProbe.Evaluate(NightLight(false, schedule: true), NoFilters, Mains, false, [Display(Sdr)]);

        States(findings)[0].Should().Be(PrepareState.Fix);
    }

    [Fact]
    public void A_row_to_change_says_what_was_found_in_the_chosen_language()
    {
        var findings = WindowsColorStateProbe.Evaluate(NightLight(true), NoFilters, Mains, false, [Display(Sdr)]);

        var row = PrepareChecklist.Build(findings)[0];
        row.Text.Should().Be(SoftCal.App.Localization.Loc.FromEnglish(findings[0].Message));
        if (SoftCal.App.Localization.Loc.Language == "tr")
        {
            row.Text.Should().NotBe(findings[0].Message);
        }
    }

    [Fact]
    public void On_the_simulator_nothing_is_checked()
    {
        States(null).Take(5).Should().OnlyContain(s => s == PrepareState.NotChecked);
        PrepareChecklist.Build(null).Should().OnlyContain(r => r.Text.Length > 0 && r.Glyph.Length > 0);
    }
}
