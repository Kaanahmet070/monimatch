using System.IO;
using System.Security;
using SoftCal.Core.Displays;
using SoftCal.Windows.Displays;
using SoftCal.Windows.Gamma;

namespace SoftCal.App.Services;

/// <summary>
/// What the uninstaller runs before the app's files go: every calibration installed on a connected display is taken
/// back, as Remove does, and the loader leaves the startup list. Without it a screen would keep a correction that
/// nothing on the PC could undo any more. A display that is not connected cannot be reached: its record stays in the
/// data folder, so that a later installation can still remove it.
/// </summary>
internal static class UninstallCleanup
{
    public const string Verb = "--remove-calibrations";

    /// <summary>Asks, changing nothing, whether <see cref="Verb"/> could reach every corrected screen.</summary>
    public const string CheckVerb = "--can-remove-calibrations";

    /// <summary>0 when every installed calibration is readable and its display is connected, else 1.</summary>
    public static int Check()
    {
        try
        {
            var records = CalibrationInstaller.All();
            var displays = DisplayEnumerator.List().Select(m => (Key(m), m.DeviceName)).ToList();
            return AllReachable(CalibrationInstaller.RecordCount, [.. records.Select(r => r.DisplayKey)], displays) ? 0 : 1;
        }
        catch (Exception ex) when (Expected(ex))
        {
            return 1;
        }
    }

    internal static bool AllReachable(int recordFiles, IReadOnlyList<string> readable, IReadOnlyList<(string? Key, string DeviceName)> displays) =>
        recordFiles == readable.Count && readable.All(key => Match(key, displays) is not null);

    /// <summary>0 when nothing is left behind; 1 when a display could not be put back (the log says which).</summary>
    public static int Run()
    {
        var log = new List<string>();
        var left = 0;
        try
        {
            AppSafety.RecoverDeadRuns();
            var monitors = DisplayEnumerator.List();
            foreach (var record in CalibrationInstaller.All())
            {
                if (Match(record.DisplayKey, monitors.Select(m => (Key(m), m.DeviceName))) is not { } index)
                {
                    log.Add($"{record.DisplayKey}: not connected, left as it is.");
                    continue;
                }

                try
                {
                    log.AddRange(CalibrationInstaller.RevertAsync(record, monitors[index], restoreLoader: false, CancellationToken.None).GetAwaiter().GetResult());

                    // Revert only logs a driver's refusal; here nobody reads the log, and the app that could try again goes.
                    if (!new GdiGammaRampDevice(monitors[index].DeviceName).Write(GammaRamp.Identity()))
                    {
                        left++;
                    }
                }
                catch (Exception ex) when (Expected(ex))
                {
                    log.Add($"{record.DisplayKey}: {ex.Message}");
                }
            }

            // Whatever still has a record was not taken back: not connected, refused, or a damaged record.
            left += CalibrationInstaller.RecordCount;
            log.Add($"Records left: {CalibrationInstaller.RecordCount}.");

            CalibrationLoaderProcess.RemoveFromStartup();
            if (!CalibrationLoaderProcess.Stop(TimeSpan.FromSeconds(10)))
            {
                log.Add("The loader did not stop.");
                left++;
            }
        }
        catch (Exception ex) when (Expected(ex))
        {
            log.Add(ex.ToString());
            left++;
        }

        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            File.WriteAllLines(Path.Combine(AppPaths.Logs, "uninstall.log"), log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cleanup is done; only its log is missing.
        }

        return left == 0 ? 0 : 1;
    }

    /// <summary>The connected display a record is for: by its EDID key, or by device name when it had none.</summary>
    internal static int? Match(string displayKey, IEnumerable<(string? Key, string DeviceName)> displays)
    {
        var i = 0;
        foreach (var (key, device) in displays)
        {
            if (key == displayKey || device == displayKey)
            {
                return i;
            }

            i++;
        }

        return null;
    }

    private static string? Key(DisplayMonitor monitor)
    {
        try
        {
            return monitor.Edid is { } bytes ? DisplayKey.FromEdid(Edid.Parse(bytes)).Value : null;
        }
        catch (EdidFormatException)
        {
            return null;
        }
    }

    private static bool Expected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException
            or System.Runtime.InteropServices.ExternalException or ArgumentException or NotSupportedException or NotImplementedException;
}
