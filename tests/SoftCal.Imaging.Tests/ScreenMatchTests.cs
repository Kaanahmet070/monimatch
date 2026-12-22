using AwesomeAssertions;
using SoftCal.Core.Calibration;
using SoftCal.Core.Color;
using Xunit;

namespace SoftCal.Imaging.Tests;

/// <summary>Two synthetic screens with their own gamma and white, photographed, corrected, and photographed again
/// through the curves.</summary>
public sealed class ScreenMatchTests
{
    private const int W = 1600;
    private const int H = 1200;

    private static readonly PhotoCard Card = ToneCard.Create(1920, 1080, 3);
    private static readonly Screen Warm = new(2.2, new Vec3(1, 1, 0.75));
    private static readonly Screen Blue = new(1.95, new Vec3(0.75, 0.8, 1));

    private sealed record Screen(double Gamma, Vec3 White)
    {
        public double Light(double code, int channel) => White[channel] * Math.Pow(code / 255, Gamma);
    }

    private static PhotoToneResult Shoot(Screen screen, CalibrationCurves curves, double degrees, double exposure, Vec3 whiteBalance)
    {
        var plain = SyntheticPhoto.Take(Card, SyntheticPhoto.Place(Card, W, H, 0.8, degrees, 0.03), W, H,
            (code, c) => whiteBalance[c] * screen.Light(curves.OutputAt(c, code), c), exposure: exposure, noise: 0.0005);
        var rgb = new float[W * H * 3];
        for (var i = 0; i < W * H; i++)
        {
            (rgb[i * 3], rgb[(i * 3) + 1], rgb[(i * 3) + 2]) = plain[i % W, i / W];
        }

        // This camera sees the screen's own red, green and blue, then white-balances each photo as it likes.
        var photo = new PhotoImage(W, H, 1, W, H, PhotoEncoding.Linear, rgb, new bool[W * H])
        {
            ToCommonColor = RgbPrimaries.Srgb.RgbToXyz() * Matrix3.Diagonal(new Vec3(1 / whiteBalance.X, 1 / whiteBalance.Y, 1 / whiteBalance.Z)),
        };
        return PhotoTone.Measure(photo, Card, PhotoSuitability.Measurable, TestContext.Current.CancellationToken);
    }

    private static ScreenPhotos Photos(string name, Screen screen, CalibrationCurves? curves = null) => new(name, RgbPrimaries.Srgb,
        [
            Shoot(screen, curves ?? CalibrationCurves.Identity, 1, 0.7, new Vec3(1, 1, 1)),
            Shoot(screen, curves ?? CalibrationCurves.Identity, -2, 0.5, new Vec3(1.2, 1, 0.8)),
        ]);

    private static Vec3 White(ScreenPhotos photos)
    {
        var w = RgbPrimaries.Srgb.XyzToRgb() * photos.Results[0].White!.Value;
        return w * (1 / w.Y);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void Corrected_screens_photographed_again_look_alike(int? reference)
    {
        var plan = ScreenMatch.Solve([Photos("warm", Warm), Photos("blue", Blue)], reference);

        plan.Problems.Should().BeEmpty();
        var after = new[] { Photos("warm", Warm, plan.Screens[0].Curves), Photos("blue", Blue, plan.Screens[1].Curves) };
        foreach (var screen in after)
        {
            PhotoToneSummary.Of(screen.Results)!.Gamma.Should().BeApproximately(2.2, 0.05);
        }

        var (a, b) = (White(after[0]), White(after[1]));
        (b.X / a.X).Should().BeApproximately(1, 0.02);
        (b.Z / a.Z).Should().BeApproximately(1, 0.02);
        plan.Screens.Should().OnlyContain(s => s.Drive.Max <= 1.0000001 && s.LightKept > 0.5 && s.LightKept <= 1.0000001);
        if (reference == 0)
        {
            plan.Screens[0].Changed.Should().BeFalse();
            plan.Screens[0].Curves.Should().Be(CalibrationCurves.Identity);
            plan.Screens[1].Drive.Z.Should().BeApproximately(0.75 * 0.75, 0.02, "the blue screen's blue is too strong by 1/0.75 and by 1/0.75 again");
        }
    }

    [Fact]
    public void The_curves_rise_steadily_from_black()
    {
        var curves = ScreenMatch.Solve([Photos("warm", Warm), Photos("blue", Blue)], null).Screens[1].Curves;

        for (var c = 0; c < 3; c++)
        {
            curves[c][0].Should().Be(0);
            curves[c].Zip(curves[c].Skip(1)).Should().OnlyContain(p => p.Second > p.First);
            curves[c][255].Should().BeLessThanOrEqualTo(255);
        }
    }

    [Fact]
    public void Photos_that_disagree_or_are_too_few_do_not_make_a_tone_correction()
    {
        var warm = Photos("warm", Warm);
        ScreenMatch.Solve([warm], null).Problems.Should().ContainSingle();
        ScreenMatch.Solve([warm, Photos("blue", Blue) with { Results = [warm.Results[0]] }], null).Problems.Should().ContainSingle();

        // One shot of a screen reads another gamma: its tone is left alone, its white still matched.
        var mixed = new ScreenPhotos("mixed", RgbPrimaries.Srgb, [Photos("x", Blue).Results[0], Photos("y", Blue with { Gamma = 2.3 }).Results[0]]);
        var plan = ScreenMatch.Solve([warm, mixed], 0);
        plan.Screens[1].ToneCorrected.Should().BeFalse();
        plan.Screens[1].Notes.Should().ContainSingle();

        // And a white that changes from shot to shot is not matched at all.
        var changing = new ScreenPhotos("changing", RgbPrimaries.Srgb, [Photos("x", Blue).Results[0], warm.Results[0]]);
        ScreenMatch.Solve([warm, changing], 0).Screens.Should().BeEmpty();
    }

    [Fact]
    public void A_dng_tells_how_to_undo_its_white_balance()
    {
        // The same white light, white-balanced differently by the phone in two photos, comes back the same.
        double[] matrix = [0.957, -0.38, -0.129, -0.422, 1.309, 0.089, -0.099, 0.21, 0.467];
        Vec3 White(double red, double blue)
        {
            var code = new[] { (int)(8000 * red), 20000, (int)(10000 * blue) };
            var dng = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, c) => code[c]), 800, 700, 3, 34892,
                rootExtra: r => r.SRationals(50722, matrix).SRationals(50727, red, 1, blue));
            var image = PhotoImport.Load(dng, "a.dng", cancel: TestContext.Current.CancellationToken).Image!;
            var (pr, pg, pb) = image[10, 10];
            return image.ToCommonColor!.Value * new Vec3(pr, pg, pb);
        }

        var (a, b) = (White(2.66, 1.75), White(2.6, 1.36));
        (b.X / b.Y).Should().BeApproximately(a.X / a.Y, 1e-3);
        (b.Z / b.Y).Should().BeApproximately(a.Z / a.Y, 1e-3);

        var plain = PixelFixtures.Dng(PixelFixtures.Samples(800, 700, 3, (_, _, _) => 10000), 800, 700, 3, 34892);
        PhotoImport.Load(plain, "a.dng", cancel: TestContext.Current.CancellationToken).Image!.ToCommonColor.Should().BeNull("it carries no color matrix");
    }
}
