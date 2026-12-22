using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class PhotoSeriesTests
{
    private static PhotoInspection Jpeg(uint exposure = 120, ushort iso = 50, bool manual = true, ushort focal = 686) =>
        PhotoInspector.Inspect(Fixtures.IPhoneJpeg(exposureDenominator: exposure, iso: iso, manual: manual, focalTenths: focal), "x.jpg");

    [Fact]
    public void Shots_taken_alike_have_no_differences() =>
        PhotoSeries.Differences([Jpeg(), Jpeg(), Jpeg()]).Should().BeEmpty();

    [Fact]
    public void A_single_shot_has_nothing_to_compare() =>
        PhotoSeries.Differences([Jpeg(exposure: 60)]).Should().BeEmpty();

    [Fact]
    public void A_changed_exposure_and_iso_are_named()
    {
        var problems = PhotoSeries.Differences([Jpeg(), Jpeg(exposure: 60, iso: 100)]);

        problems.Should().BeEquivalentTo(
            "The exposure time changed between shots (1/120 s – 1/60 s): lock the exposure (AE/AF lock).",
            "The ISO changed between shots (50 – 100): lock the exposure (AE/AF lock).");
    }

    [Fact]
    public void A_changed_lens_and_automatic_white_balance_are_named()
    {
        var problems = PhotoSeries.Differences([Jpeg(), Jpeg(focal: 2400, manual: false)]);

        problems.Should().Contain("The shots were taken with different lenses or zoom: keep the same one (1×).");
        problems.Should().Contain("The white balance was automatic: gray balance between shots is only an estimate.");
    }

    [Fact]
    public void Mixed_formats_are_named_and_refused_shots_are_ignored()
    {
        var refused = PhotoInspector.Inspect(Fixtures.IPhoneJpeg(width: 100, height: 100, exposureDenominator: 10), "small.jpg");
        var dng = PhotoInspector.Inspect(Fixtures.ProRaw(), "a.dng");

        PhotoSeries.Differences([Jpeg(), refused]).Should().BeEmpty();
        PhotoSeries.Differences([Jpeg(), dng]).Should().Contain("The shots are in different formats: take them all in the same one.");
    }

    [Theory]
    [InlineData(1.0 / 120, "1/120 s")]
    [InlineData(0.25, "1/4 s")]
    [InlineData(0.5, "0.5 s")]
    [InlineData(2.0, "2 s")]
    public void Exposure_times_read_as_the_camera_shows_them(double seconds, string shown) =>
        PhotoSeries.Seconds(seconds).Should().Be(shown);
}
