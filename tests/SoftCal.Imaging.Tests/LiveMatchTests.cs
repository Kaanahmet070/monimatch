using AwesomeAssertions;
using Xunit;

namespace SoftCal.Imaging.Tests;

/// <summary>Two different synthetic screens in a phone's live picture (simulated).</summary>
public sealed class LiveMatchTests
{
    private readonly LiveMatch _live = new(SyntheticPair.Cards);
    private readonly PairMatchRun _run = new(8);
    private DateTime _now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private int _seed;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void Both_screens_in_view_come_to_the_same_color()
    {
        for (var i = 0; i < 80 && !_run.Over; i++)
        {
            Look(null, locked: false, adjusts: false);
        }

        Matched();
    }

    [Fact]
    public void One_screen_after_the_other_works_while_the_camera_keeps_its_white_balance()
    {
        var hints = new List<LiveHint>();
        var screen = 0;
        for (var i = 0; i < 150 && !_run.Over; i++)
        {
            hints.Add(Look(screen, locked: true, adjusts: false).Hint);
            screen = hints[^1] == LiveHint.GoToOther ? 1 - screen : screen;
        }

        hints.Should().Contain(LiveHint.Testing).And.NotContain(LiveHint.ShowBoth);
        Matched();
    }

    [Fact]
    public void A_camera_that_only_says_it_keeps_its_white_balance_is_found_out()
    {
        var hints = Enumerable.Range(0, 25).Select(i => Look(0, locked: true, adjusts: true).Hint).ToList();

        hints.Should().Contain(LiveHint.Testing);
        hints[^1].Should().Be(LiveHint.ShowBoth);
        Look(1, locked: true, adjusts: true).Hint.Should().Be(LiveHint.ShowBoth);
        _run.Differences.Should().BeEmpty();
        _live.Show(_run.Shown).Should().OnlyContain(t => t == ScreenTint.None);
    }

    [Fact]
    public void One_screen_is_not_enough_when_the_white_balance_is_free_and_none_is_said_so()
    {
        Look(0, locked: false, adjusts: false).Should().Match<LiveSight>(s => s.Hint == LiveHint.ShowBoth && s.First && !s.Second);
        _live.Look(SyntheticPhoto.Filled(SyntheticPair.W, SyntheticPair.H, (_, _) => 0.2f), _run.Shown, _now, false, Cancel).Hint.Should().Be(LiveHint.Point);
    }

    private LiveSight Look(int? only, bool locked, bool adjusts)
    {
        _now += TimeSpan.FromSeconds(0.5);
        var tried = _run.Shown;
        var sight = _live.Look(SyntheticPair.Shoot(_live.Show(tried), _seed++, only: only, adjusts: adjusts), tried, _now, locked, Cancel);
        if (sight.Step is { Difference: { } difference } step)
        {
            _run.Take(difference, tried, step.Next);
        }

        return sight;
    }

    private void Matched()
    {
        var story = string.Join(" ", _run.Differences.Select(d => d.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)));
        _run.Over.Should().BeTrue(story);
        _run.Differences[0].Should().BeGreaterThan(0.3, story);
        _run.Best!.Value.Difference.Should().BeLessThanOrEqualTo(PairMatch.Close, story);
        SyntheticPair.Truth(_run.Best.Value.Shown).Should().BeLessThan(0.08, story);
    }
}
