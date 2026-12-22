using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using SoftCal.App.Localization;
using SoftCal.Imaging;
using SoftCal.PhotoLink;

namespace SoftCal.App.Services;

/// <summary>A screen whose tone card the phone photographs.</summary>
public sealed record PhotoLinkScreen(string Name, PhotoCard Card);

/// <summary>A photo as shown on the phone and the PC; <see cref="Tone"/> is good, warn, bad or empty (still waiting).</summary>
public sealed record PhotoLinkItem(string Name, string Text, string Tone, IReadOnlyList<string> Messages);

/// <summary>A screen's result so far; <see cref="Gamma"/> is empty without one, <see cref="Position"/> is its place on the
/// page's scale (0–100, 2.2 in the middle).</summary>
public sealed record PhotoLinkScreenResult(string Name, string Gamma, double Position, IReadOnlyList<string> Notes);

public sealed record PhotoLinkState(bool Cards, IReadOnlyList<PhotoLinkItem> Photos, IReadOnlyList<PhotoLinkScreenResult> Screens, string Compare);

/// <summary>
/// Measuring through a phone's browser: serves the page, takes the photos as they come and measures them one after
/// another, telling by the card which screen each shows. Changes nothing on the monitors or in Windows.
/// </summary>
public sealed class PhotoLinkSession : IPhotoLinkHost, IDisposable
{
    private const double UsualGamma = 2.2;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _gate = new();
    private readonly IReadOnlyList<PhotoLinkScreen> _screens;
    private readonly PhotoCard[] _cards;
    private readonly List<PhotoLinkItem> _photos = [];
    private readonly List<PhotoToneResult>[] _results;
    private readonly Channel<(int Index, string Path)> _queue = Channel.CreateUnbounded<(int, string)>();
    private readonly CancellationTokenSource _stop = new();
    private readonly PhotoLinkServer _server;
    private bool _cardsShown;

    public PhotoLinkSession(IReadOnlyList<PhotoLinkScreen> screens, IPAddress address, string folder, int port = PhotoLinkServer.DefaultPort)
    {
        _screens = screens ?? throw new ArgumentNullException(nameof(screens));
        ArgumentOutOfRangeException.ThrowIfZero(screens.Count, nameof(screens));
        _cards = [.. screens.Select(s => s.Card)];
        _results = [.. screens.Select(_ => new List<PhotoToneResult>())];
        Page = PageFrom("phone.html");
        _server = new PhotoLinkServer(address, this, folder, port);
        _ = Task.Run(MeasureAllAsync);
    }

    /// <summary>Something changed; raised on a background thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The phone asks to show (true) or hide the cards; raised on a background thread.</summary>
    public event EventHandler<bool>? CardsRequested;

    public string Page { get; }

    public Uri Url => _server.Url;

    public DateTime? LastSeen => _server.LastSeen;

    /// <summary>Whether a photo's file stays after it is measured.</summary>
    public bool KeepPhotos { get; set; } = true;

    /// <summary>Whether a photo is waiting or being measured.</summary>
    public bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _photos.Any(p => p.Tone.Length == 0);
            }
        }
    }

    /// <summary>What was measured so far, per screen.</summary>
    public IReadOnlyList<IReadOnlyList<PhotoToneResult>> Results
    {
        get
        {
            lock (_gate)
            {
                return [.. _results.Select(r => r.ToArray())];
            }
        }
    }

    /// <summary>Told by the app when the cards open or close (a key press on the PC closes them too).</summary>
    public void SetCardsShown(bool shown)
    {
        lock (_gate)
        {
            _cardsShown = shown;
        }
    }

    public PhotoLinkState Snapshot()
    {
        lock (_gate)
        {
            var summaries = _results.Select(PhotoToneSummary.Of).ToList();
            return new PhotoLinkState(_cardsShown, [.. _photos.AsEnumerable().Reverse()], [.. _screens.Select((s, i) => Describe(s.Name, summaries[i]))], Compare(summaries));
        }
    }

    string IPhotoLinkHost.State() => JsonSerializer.Serialize(Snapshot(), Json);

    void IPhotoLinkHost.ShowCards(bool show) => CardsRequested?.Invoke(this, show);

    void IPhotoLinkHost.Received(string path, string name)
    {
        lock (_gate)
        {
            _photos.Add(new PhotoLinkItem(name, Loc.T("Pl_Queued"), string.Empty, []));
            _queue.Writer.TryWrite((_photos.Count - 1, path));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _server.Dispose();
        _stop.Cancel();
    }

    /// <summary>A page for the phone, its texts filled in.</summary>
    internal static string PageFrom(string resource)
    {
        using var stream = typeof(PhotoLinkSession).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return System.Text.RegularExpressions.Regex.Replace(reader.ReadToEnd(), @"\{\{(\w+)\}\}",
            m => m.Groups[1].Value == "lang" ? Loc.Language : WebUtility.HtmlEncode(Loc.T(m.Groups[1].Value)));
    }

    private static string Number(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static PhotoLinkScreenResult Describe(string name, PhotoToneSummary? summary)
    {
        if (summary is null)
        {
            return new PhotoLinkScreenResult(name, string.Empty, 50, [Loc.T("Pl_None")]);
        }

        var measured = summary.Status == "measured_relative";
        var notes = new List<string>
        {
            Loc.F(measured ? "Pl_CountMeasured" : "Pl_CountEstimated", summary.Count),
            Loc.T(summary.Gamma < UsualGamma - PhotoToneSummary.Agreement ? "Pl_TooLight"
                : summary.Gamma > UsualGamma + PhotoToneSummary.Agreement ? "Pl_TooDark" : "Pl_OnTarget"),
        };
        if (summary.Steady is { } steady)
        {
            notes.Add(Loc.F(steady ? "Pl_Steady" : "Pl_Unsteady", Number(summary.Spread)));
        }

        // The scale runs from 1.8 to 2.6.
        var position = Math.Clamp((summary.Gamma - UsualGamma + 0.4) / 0.8, 0, 1) * 100;
        return new PhotoLinkScreenResult(name, (measured ? string.Empty : "≈ ") + Number(summary.Gamma), Math.Round(position, 1), notes);
    }

    /// <summary>The first two screens that have a result, in words.</summary>
    private string Compare(List<PhotoToneSummary?> summaries)
    {
        var both = summaries.Select((s, i) => (Summary: s, _screens[i].Name)).Where(s => s.Summary is not null).Take(2).ToList();
        if (both.Count < 2)
        {
            return string.Empty;
        }

        var (light, dark) = both[0].Summary!.Gamma <= both[1].Summary!.Gamma ? (both[0], both[1]) : (both[1], both[0]);
        var difference = dark.Summary!.Gamma - light.Summary!.Gamma;
        var text = difference <= PhotoToneSummary.Agreement
            ? Loc.F("Pl_Same", Number(difference))
            : Loc.F("Pl_Different", light.Name, dark.Name, Number(difference));
        return both.Any(s => s.Summary!.Status != "measured_relative") ? $"{text} {Loc.T("Pl_OnlyEstimate")}" : text;
    }

    private async Task MeasureAllAsync()
    {
        try
        {
            await foreach (var (index, path) in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                Update(index, Loc.T("Pl_Measuring"), string.Empty, []);
                try
                {
                    Measure(index, path);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Update(index, Loc.T("Pl_Unusable"), "bad", [Loc.F("Pl_Failed", ex.Message)]);
                }
                finally
                {
                    Discard(path);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended; photos not measured yet go the same way as the measured ones.
            while (_queue.Reader.TryRead(out var left))
            {
                Discard(left.Path);
            }
        }
    }

    private void Discard(string path)
    {
        if (KeepPhotos)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Stays in the folder the user was told about.
        }
    }

    private void Measure(int index, string path)
    {
        var import = PhotoImport.Load(path, cancel: _stop.Token);
        var screen = -1;
        PhotoToneResult? result = null;
        if (import.Image is not null)
        {
            (screen, result) = PhotoTone.MeasureAny(import.Image, _cards, import.Inspection.Suitability, _stop.Token);
        }

        if (screen < 0 || result is not { EffectiveGamma: { } gamma })
        {
            // A spoilt photo often spoils many patches alike: the first reasons are enough.
            var reasons = (result?.Problems.Count > 0 ? result.Problems : import.Inspection.Reasons).Distinct().Select(Loc.FromEnglishSentences).ToList();
            Update(index, Loc.T("Pl_Unusable"), "bad", reasons.Count <= 3 ? reasons : [.. reasons.Take(2), Loc.F("Pl_More", reasons.Count - 2)]);
            return;
        }

        var measured = result.Status == "measured_relative";
        lock (_gate)
        {
            _results[screen].Add(result);
        }

        List<string> messages = measured ? [] : [Loc.T("Pl_NotRaw")];
        if (result.Notes.Contains(PhotoTone.SideNote))
        {
            messages.Add(Loc.FromEnglish(PhotoTone.SideNote));
        }

        Update(index, Loc.F(measured ? "Pl_Measured" : "Pl_Estimated", _screens[screen].Name, Number(gamma)), measured ? "good" : "warn", messages);
    }

    private void Update(int index, string text, string tone, IReadOnlyList<string> messages)
    {
        lock (_gate)
        {
            _photos[index] = _photos[index] with { Text = text, Tone = tone, Messages = messages };
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
