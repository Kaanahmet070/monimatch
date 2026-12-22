using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using SoftCal.App.Localization;
using SoftCal.Imaging;
using SoftCal.PhotoLink;

namespace SoftCal.App.Services;

/// <summary>A screen, and whether the live picture shows it now.</summary>
public sealed record PairMatchScreen(string Name, bool Seen);

/// <summary>Where matching two screens stands, as the phone's page shows it. <see cref="Tone"/> is good, warn, bad or
/// empty; <see cref="Differences"/> is what each measurement saw, in words; <see cref="Progress"/> (0–1) is how far the
/// one going on in the live picture is.</summary>
public sealed record PairMatchState(bool Cards, bool Busy, bool Done, string Title, string Detail, string Tone, IReadOnlyList<string> Differences,
    double Progress, IReadOnlyList<PairMatchScreen> Screens);

/// <summary>
/// Matching two screens' colors with a phone, from its live picture or from photos that show both screens: the cards
/// change after each measurement, and the next one checks them. Ends by itself when the colors are close or no longer get closer. It only works the correction
/// out: the app shows the cards and, at the end, installs it.
/// </summary>
public sealed class PairMatchSession : IPhotoLinkHost, IDisposable
{
    /// <summary>More measurements than this would not bring the screens closer.</summary>
    public const int MaxSteps = 8;

    /// <summary>The long side of a 12 MP photo.</summary>
    private const int FullSide = 4096;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _gate = new();

    /// <summary>Held while a live frame is measured; taken before <see cref="_gate"/>.</summary>
    private readonly object _liveGate = new();
    private readonly PhotoCard[] _cards;
    private readonly string _folder;
    private readonly Channel<(string Path, IReadOnlyList<ScreenTint> Shown)> _queue = Channel.CreateUnbounded<(string, IReadOnlyList<ScreenTint>)>();
    private readonly CancellationTokenSource _stop = new();
    private readonly PairMatchRun _run = new(MaxSteps);
    private readonly LiveMatch _live;
    private readonly string[] _names;
    private readonly bool[] _seen = new bool[2];
    private double _progress;
    private bool _frameKept;
    private readonly PhotoLinkServer _server;
    private IReadOnlyList<ScreenTint> _shown = [ScreenTint.None, ScreenTint.None];
    private (string Title, string Detail, string Tone) _text = (Loc.T("Eq_Ready"), Loc.T("Eq_HowTo"), string.Empty);
    private bool _cardsShown;
    private bool _done;
    private int _waiting;

    /// <summary>Deletes the photos of the matches before this one; the log of what was measured stays. A photo another
    /// program has open is left for the next time.</summary>
    public static void Clear(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder).Where(f => Path.GetFileName(f) != "log.txt"))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only a leftover photo, in the app's own folder.
            }
        }
    }

    public PairMatchSession(IReadOnlyList<PhotoCard> cards, IPAddress address, string folder, int port = PhotoLinkServer.DefaultPort, IReadOnlyList<string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count != 2)
        {
            throw new ArgumentException("Two screens are matched at a time.", nameof(cards));
        }

        _cards = [.. cards];
        _live = new LiveMatch(_cards);
        _names = [.. names ?? ["1", "2"]];
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        Page = PhotoLinkSession.PageFrom("match.html");
        _server = new PhotoLinkServer(address, this, folder, port);
        _ = Task.Run(MeasureAllAsync);
    }

    /// <summary>Something changed; raised on a background thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The phone asks for the cards; raised on a background thread.</summary>
    public event EventHandler? CardsRequested;

    /// <summary>The measurements are done (see <see cref="Result"/>). Raised once, on a background thread; the app answers with
    /// <see cref="Finish"/>.</summary>
    public event EventHandler? Solved;

    public string Page { get; }

    public Uri Url => _server.Url;

    /// <summary>The page where the phone's browser allows the live camera.</summary>
    public Uri SecureUrl => _server.SecureUrl;

    public DateTime? LastSeen => _server.LastSeen;

    /// <summary>The corrections the cards must be shown through now.</summary>
    public IReadOnlyList<ScreenTint> Shown
    {
        get
        {
            lock (_gate)
            {
                return _shown;
            }
        }
    }

    /// <summary>The first measurement's difference, the best one's, and the corrections that one was taken with: seen by the
    /// camera, not only calculated. Null before any measurement counted.</summary>
    public (double First, double Best, IReadOnlyList<ScreenTint> Tints)? Result
    {
        get
        {
            lock (_gate)
            {
                return _run.Best is { } best ? (_run.Differences[0], best.Difference, best.Shown) : null;
            }
        }
    }

    public void SetCardsShown(bool shown)
    {
        lock (_gate)
        {
            _cardsShown = shown;
        }
    }

    /// <summary>The last word on the phone's page and the PC.</summary>
    public void Finish(string title, string detail, string tone)
    {
        lock (_gate)
        {
            _text = (title, detail, tone);
            _done = true;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public PairMatchState Snapshot()
    {
        lock (_gate)
        {
            return new PairMatchState(_cardsShown, !_done && (_waiting > 0 || _run.Over), _done, _text.Title, _text.Detail, _text.Tone,
                [.. _run.Differences.Select((d, i) => Loc.F("Eq_PhotoLine", i + 1, Percent(d)))], _progress,
                [.. _names.Select((n, i) => new PairMatchScreen(n, _seen[i]))]);
        }
    }

    string IPhotoLinkHost.State() => JsonSerializer.Serialize(Snapshot(), Json);

    void IPhotoLinkHost.ShowCards(bool show) => CardsRequested?.Invoke(this, EventArgs.Empty);

    void IPhotoLinkHost.Received(string path, string name)
    {
        lock (_gate)
        {
            if (_run.Over)
            {
                return;
            }

            _waiting++;
            _text = (Loc.T("Eq_Measuring"), string.Empty, string.Empty);
            _queue.Writer.TryWrite((path, _shown));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    string IPhotoLinkHost.Frame(byte[] jpeg, bool locked)
    {
        var over = false;
        lock (_liveGate)
        {
            IReadOnlyList<ScreenTint> tried;
            lock (_gate)
            {
                if (_run.Over || _done || _waiting > 0 || !_cardsShown)
                {
                    return ((IPhotoLinkHost)this).State();
                }

                tried = _run.Shown;
            }

            var arrived = DateTime.UtcNow;
            LiveSight sight;
            try
            {
                var import = PhotoImport.Load(jpeg, "frame.jpg", FullSide, _stop.Token);
                if (import.Image is null)
                {
                    return ((IPhotoLinkHost)this).State();
                }

                sight = _live.Look(import.Image, tried, arrived, locked, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return "{}";
            }

            if (sight.Step is not null || (sight.First && sight.Second && !_frameKept))
            {
                _frameKept = true;
                Log(Keep(jpeg), tried, sight.Step ?? new PairMatchStep(null, [], ["(first frame with both screens)"]));
            }

            lock (_gate)
            {
                (_seen[0], _seen[1], _progress) = (sight.First, sight.Second, sight.Progress);
                if (sight.Step is { Difference: { } difference } step)
                {
                    over = Count(difference, tried, step.Next, live: true);
                }
                else
                {
                    _text = LiveText(sight);
                }

                _shown = _live.Show(_run.Shown);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        if (over)
        {
            Solved?.Invoke(this, EventArgs.Empty);
        }

        return ((IPhotoLinkHost)this).State();
    }

    public void Dispose()
    {
        _server.Dispose();
        _stop.Cancel();
    }

    internal static string Percent(double share) => (share * 100).ToString(share < 0.1 ? "0.#" : "0", Loc.Culture);

    private async Task MeasureAllAsync()
    {
        try
        {
            await foreach (var (path, shown) in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                PairMatchStep step;
                try
                {
                    step = Measure(path, shown, PhotoImport.DefaultMaxSide);
                    if (step.Difference is null)
                    {
                        // A laptop far from the phone is small in the photo: look again at all its pixels.
                        step = Measure(path, shown, FullSide);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    step = new PairMatchStep(null, [], [ex.Message]);
                }

                Log(path, shown, step);
                Take(shown, step);
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
    }

    private PairMatchStep Measure(string path, IReadOnlyList<ScreenTint> shown, int side)
    {
        var import = PhotoImport.Load(path, side, _stop.Token);
        return import.Image is null
            ? new PairMatchStep(null, [], [.. import.Inspection.Reasons.TakeLast(1)])
            : PairMatch.Solve(import.Image, _cards, shown, _stop.Token);
    }

    private void Take(IReadOnlyList<ScreenTint> shown, PairMatchStep step)
    {
        var over = false;
        lock (_liveGate)
        {
            lock (_gate)
            {
                _waiting--;
                if (_run.Over)
                {
                    return; // A photo sent along with the one that ended it.
                }

                if (step.Difference is not { } difference)
                {
                    _text = (Loc.T("Eq_Unusable"), string.Join(" ", step.Problems.Select(Loc.FromEnglish)), "warn");
                }
                else
                {
                    over = Count(difference, shown, step.Next, live: false);
                    _live.Restart(DateTime.UtcNow);
                    _shown = _run.Shown;
                }
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        if (over)
        {
            Solved?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Takes a measurement in; true when it was the last one.</summary>
    private bool Count(double difference, IReadOnlyList<ScreenTint> shown, IReadOnlyList<ScreenTint> next, bool live)
    {
        _run.Take(difference, shown, next);
        _text = _run.Over ? (Loc.T("Eq_Applying"), string.Empty, string.Empty)
            : live ? (Loc.F("Eq_LiveFixing", Percent(difference)), string.Empty, string.Empty)
            : (Loc.F("Eq_Again", Percent(difference)), Loc.T("Eq_AgainText"), "warn");
        return _run.Over;
    }

    private (string Title, string Detail, string Tone) LiveText(LiveSight sight)
    {
        var seen = _names[sight.Second ? 1 : 0];
        return sight.Hint switch
        {
            LiveHint.Point => (Loc.T("Eq_LivePoint"), Loc.T("Eq_LivePointText"), string.Empty),
            LiveHint.ShowBoth => (Loc.T("Eq_LiveBoth"), Loc.T("Eq_LiveBothText"), "warn"),
            LiveHint.GoToOther => (Loc.F("Eq_LiveOther", seen), Loc.T("Eq_LiveOtherText"), "good"),
            LiveHint.Testing => (Loc.T("Eq_LiveStay"), Loc.T("Eq_LiveStayText"), string.Empty),
            LiveHint.Light => (Loc.T("Eq_LiveLight"), Loc.T("Eq_LiveLightText"), "warn"),
            LiveHint.Settling => (_text.Title, _text.Detail, _text.Tone),
            _ => (Loc.T("Eq_Measuring"), Loc.T("Eq_LiveHold"), string.Empty),
        };
    }

    /// <summary>Keeps a frame beside the photos, to find out later why a match went wrong.</summary>
    private string Keep(byte[] jpeg)
    {
        var path = Path.Combine(_folder, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-live.jpg"));
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllBytes(path, jpeg);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a record; matching goes on without it.
        }

        return path;
    }

    /// <summary>A line per measurement beside the photos, to find out later why a match went wrong.</summary>
    private void Log(string path, IReadOnlyList<ScreenTint> shown, PairMatchStep step)
    {
        static string Numbers(SoftCal.Core.Color.Vec3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0.000} {v.Y:0.000} {v.Z:0.000}");
        var tints = string.Join(" | ", shown.Select(s => $"gain {Numbers(s.Gain)} power {Numbers(s.Power)}"));
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {Path.GetFileName(path)} difference {step.Difference:0.0000} shown [{tints}] {string.Join(" ", step.Problems)}");
        try
        {
            File.AppendAllText(Path.Combine(_folder, "log.txt"), line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a record; matching goes on without it.
        }
    }
}
