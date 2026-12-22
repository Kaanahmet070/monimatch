using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

/// <summary>Two screens in one photo, as a phone processes it: its white balance and curve are unknown to the solver.</summary>
public sealed class PairMatchTests
{
    private static readonly PhotoCard[] Cards = [.. SyntheticPair.Cards];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void Three_photos_bring_two_different_screens_to_the_same_color_whatever_the_phone_does()
    {
        IReadOnlyList<ScreenTint> shown = [ScreenTint.None, ScreenTint.None];
        var seen = new List<double>();
        var truth = new List<double> { SyntheticPair.Truth(shown) };
        for (var i = 0; i < 3; i++)
        {
            var step = PairMatch.Solve(SyntheticPair.Shoot(shown, 10 * i), Cards, shown, Cancel);
            step.Problems.Should().BeEmpty();
            seen.Add(step.Difference!.Value);
            shown = step.Next;
            truth.Add(SyntheticPair.Truth(shown));
        }

        var story = $"seen {string.Join(" ", seen)}; true {string.Join(" ", truth)}";
        truth[0].Should().BeGreaterThan(0.5);
        seen[0].Should().BeGreaterThan(0.4);
        seen[2].Should().BeLessThan(PairMatch.Close, story);
        truth[^1].Should().BeLessThan(0.05, story);
        shown.Should().OnlyContain(s => s.Gain.Max == 0, "a correction only takes light away");
    }

    [Fact]
    public void Both_cards_are_read_from_one_photo_and_no_correction_changes_nothing()
    {
        var left = SyntheticPair.Shoot([ScreenTint.None, ScreenTint.None], 1);
        var readings = CardReader.ReadTogether(left, Cards, Cancel);

        readings.Select(r => r?.Id).Should().Equal(101, 102);
        ScreenTint.None.Curves().Red.Select((v, i) => Math.Abs(v - i)).Max().Should().BeLessThan(1e-9);
    }

    [Fact]
    public void A_photo_of_one_screen_or_of_none_or_too_bright_is_refused_with_a_reason()
    {
        IReadOnlyList<ScreenTint> none = [ScreenTint.None, ScreenTint.None];

        PairMatch.Solve(SyntheticPair.Shoot(none, 1, both: false), Cards, none, Cancel).Problems.Should().ContainSingle().Which.Should().StartWith("Only one screen");
        PairMatch.Solve(SyntheticPhoto.Filled(SyntheticPair.W, SyntheticPair.H, (_, _) => 0.2f), Cards, none, Cancel).Problems.Should().ContainSingle().Which.Should().StartWith("Neither screen");
        PairMatch.Solve(SyntheticPair.Shoot(none, 1, exposure: 8), Cards, none, Cancel).Problems.Should().ContainSingle().Which.Should().StartWith("The photo is too bright");
    }
}
