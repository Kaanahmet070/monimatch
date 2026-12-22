using System.IO;
using System.Net;
using System.Net.Http;
using AwesomeAssertions;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.Imaging;
using SoftCal.Imaging.Tests;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>Matching two screens through the phone's page: synthetic JPEGs over loopback; nothing is installed.</summary>
public sealed class PairMatchSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "softcal-pair-" + Guid.NewGuid().ToString("N"));
    private readonly PairMatchSession _session;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false });

    public PairMatchSessionTests() => _session = new PairMatchSession(SyntheticPair.Cards, IPAddress.Loopback, _folder, port: 0);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _http.Dispose();
        _session.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Photos_from_the_phone_lead_to_a_correction_that_was_itself_photographed()
    {
        var solved = 0;
        _session.Solved += (_, _) => Interlocked.Increment(ref solved);
        for (var i = 0; i < PairMatchSession.MaxSteps && solved == 0; i++)
        {
            await Send(SyntheticPair.Jpeg(SyntheticPair.Shoot(_session.Shown, 10 * i)));
        }

        solved.Should().Be(1);
        var (first, best, tints) = _session.Result!.Value;
        var story = string.Join(" | ", _session.Snapshot().Differences);
        first.Should().BeGreaterThan(0.3, story);
        best.Should().BeLessThanOrEqualTo(PairMatch.Close, story);
        SyntheticPair.Truth(tints).Should().BeLessThan(0.08, story);
        _session.Snapshot().Busy.Should().BeTrue("the app still has to install it");

        _session.Finish("Bitti", "x", "good");
        var state = _session.Snapshot();
        (state.Done, state.Busy, state.Title).Should().Be((true, false, "Bitti"));
        File.ReadAllLines(Path.Combine(_folder, "log.txt")).Should().HaveCount(state.Differences.Count);
    }

    [Fact]
    public async Task The_live_picture_leads_to_a_correction_too()
    {
        var solved = 0;
        _session.Solved += (_, _) => Interlocked.Increment(ref solved);
        _session.SetCardsShown(true);
        var stop = DateTime.UtcNow.AddSeconds(90);
        for (var i = 0; solved == 0 && DateTime.UtcNow < stop; i++)
        {
            using var frame = new ByteArrayContent(SyntheticPair.Jpeg(SyntheticPair.Shoot(_session.Shown, i)));
            using var answer = await _http.PostAsync(new Uri(_session.Url, "frame"), frame, Cancel);
            (await answer.Content.ReadAsStringAsync(Cancel)).Should().Contain("\"screens\":[{\"name\":\"1\"");
        }

        solved.Should().Be(1);
        _session.Result!.Value.Best.Should().BeLessThanOrEqualTo(PairMatch.Close);
        SyntheticPair.Truth(_session.Result.Value.Tints).Should().BeLessThan(0.08);
        Directory.GetFiles(_folder, "*-live.jpg").Should().NotBeEmpty();
    }

    [Fact]
    public void Photos_of_earlier_matches_are_deleted_and_the_measured_numbers_stay()
    {
        PairMatchSession.Clear(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "old.jpg"), "x");
        File.WriteAllText(Path.Combine(_folder, "log.txt"), "x");

        PairMatchSession.Clear(_folder);

        Directory.GetFiles(_folder).Select(Path.GetFileName).Should().Equal("log.txt");
    }

    [Fact]
    public async Task A_photo_without_both_screens_is_refused_with_a_reason_and_changes_nothing()
    {
        await Send(SyntheticPair.Jpeg(SyntheticPair.Shoot(_session.Shown, 1, both: false)));
        var state = _session.Snapshot();

        (state.Tone, state.Title).Should().Be(("warn", Loc.T("Eq_Unusable")));
        state.Detail.Should().Be(Loc.T("En_Pm2"));
        _session.Result.Should().BeNull();
        _session.Shown.Should().OnlyContain(t => t == ScreenTint.None);
    }

    [Fact]
    public async Task The_page_is_filled_in_and_asks_for_the_cards()
    {
        var asked = 0;
        _session.CardsRequested += (_, _) => asked++;
        var page = await _http.GetStringAsync(_session.Url, Cancel);
        (await _http.PostAsync(new Uri(_session.Url, "cards?show=1"), null, Cancel)).Dispose();

        page.Should().NotContain("{{").And.NotContain("[Eq_").And.Contain(WebUtility.HtmlEncode(Loc.T("Eq_Shoot")));
        asked.Should().Be(1);
    }

    private async Task Send(byte[] jpeg)
    {
        using var content = new ByteArrayContent(jpeg);
        using var answer = await _http.PostAsync(new Uri(_session.Url, "photo?name=image.jpg"), content, Cancel);
        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 600 && _session.Snapshot() is { Busy: true } state && state.Title != Loc.T("Eq_Applying"); i++)
        {
            await Task.Delay(50, Cancel);
        }

        await Task.Delay(200, Cancel);
    }
}
