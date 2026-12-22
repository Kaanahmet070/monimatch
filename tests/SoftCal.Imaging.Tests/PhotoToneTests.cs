using System.Windows.Media;
using System.Windows.Media.Imaging;
using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

public sealed class PhotoToneTests
{
    private const int PhotoWidth = 1600;
    private const int PhotoHeight = 1200;

    private static readonly PhotoCard Card = ToneCard.Create(1920, 1080, 7);

    private static double Srgb(double v) => v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;

    private static Func<int, int, double> PowerDisplay(double red, double green, double blue) =>
        (code, channel) => Math.Pow(code / 255.0, channel switch { 0 => red, 1 => green, _ => blue });

    private static PhotoToneResult Measure(
        Func<int, int, double> display, PhotoSuitability suitability = PhotoSuitability.Measurable, double degrees = 3, double noise = 0.002,
        Func<double, double>? camera = null, PhotoEncoding encoding = PhotoEncoding.Linear, double exposure = 0.8,
        Func<int, int, double>? shading = null)
    {
        var photo = SyntheticPhoto.Take(Card, SyntheticPhoto.Place(Card, PhotoWidth, PhotoHeight, 0.8, degrees, 0.04), PhotoWidth, PhotoHeight,
            display, exposure: exposure, noise: noise, camera: camera, encoding: encoding, shading: shading);
        return PhotoTone.Measure(photo, Card, suitability, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_tone_card_has_a_row_per_level_and_its_grays_span_the_gamma_range()
    {
        ToneCard.Levels.Select(l => l.Fraction).Should().Equal(0.5, 0.25, 0.125, 0.0625);
        foreach (var level in ToneCard.Levels)
        {
            level.Candidates.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems().And.HaveCount(ToneCard.CandidatesPerLevel);
            var expected = 255 * Math.Pow(level.Fraction, 1 / 2.2);
            level.Candidates[0].Should().BeLessThan((byte)expected);
            level.Candidates[^1].Should().BeGreaterThan((byte)expected);
        }

        Card.Patches.Should().HaveCount(70);
        var first = Card.Patches.Take(ToneCard.Columns).ToList();
        first.Where((_, i) => i % 2 == 0).Should().OnlyContain(p => p.Fill == PatchFill.GrayLines(255, 1, 1), "every gray has lines on both sides");
        first.Where((_, i) => i % 2 == 1).Select(p => p.Fill.R).Should().Equal(ToneCard.Levels[0].Candidates);
        first.Select(p => p.Y).Should().AllBeEquivalentTo(first[0].Y);
    }

    [Theory]
    [InlineData(1.8)]
    [InlineData(2.2)]
    [InlineData(2.6)]
    public void A_power_law_screen_gives_back_its_gamma(double gamma)
    {
        var result = Measure(PowerDisplay(gamma, gamma, gamma));

        result.Problems.Should().BeEmpty();
        result.Status.Should().Be("measured_relative");
        result.Levels.Should().HaveCount(4);
        foreach (var level in result.Levels)
        {
            level.Code.Should().BeApproximately(255 * Math.Pow(level.Fraction, 1 / gamma), 1.0, $"the {level.Fraction} level");
            level.Tint.Should().BeNull();
        }

        result.EffectiveGamma.Should().BeApproximately(gamma, 0.05);
        result.LogLogSlope.Should().BeApproximately(gamma, 0.05);
        result.MidGrayTint.Should().BeNull();
    }

    [Fact]
    public void An_srgb_screen_scores_its_usual_effective_gamma()
    {
        var result = Measure((code, _) => code / 255.0 <= 0.04045 ? code / 255.0 / 12.92 : Math.Pow(((code / 255.0) + 0.055) / 1.055, 2.4));

        result.Problems.Should().BeEmpty();
        result.EffectiveGamma.Should().BeApproximately(2.22, 0.05);
    }

    [Fact]
    public void A_processed_photo_gives_the_same_gamma_as_an_estimate()
    {
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), PhotoSuitability.EstimateOnly, camera: Srgb, encoding: PhotoEncoding.DisplayReferred);

        result.Problems.Should().BeEmpty();
        result.Status.Should().Be("estimated");
        result.Notes.Should().Contain(n => n.Contains("estimate", StringComparison.Ordinal));
        result.EffectiveGamma.Should().BeApproximately(2.2, 0.05);
        result.EffectiveGammaRange!.Value.Contains(2.2).Should().BeTrue();
        result.EffectiveGammaRange.Value.High.Should().BeGreaterThan(result.EffectiveGammaRange.Value.Low + 0.1);
        result.Notes.Should().Contain(n => n.Contains("ProRAW", StringComparison.Ordinal));
    }

    [Fact]
    public void A_linear_photo_has_no_range()
    {
        Measure(PowerDisplay(2.2, 2.2, 2.2)).EffectiveGammaRange.Should().BeNull();
    }

    [Fact]
    public void A_camera_curve_other_than_srgb_moves_the_estimate_within_its_range()
    {
        // The photo resolves the lines, so a phone curve unlike sRGB biases the sRGB-based estimate; the range holds it.
        // 1.9 lies inside the curves tried; at their very end (1.8) the reading error of ±0.003 would decide the test.
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), PhotoSuitability.EstimateOnly, camera: v => Math.Pow(v, 1 / 1.9), encoding: PhotoEncoding.DisplayReferred);

        result.HasResult.Should().BeTrue();
        result.EffectiveGamma.Should().NotBeApproximately(2.2, 0.1);
        result.EffectiveGammaRange!.Value.Contains(2.2).Should().BeTrue();
    }

    [Fact]
    public void A_large_processed_photo_file_is_shrunk_without_darkening_the_lines()
    {
        // A file larger than the 2048-pixel working size is shrunk; its line patches must average as light, as on the
        // screen, not as encoded values (that would read the 1:1 lines about 20 % dark).
        const int W = 3000, H = 2250;
        var photo = SyntheticPhoto.Take(Card, SyntheticPhoto.Place(Card, W, H, 0.8, 2, 0.03), W, H, PowerDisplay(2.2, 2.2, 2.2),
            noise: 0.002, camera: Srgb, encoding: PhotoEncoding.DisplayReferred);
        var png = PixelFixtures.Encoded(new PngBitmapEncoder(), W, H, PixelFormats.Rgb24,
            (x, y, c) => (int)Math.Round(255 * (c switch { 0 => photo[x, y].R, 1 => photo[x, y].G, _ => photo[x, y].B })));

        var import = PhotoImport.Load(png, "card.png", cancel: TestContext.Current.CancellationToken);
        import.Image!.Scale.Should().Be(2);
        var result = PhotoTone.Measure(import.Image, Card, import.Inspection.Suitability, TestContext.Current.CancellationToken);

        result.Problems.Should().BeEmpty();
        result.Status.Should().Be("estimated");
        result.EffectiveGamma.Should().BeApproximately(2.2, 0.06);
    }

    [Theory]
    [InlineData("tilt")]
    [InlineData("lens")]
    [InlineData("laptop")]
    [InlineData("side")]
    public void Light_falling_off_across_the_screen_does_not_move_the_gamma(string kind)
    {
        // As real ProRAW photos showed (2026-12-20): one side brighter, the lens darkening the corners, a laptop whose
        // middle looks 45 % brighter than its sides, and a phone held off to one side (the ends differ two to one).
        // Comparing each gray with the two ends of its row alone read the laptop's gamma 0.4 too low.
        var across = (int x) => (2.0 * x / PhotoWidth) - 1;
        Func<int, int, double> shading = kind switch
        {
            "tilt" => (x, y) => 1.05 - (0.10 * x / PhotoWidth) - (0.06 * y / PhotoHeight),
            "lens" => (x, y) => 1 - (0.25 * (Math.Pow((x - (PhotoWidth / 2.0)) / PhotoWidth, 2) + Math.Pow((y - (PhotoHeight / 2.0)) / PhotoWidth, 2))),
            "laptop" => (x, _) => Math.Exp(-0.6 * across(x) * across(x)),
            _ => (x, _) => Math.Exp((-0.5 * across(x) * across(x)) - (0.5 * across(x)) - 0.2),
        };
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), shading: shading);

        result.Problems.Should().BeEmpty();
        result.Status.Should().Be("measured_relative");
        result.EffectiveGamma.Should().BeApproximately(2.2, 0.05);
        result.Levels.Should().OnlyContain(l => l.Tint == null);
        result.Notes.Contains(PhotoTone.SideNote).Should().Be(kind == "side");
    }

    [Fact]
    public void A_blue_shadow_tint_is_named()
    {
        // Blue follows a lower gamma than red and green: grays get bluer towards black.
        var result = Measure(PowerDisplay(2.2, 2.2, 1.9));

        result.Problems.Should().BeEmpty();
        var deepest = result.Levels[^1];
        deepest.Balance.Z.Should().BeGreaterThan(1.1);
        deepest.Tint.Should().Be("bluish");
        result.Levels[0].Balance.Z.Should().BeGreaterThan(result.Levels[0].Balance.X);
        result.HalfLightCodes!.Value.Z.Should().BeLessThan(result.HalfLightCodes.Value.X - 5);
    }

    [Fact]
    public void Noise_widens_the_uncertainty_but_keeps_the_gamma()
    {
        // Real ProRAW photos had about 0.0004 per pixel in the darkest gray; this is over ten times that.
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), noise: 0.005);

        result.Problems.Should().BeEmpty();
        result.EffectiveGamma.Should().BeApproximately(2.2, 0.06);
        result.Levels.Should().AllSatisfy(l => l.Uncertainty.Should().BeGreaterThan(0).And.BeLessThan(0.05));
        result.Levels.Should().AllSatisfy(l => l.Tint.Should().BeNull());
    }

    [Fact]
    public void A_photo_too_noisy_for_the_dark_grays_is_refused()
    {
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), noise: 0.02);

        result.Status.Should().Be("unavailable");
        result.Problems.Should().Contain(p => p.Contains("too noisy", StringComparison.Ordinal));
    }

    [Fact]
    public void A_screen_outside_the_cards_range_is_named_level_by_level()
    {
        var steep = Measure(PowerDisplay(3.4, 3.4, 3.4), exposure: 0.9);
        steep.Problems.Should().Contain(p => p.Contains("above 3.0", StringComparison.Ordinal));
        steep.HasResult.Should().BeFalse();
        steep.Status.Should().Be("unavailable");

        var flat = Measure(PowerDisplay(1.4, 1.4, 1.4));
        flat.Problems.Should().Contain(p => p.Contains("below 1.6", StringComparison.Ordinal));
        flat.HasResult.Should().BeFalse();
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(0.3)]
    [InlineData(-1)]
    public void A_photo_held_almost_level_is_not_mistaken_for_glare(double degrees)
    {
        // Hand-held, the lines are a fraction of a degree off the photo's grid: each half of a 1:15 patch then holds its
        // few lit rows in other photo pixels than the other half, which once read as one side being brighter.
        var result = Measure(PowerDisplay(2.2, 2.2, 2.2), degrees: degrees, noise: 0.001);

        result.Problems.Should().BeEmpty();
        result.EffectiveGamma.Should().BeApproximately(2.2, 0.05);
    }

    [Fact]
    public void An_unreadable_photo_or_another_card_gives_no_result()
    {
        var empty = SyntheticPhoto.Filled(800, 600, (_, _) => 0.2f);
        var none = PhotoTone.Analyze(CardReader.Read(empty, Card, TestContext.Current.CancellationToken), PhotoSuitability.Measurable);
        none.Status.Should().Be("unavailable");
        none.Problems.Should().NotBeEmpty();

        var other = PhotoCard.Create(1920, 1080, 7, [("white", PatchFill.Gray(255)), ("black", PatchFill.Gray(0))]);
        var photo = SyntheticPhoto.Take(other, SyntheticPhoto.Place(other, PhotoWidth, PhotoHeight, 0.8, 0), PhotoWidth, PhotoHeight);
        var wrong = PhotoTone.Analyze(CardReader.Read(photo, other, TestContext.Current.CancellationToken), PhotoSuitability.Measurable);
        wrong.Problems.Should().Equal("This is not a photo of the tone card.");

        var rejected = Measure(PowerDisplay(2.2, 2.2, 2.2), PhotoSuitability.Rejected);
        rejected.Status.Should().Be("unavailable");
    }
}
