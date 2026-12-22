using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class MarkFinderTests
{
    /// <summary>As on a laptop beside a monitor in a phone's photo: light rings 13 pixels wide, the dark ones between them
    /// 6, on a black screen under a lit wall.</summary>
    [Theory]
    [InlineData(9.5, 0)]
    [InlineData(9.5, 1.75)]
    [InlineData(5, 1)]
    public void A_small_mark_is_found_though_its_light_spills_over_its_dark_rings(double module, double spill)
    {
        const double X = 700, Y = 600;
        var image = SyntheticPhoto.Filled(1600, 1200, (x, y) =>
        {
            var far = Math.Max(Math.Abs(x - X), Math.Abs(y - Y));
            var light = (far > (1.5 * module) - spill && far < (2.5 * module) + spill) || (far > (3.5 * module) - spill && far < (4.5 * module) + spill);
            return light ? 0.95f : y < 450 ? 0.5f : 0.06f;
        });

        var mark = MarkFinder.Find(image, TestContext.Current.CancellationToken).Where(m => m.Hits >= 3).Should().ContainSingle().Subject;

        mark.X.Should().BeApproximately(X, 1);
        mark.Y.Should().BeApproximately(Y, 1);
        mark.Module.Should().BeApproximately(module, 0.6);
    }
}
