using System.Runtime.ExceptionServices;

namespace SoftCal.App.Services;

/// <summary>What became of the corrections that were there before an installation that failed.</summary>
public enum EarlierCorrections
{
    /// <summary>There were none, or nothing had been changed yet on a screen that had one.</summary>
    None,

    /// <summary>All are there again.</summary>
    Kept,

    /// <summary>At least one could not be put back.</summary>
    Lost,
}

/// <summary>
/// Installs a correction on every screen, or on none. When one fails, each screen goes back to the correction it had
/// before (its own earlier match, or another calibration), and only a screen that had none ends up without one.
/// </summary>
/// <typeparam name="T">The record of an installed correction; equal records are the same installation.</typeparam>
/// <param name="current">What is installed on a screen now; null when nothing is.</param>
/// <param name="install">Installs the new correction on a screen; returns why it could not.</param>
/// <param name="restore">Installs the earlier correction again; false when that is not possible.</param>
/// <param name="remove">Takes a correction off a screen.</param>
/// <param name="expected">Exceptions that mean Windows refused, not a mistake in the program.</param>
public sealed class PairInstall<T>(
    Func<int, T?> current,
    Func<int, Task<string?>> install,
    Func<int, T, Task<bool>> restore,
    Func<int, T, Task> remove,
    Func<Exception, bool> expected)
    where T : class
{
    /// <summary>Why it failed (null when every screen has its new correction) and what the screens have instead.</summary>
    public async Task<(string? Failure, EarlierCorrections Earlier)> RunAsync(int screens)
    {
        T?[] before = [.. Enumerable.Range(0, screens).Select(current)];
        string? failure = null;
        var finished = false;
        try
        {
            for (var i = 0; i < screens && failure is null; i++)
            {
                failure = await install(i);
            }

            finished = failure is null;
        }
        catch (Exception ex) when (expected(ex))
        {
            failure = ex.Message;
        }
        finally
        {
            // Also on the way out of an unexpected exception: never one screen corrected and the other not.
            if (!finished && failure is null)
            {
                await PutBackAsync(before);
            }
        }

        return failure is null ? (null, EarlierCorrections.None) : (failure, await PutBackAsync(before));
    }

    private async Task<EarlierCorrections> PutBackAsync(T?[] before)
    {
        var lost = false;
        Exception? mistake = null;
        for (var i = 0; i < before.Length; i++)
        {
            var earlier = before[i];
            var installed = current(i);
            if (Equals(installed, earlier))
            {
                continue;
            }

            var screen = i;
            if (earlier is not null && await TryAsync(() => restore(screen, earlier)))
            {
                continue;
            }

            // Only the new correction is taken off: a record that changed is the earlier one, back but not without trouble.
            lost |= earlier is not null;
            if (installed is not null && installed.Equals(current(i)))
            {
                await TryAsync(async () =>
                {
                    await remove(screen, installed);
                    return true;
                });
            }
        }

        if (mistake is not null)
        {
            ExceptionDispatchInfo.Capture(mistake).Throw();
        }

        return lost ? EarlierCorrections.Lost : before.Any(b => b is not null) ? EarlierCorrections.Kept : EarlierCorrections.None;

        // Whatever goes wrong on one screen, the other is still put back; a mistake in the program is reported after that.
        async Task<bool> TryAsync(Func<Task<bool>> step)
        {
            try
            {
                return await step();
            }
            catch (Exception ex)
            {
                mistake ??= expected(ex) ? null : ex;
                return false;
            }
        }
    }
}
