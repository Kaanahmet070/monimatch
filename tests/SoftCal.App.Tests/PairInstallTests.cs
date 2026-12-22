using System.IO;
using AwesomeAssertions;
using SoftCal.App.Services;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>Two make-believe screens: nothing is installed on a real one.</summary>
public sealed class PairInstallTests
{
    private readonly string?[] _screens = [null, null];
    private bool _restoreWorks = true;
    private Exception? _restoreError;

    [Fact]
    public async Task Both_screens_get_the_new_correction()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");

        (await RunAsync(_ => null)).Should().Be((null, EarlierCorrections.None));
        _screens.Should().Equal("new 0", "new 1");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_failed_match_leaves_the_earlier_one_on_both_screens(int failing)
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");

        (await RunAsync(i => i == failing ? "refused" : null)).Should().Be(("refused", EarlierCorrections.Kept));
        _screens.Should().Equal("old 0", "old 1");
    }

    [Fact]
    public async Task A_failed_first_match_leaves_nothing_behind()
    {
        (await RunAsync(i => i == 1 ? "refused" : null)).Should().Be(("refused", EarlierCorrections.None));
        _screens.Should().Equal(null, null);
    }

    [Fact]
    public async Task A_screen_without_an_earlier_correction_ends_without_one()
    {
        _screens[1] = "old 1";

        (await RunAsync(i => i == 1 ? "refused" : null)).Should().Be(("refused", EarlierCorrections.Kept));
        _screens.Should().Equal(null, "old 1");
    }

    [Fact]
    public async Task Says_so_when_the_earlier_one_cannot_be_put_back()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");
        _restoreWorks = false;

        (await RunAsync(i => i == 1 ? "refused" : null)).Should().Be(("refused", EarlierCorrections.Lost));
        _screens.Should().Equal([null, null], "a new correction on one screen only would be worse than none");
    }

    [Fact]
    public async Task An_error_while_putting_back_still_takes_the_new_correction_off()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");
        _restoreError = new IOException("gone");

        (await RunAsync(i => i == 1 ? "refused" : null)).Should().Be(("refused", EarlierCorrections.Lost));
        _screens.Should().Equal(null, null);
    }

    [Fact]
    public async Task A_mistake_while_putting_back_one_screen_does_not_leave_the_other_with_the_new_correction()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");
        _restoreError = new NotSupportedException();

        var run = () => RunAsync(i => i == 1 ? "refused" : null);

        await run.Should().ThrowAsync<NotSupportedException>();
        _screens.Should().Equal(null, null);
    }

    [Fact]
    public async Task An_error_from_Windows_is_a_failure_like_any_other()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");

        (await RunAsync(i => i == 1 ? throw new IOException("disk") : null)).Should().Be(("disk", EarlierCorrections.Kept));
        _screens.Should().Equal("old 0", "old 1");
    }

    [Fact]
    public async Task A_mistake_in_the_program_is_not_hidden_but_the_screens_are_put_back()
    {
        (_screens[0], _screens[1]) = ("old 0", "old 1");

        var run = () => RunAsync(i => i == 1 ? throw new NotSupportedException() : null);

        await run.Should().ThrowAsync<NotSupportedException>();
        _screens.Should().Equal("old 0", "old 1");
    }

    /// <summary><paramref name="problem"/> is asked after the screen has changed, as a refused curve is found out.</summary>
    private Task<(string? Failure, EarlierCorrections Earlier)> RunAsync(Func<int, string?> problem) => new PairInstall<string>(
        i => _screens[i],
        i =>
        {
            _screens[i] = $"new {i}";
            return Task.FromResult(problem(i));
        },
        (i, earlier) =>
        {
            if (_restoreError is not null)
            {
                throw _restoreError;
            }

            if (_restoreWorks)
            {
                _screens[i] = earlier;
            }

            return Task.FromResult(_restoreWorks);
        },
        (i, _) =>
        {
            _screens[i] = null;
            return Task.CompletedTask;
        },
        ex => ex is IOException).RunAsync(2);
}
