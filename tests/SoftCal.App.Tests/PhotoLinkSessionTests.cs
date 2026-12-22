using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using AwesomeAssertions;
using SoftCal.App.Localization;
using SoftCal.App.Services;
using SoftCal.Imaging;
using SoftCal.Imaging.Tests;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>Two screens measured through the phone's page, from upload to comparison: synthetic photos, loopback only.</summary>
public sealed class PhotoLinkSessionTests : IDisposable
{
    private const int W = 1600;
    private const int H = 1200;

    private static readonly PhotoLinkScreen Samsung = new("Samsung", ToneCard.Create(1920, 1080, 1));
    private static readonly PhotoLinkScreen Laptop = new("Laptop", ToneCard.Create(1920, 1080, 2));

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "softcal-session-" + Guid.NewGuid().ToString("N"));
    private readonly PhotoLinkSession _session;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false });

    public PhotoLinkSessionTests() => _session = new PhotoLinkSession([Samsung, Laptop], IPAddress.Loopback, _folder, port: 0);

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
    public async Task Photos_of_two_screens_in_any_order_are_measured_sorted_and_compared()
    {
        _session.KeepPhotos = false;
        foreach (var (screen, gamma, degrees) in new[] { (Laptop, 1.9, 2.0), (Samsung, 2.2, 1.0), (Laptop, 1.9, -2.0), (Samsung, 2.2, -1.0) })
        {
            await Send("IMG.DNG", Raw(screen.Card, gamma, degrees));
        }

        var state = await Finished(4);

        state.Photos.Should().OnlyContain(p => p.Tone == "good", string.Join(" | ", state.Photos.SelectMany(p => p.Messages.Prepend(p.Text))));
        state.Photos.Count(p => p.Text.StartsWith("Samsung", StringComparison.Ordinal)).Should().Be(2);
        double.Parse(state.Screens[0].Gamma, System.Globalization.CultureInfo.InvariantCulture).Should().BeApproximately(2.2, 0.05);
        double.Parse(state.Screens[1].Gamma, System.Globalization.CultureInfo.InvariantCulture).Should().BeApproximately(1.9, 0.05);
        state.Screens[0].Position.Should().BeInRange(40, 60);
        state.Screens[1].Notes.Should().Contain(Loc.T("Pl_TooLight"));
        state.Compare.Should().StartWith(Loc.F("Pl_Different", "Laptop", "Samsung", "0.")[..^3], "the lighter screen is named first");
        Directory.GetFiles(_folder).Should().BeEmpty("the photos were not to be kept");
    }

    [Fact]
    public async Task A_file_that_is_no_photo_or_shows_no_card_is_refused_with_a_reason_and_the_next_one_still_works()
    {
        await Send("notes.txt", [1, 2, 3, 4]);
        await Send("wall.DNG", Dng(SyntheticPhoto.Filled(W, H, (_, _) => 0.2f)));
        await Send("IMG.DNG", Raw(Samsung.Card, 2.2, 1));

        var state = await Finished(3);

        state.Photos.Select(p => p.Tone).Should().Equal("good", "bad", "bad");
        state.Photos.Skip(1).Should().OnlyContain(p => p.Messages.Count > 0);
        state.Compare.Should().BeEmpty();
        Directory.GetFiles(_folder).Should().HaveCount(3, "photos are kept unless told otherwise");
    }

    [Fact]
    public async Task The_page_is_filled_in_and_the_phone_can_open_the_cards()
    {
        var asked = new List<bool>();
        _session.CardsRequested += (_, show) => asked.Add(show);
        var page = await _http.GetStringAsync(_session.Url, Cancel);
        (await _http.PostAsync(new Uri(_session.Url, "cards?show=1"), null, Cancel)).Dispose();
        _session.SetCardsShown(true);

        page.Should().NotContain("{{").And.NotContain("[Pl_").And.Contain(WebUtility.HtmlEncode(Loc.T("Pl_Show")));
        asked.Should().Equal(true);
        using var state = JsonDocument.Parse(await _http.GetStringAsync(new Uri(_session.Url, "state"), Cancel));
        state.RootElement.GetProperty("cards").GetBoolean().Should().BeTrue();
        state.RootElement.GetProperty("screens")[1].GetProperty("name").GetString().Should().Be("Laptop");
    }

    private static byte[] Raw(PhotoCard card, double gamma, double degrees) => Dng(SyntheticPhoto.Take(
        card, SyntheticPhoto.Place(card, W, H, 0.8, degrees, 0.03), W, H, (code, _) => Math.Pow(code / 255.0, gamma), noise: 0.001));

    private static byte[] Dng(PhotoImage photo) => PixelFixtures.Dng(
        PixelFixtures.Samples(W, H, 3, (x, y, c) => (int)Math.Round(65535 * Math.Clamp(c switch { 0 => photo[x, y].R, 1 => photo[x, y].G, _ => photo[x, y].B }, 0, 1))),
        W, H, 3, 34892, rowsPerStrip: 64);

    private async Task Send(string name, byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        using var answer = await _http.PostAsync(new Uri(_session.Url, "photo?name=" + name), content, Cancel);
        answer.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<PhotoLinkState> Finished(int count)
    {
        for (var i = 0; i < 600 && (_session.Busy || _session.Snapshot().Photos.Count < count); i++)
        {
            await Task.Delay(100, Cancel);
        }

        _session.Busy.Should().BeFalse();
        await Task.Delay(100, Cancel);
        return _session.Snapshot();
    }
}
