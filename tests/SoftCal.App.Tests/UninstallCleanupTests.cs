using AwesomeAssertions;
using SoftCal.App.Services;
using Xunit;

namespace SoftCal.App.Tests;

public sealed class UninstallCleanupTests
{
    [Theory]
    [InlineData("EDID-B", 1)]
    [InlineData(@"\\.\DISPLAY1", 0)]
    [InlineData("EDID-C", null)]
    public void A_record_is_only_taken_back_from_its_own_display(string recorded, int? expected) =>
        UninstallCleanup.Match(recorded, [(null, @"\\.\DISPLAY1"), ("EDID-B", @"\\.\DISPLAY2")]).Should().Be(expected);

    [Theory]
    [InlineData(1, "EDID-B", true)]
    [InlineData(1, "EDID-C", false)]
    [InlineData(2, "EDID-B", false)] // the second record is damaged
    public void Uninstall_warns_when_a_correction_would_stay(int recordFiles, string readable, bool allReachable) =>
        UninstallCleanup.AllReachable(recordFiles, [readable], [("EDID-B", @"\\.\DISPLAY2")]).Should().Be(allReachable);
}
