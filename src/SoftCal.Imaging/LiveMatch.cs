using SoftCal.Core.Color;

namespace SoftCal.Imaging;

/// <summary>What the person holding the phone should do, or what is going on.</summary>
public enum LiveHint
{
    /// <summary>No screen is in view.</summary>
    Point,

    /// <summary>One screen is in view, but the camera changes its colors by itself: both must be in view at once.</summary>
    ShowBoth,

    /// <summary>One screen is read: the other is next.</summary>
    GoToOther,

    /// <summary>The camera's own color setting is being tried on the screen in view: stay on it.</summary>
    Testing,

    Measuring,

    /// <summary>The screens just changed; the next frames are left out.</summary>
    Settling,

    /// <summary>A screen is in view, but too bright or too dark to read.</summary>
    Light,
}

/// <summary>What one frame showed. <see cref="Progress"/> (0–1) is how much of the measurement is done; <see cref="Step"/>
/// is the measurement once it is.</summary>
public sealed record LiveSight(LiveHint Hint, bool First, bool Second, double Progress, PairMatchStep? Step = null);

/// <summary>
/// Compares two screens in a phone's live picture, several frames to a measurement (K18). With both screens in view their
/// grays are compared frame by frame, as in a photo. One after the other works only while the camera keeps its white
/// balance: left alone it makes each screen neutral, and two different screens look the same. The phone's word for it is
/// not taken: both cards are shown yellower for a moment, and a camera that lets that fade is adjusting itself.
/// </summary>
public sealed class LiveMatch
{
    /// <summary>Frames to a measurement.</summary>
    public const int Frames = 4;

    /// <summary>How much blue the test takes away (log light), and how much of that a steady camera must still see.</summary>
    private const double TestBlue = 0.5;
    private const double TestSeen = 0.6;

    /// <summary>From a change until the camera surely shows it.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);

    /// <summary>Long enough for an automatic white balance to follow the test.</summary>
    private static readonly TimeSpan TestSettle = TimeSpan.FromSeconds(3.5);

    private readonly IReadOnlyList<PhotoCard> _cards;
    private readonly List<(List<(double X, Vec3 Light)> A, List<(double X, Vec3 Light)> B)> _both = [];
    private readonly List<List<(double X, Vec3 Light)>>[] _alone = [[], []];
    private readonly List<List<(double X, Vec3 Light)>> _tested = [];
    private DateTime _quietUntil = DateTime.MinValue;
    private int? _testing;
    private bool? _steady;

    public LiveMatch(IReadOnlyList<PhotoCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count != 2)
        {
            throw new ArgumentException("Two screens are matched at a time.", nameof(cards));
        }

        _cards = cards;
    }

    /// <summary>The corrections to show now: the ones being tried, yellower during the test.</summary>
    public IReadOnlyList<ScreenTint> Show(IReadOnlyList<ScreenTint> tried)
    {
        ArgumentNullException.ThrowIfNull(tried);
        return _testing is null ? tried : [.. tried.Select(t => t with { Gain = new Vec3(t.Gain.X, t.Gain.Y, t.Gain.Z - TestBlue) })];
    }

    /// <summary>Starts a new measurement: the corrections being tried changed.</summary>
    public void Restart(DateTime now)
    {
        _both.Clear();
        _alone[0].Clear();
        _alone[1].Clear();
        _tested.Clear();
        _testing = null;
        _quietUntil = now + Settle;
    }

    /// <param name="locked">Whether the phone says that its white balance is held.</param>
    public LiveSight Look(PhotoImage frame, IReadOnlyList<ScreenTint> tried, DateTime now, bool locked, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(tried);
        if (!locked)
        {
            _steady = null; // Asked again when the phone next says so.
            _alone[0].Clear();
            _alone[1].Clear();
            StopTest(now);
        }

        if (now < _quietUntil)
        {
            return new LiveSight(_testing is null ? LiveHint.Settling : LiveHint.Testing, false, false, 0);
        }

        var readings = CardReader.ReadTogether(frame, _cards, cancel);
        bool first = readings[0] is not null, second = readings[1] is not null;
        LiveSight Sight(LiveHint hint, double progress = 0, PairMatchStep? step = null) => new(hint, first, second, progress, step);
        if (!first && !second)
        {
            return Sight(_testing is null ? LiveHint.Point : LiveHint.Testing);
        }

        var levels = readings.Select(r => r is null ? null : PairMatch.Levels(r, null).Levels).ToList();
        if (levels.Any(l => l is { Count: < PairMatch.MinPairs }))
        {
            return Sight(LiveHint.Light);
        }

        if (_testing is { } screen)
        {
            return Test(screen, levels[screen], now, Sight);
        }

        if (levels[0] is { } a && levels[1] is { } b)
        {
            _both.Add((a, b));
            return _both.Count < Frames
                ? Sight(LiveHint.Measuring, _both.Count / (double)Frames)
                : Done(Mean(_both.Select(f => f.A)), Mean(_both.Select(f => f.B)), tried, now, Sight);
        }

        if (!locked || _steady == false)
        {
            return Sight(LiveHint.ShowBoth);
        }

        var seen = first ? 0 : 1;
        if (_alone[seen].Count < Frames)
        {
            _alone[seen].Add(levels[seen]!);
            if (_alone[seen].Count < Frames)
            {
                return Sight(LiveHint.Measuring, (_alone[0].Count + _alone[1].Count) / (2.0 * Frames));
            }
        }

        if (_steady is null)
        {
            _testing = seen;
            _tested.Clear();
            _quietUntil = now + TestSettle;
            return Sight(LiveHint.Testing);
        }

        return _alone[1 - seen].Count < Frames ? Sight(LiveHint.GoToOther, 0.5) : Done(Mean(_alone[0]), Mean(_alone[1]), tried, now, Sight);
    }

    private LiveSight Test(int screen, List<(double X, Vec3 Light)>? levels, DateTime now, Func<LiveHint, double, PairMatchStep?, LiveSight> sight)
    {
        if (levels is not null)
        {
            _tested.Add(levels);
        }

        if (_tested.Count < Frames)
        {
            return sight(LiveHint.Testing, _tested.Count / (double)Frames, null);
        }

        // Blue against green, gray by gray, before and during the test.
        var during = Mean(_tested).ToDictionary(l => l.X, l => l.Light.Z - l.Light.Y);
        var change = Mean(_alone[screen]).Where(l => during.ContainsKey(l.X)).Select(l => l.Light.Z - l.Light.Y - during[l.X]).DefaultIfEmpty(0).Average();
        _steady = change > TestSeen * TestBlue;
        StopTest(now);
        return _steady.Value ? sight(LiveHint.GoToOther, 0.5, null) : sight(LiveHint.ShowBoth, 0, null);
    }

    private void StopTest(DateTime now)
    {
        if (_testing is not null)
        {
            _testing = null;
            _tested.Clear();
            _quietUntil = now + Settle;
        }
    }

    private LiveSight Done(List<(double X, Vec3 Light)> a, List<(double X, Vec3 Light)> b, IReadOnlyList<ScreenTint> tried, DateTime now, Func<LiveHint, double, PairMatchStep?, LiveSight> sight)
    {
        var step = PairMatch.Compare(a, b, tried);
        Restart(now);
        return step.Difference is null ? sight(LiveHint.Light, 0, null) : sight(LiveHint.Settling, 1, step);
    }

    /// <summary>The mean over frames of the grays that at least half of them could read.</summary>
    private static List<(double X, Vec3 Light)> Mean(IEnumerable<List<(double X, Vec3 Light)>> frames)
    {
        var all = frames.ToList();
        return [.. all.SelectMany(f => f).GroupBy(l => l.X).Where(g => 2 * g.Count() >= all.Count).OrderByDescending(g => g.Key)
            .Select(g => (g.Key, new Vec3(g.Average(l => l.Light.X), g.Average(l => l.Light.Y), g.Average(l => l.Light.Z))))];
    }
}

/// <summary>
/// The course of a match: the corrections being tried, and what each measurement of them said. Over when the colors are
/// close, after <see cref="MaxSteps"/>, or when a measurement is hardly better than the best before it.
/// </summary>
public sealed class PairMatchRun(int maxSteps)
{
    private readonly List<(double Difference, IReadOnlyList<ScreenTint> Shown)> _steps = [];

    public int MaxSteps { get; } = maxSteps;

    public IReadOnlyList<ScreenTint> Shown { get; private set; } = [ScreenTint.None, ScreenTint.None];

    public bool Over { get; private set; }

    public IReadOnlyList<double> Differences => [.. _steps.Select(s => s.Difference)];

    /// <summary>The measurement with the least difference: measured, not only calculated.</summary>
    public (double Difference, IReadOnlyList<ScreenTint> Shown)? Best => _steps.Count == 0 ? null : _steps.MinBy(s => s.Difference);

    /// <param name="shown">The corrections that were on the screens when it was measured.</param>
    public void Take(double difference, IReadOnlyList<ScreenTint> shown, IReadOnlyList<ScreenTint> next)
    {
        if (Over)
        {
            return;
        }

        var before = _steps.Count == 0 ? double.PositiveInfinity : _steps.Min(s => s.Difference);
        _steps.Add((difference, shown));
        Over = difference <= PairMatch.Close || _steps.Count >= MaxSteps || (_steps.Count >= 3 && difference > 0.8 * before);
        Shown = Over ? Best!.Value.Shown : next;
    }
}
