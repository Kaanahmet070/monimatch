using System.IO;
using AwesomeAssertions;
using SoftCal.App.Services;
using SoftCal.Core.Calibration;
using Xunit;

namespace SoftCal.App.Tests;

public sealed class MatchPreviewTests
{
    [Fact]
    public void The_preview_picture_changes_exactly_as_the_curves_say()
    {
        var scene = PreviewScene.Render(320, 200);
        scene.Should().HaveCount(320 * 200 * 3);
        scene.Distinct().Count().Should().BeGreaterThan(200, "it holds a smooth ramp from black to white");
        PreviewScene.Through(scene, CalibrationCurves.Identity).Should().Equal(scene);

        var identity = CalibrationCurves.Identity;
        var lessBlue = new CalibrationCurves(identity.Red, identity.Green, [.. identity.Blue.Select(v => v / 2)]);
        var after = PreviewScene.Through(scene, lessBlue);
        after.Where((_, i) => i % 3 != 2).Should().Equal(scene.Where((_, i) => i % 3 != 2));
        after.Max().Should().Be(255);
        after.Where((_, i) => i % 3 == 2).Max().Should().Be(128);
    }

    [Fact]
    public void Only_the_last_session_of_raw_photos_is_used()
    {
        var folder = Directory.CreateTempSubdirectory("softcal-batch-").FullName;
        try
        {
            var now = new DateTime(2026, 12, 20, 1, 0, 0, DateTimeKind.Utc);
            foreach (var (name, minutes) in new[] { ("old.dng", -300), ("b.dng", -5), ("a.dng", -20), ("c.dng", 0), ("d.jpg", 0) })
            {
                File.WriteAllBytes(Path.Combine(folder, name), [1]);
                File.SetLastWriteTimeUtc(Path.Combine(folder, name), now.AddMinutes(minutes));
            }

            MainWindow.LastBatch(folder).Select(Path.GetFileName).Should().Equal("a.dng", "b.dng", "c.dng");
            MainWindow.LastBatch(Path.Combine(folder, "none")).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
