using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace SoftCal.PhotoLink.Tests;

/// <summary>The server on this PC's own loopback address: nothing is opened to the network.</summary>
public sealed class PhotoLinkServerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "softcal-link-" + Guid.NewGuid().ToString("N"));
    private readonly Host _host = new();
    private readonly PhotoLinkServer _server;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false });

    public PhotoLinkServerTests() => _server = new PhotoLinkServer(IPAddress.Loopback, _host, _folder, port: 0);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task It_serves_the_page_and_the_state_and_passes_on_the_cards()
    {
        _server.LastSeen.Should().BeNull();
        using var page = await _http.GetAsync(_server.Url, Cancel);

        (await page.Content.ReadAsStringAsync(Cancel)).Should().Be(_host.Page);
        page.Content.Headers.ContentType!.ToString().Should().Be("text/html; charset=utf-8");
        page.Headers.CacheControl!.NoStore.Should().BeTrue();
        page.Headers.GetValues("Content-Security-Policy").Single().Should().StartWith("default-src 'none'");
        (await _http.GetStringAsync(new Uri(_server.Url, "state"), Cancel)).Should().Be("{\"ı\":1}");
        _server.LastSeen.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(10));

        (await _http.PostAsync(new Uri(_server.Url, "cards?show=1"), null, Cancel)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _http.PostAsync(new Uri(_server.Url, "cards?show=0"), null, Cancel)).StatusCode.Should().Be(HttpStatusCode.OK);
        _host.Cards.Should().Equal(true, false);
    }

    [Fact]
    public async Task A_photo_arrives_byte_for_byte_under_a_name_of_ours()
    {
        var bytes = new byte[3_000_000];
        new Random(5).NextBytes(bytes);

        using var answer = await PostPhoto("..\\..\\evil/IMG_4710.DNG", new ByteArrayContent(bytes));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        var (path, name) = _host.Photos.Should().ContainSingle().Subject;
        name.Should().Be("IMG_4710.DNG");
        Path.GetDirectoryName(path).Should().Be(_folder);
        Path.GetFileName(path).Should().MatchRegex(@"^\d{8}-\d{6}-001\.dng$");
        (await File.ReadAllBytesAsync(path, Cancel)).Should().Equal(bytes);
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public async Task An_unknown_file_kind_never_keeps_its_extension()
    {
        (await PostPhoto("run.exe", new ByteArrayContent([1, 2, 3]))).Dispose();

        _host.Photos.Single().Path.Should().EndWith(".bin");
    }

    [Fact]
    public async Task Without_the_secret_or_under_another_name_it_shows_nothing()
    {
        var root = _server.Url.GetLeftPart(UriPartial.Authority);
        foreach (var path in new[] { "/", "/state", "/00000000000000000000000000000000/", _server.Url.AbsolutePath.TrimEnd('/'), _server.Url.AbsolutePath + "../x" })
        {
            (await _http.GetAsync(new Uri(root + path), Cancel)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
        }

        // Another web page that points its own host name at this address (DNS rebinding) sends that name.
        using var request = new HttpRequestMessage(HttpMethod.Get, _server.Url);
        request.Headers.Host = "evil.example:48620";
        (await _http.SendAsync(request, Cancel)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        _server.LastSeen.Should().BeNull();
    }

    [Fact]
    public async Task Too_large_or_unmeasured_uploads_are_refused_before_they_are_read()
    {
        (await Raw($"POST {_server.Url.AbsolutePath}photo?name=a.dng HTTP/1.1\r\nHost: {_server.Url.Authority}\r\nContent-Length: {PhotoLinkServer.MaxPhotoBytes + 1}\r\n\r\n"))
            .Should().StartWith("HTTP/1.1 413 ");
        (await Raw($"POST {_server.Url.AbsolutePath}photo HTTP/1.1\r\nHost: {_server.Url.Authority}\r\nTransfer-Encoding: chunked\r\n\r\n"))
            .Should().StartWith("HTTP/1.1 411 ");
        (await Raw("nonsense\r\n\r\n")).Should().StartWith("HTTP/1.1 400 ");
        (await Raw(new string('x', 20_000))).Should().NotContain("200");
        _host.Photos.Should().BeEmpty();
    }

    [Fact]
    public async Task A_photo_cut_short_leaves_nothing_behind_and_the_next_one_works()
    {
        _server.Silence = TimeSpan.FromMilliseconds(400);
        var head = $"POST {_server.Url.AbsolutePath}photo?name=a.dng HTTP/1.1\r\nHost: {_server.Url.Authority}\r\nContent-Length: 1000\r\n\r\nshort";

        (await Raw(head)).Should().StartWith("HTTP/1.1 500 ");

        _host.Photos.Should().BeEmpty();
        Directory.GetFiles(_folder).Should().BeEmpty();
        (await PostPhoto("b.jpg", new ByteArrayContent([1, 2]))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_same_port_speaks_https_for_the_live_camera_with_a_certificate_for_its_address()
    {
        var subject = string.Empty;
        using var secure = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new() { RemoteCertificateValidationCallback = (_, certificate, _, _) => (subject = certificate!.Subject).Length > 0 },
        });

        (await secure.GetStringAsync(_server.SecureUrl, Cancel)).Should().Be(_host.Page);
        subject.Should().Be("CN=Soft Color Calibrator");
        var frame = new byte[400_000];
        new Random(3).NextBytes(frame);
        (await secure.PostAsync(new Uri(_server.SecureUrl, "frame?locked=1"), new ByteArrayContent(frame), Cancel)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _http.PostAsync(new Uri(_server.Url, "frame"), new ByteArrayContent([1]), Cancel)).StatusCode.Should().Be(HttpStatusCode.OK);

        _host.Frames.Select(f => f.Locked).Should().Equal(true, false);
        _host.Frames[0].Jpeg.Should().Equal(frame);
        Directory.Exists(_folder).Should().BeFalse("frames stay in memory");
        (await secure.GetAsync(new Uri(_server.SecureUrl.GetLeftPart(UriPartial.Authority) + "/"), Cancel)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Without the warning accepted, nothing is served.
        await FluentActions.Awaiting(() => _http.GetAsync(_server.SecureUrl, Cancel)).Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task Once_stopped_it_no_longer_answers()
    {
        _server.Dispose();

        await FluentActions.Awaiting(() => _http.GetAsync(_server.Url, Cancel)).Should().ThrowAsync<HttpRequestException>();
    }

    [Theory]
    [InlineData("8.8.8.8", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("192.168.1.72", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.8.2", false)]
    public void Only_private_addresses_are_served(string address, bool allowed)
    {
        LocalNetwork.IsPrivate(IPAddress.Parse(address)).Should().Be(allowed);
        if (!allowed)
        {
            FluentActions.Invoking(() => new PhotoLinkServer(IPAddress.Parse(address), _host, _folder)).Should().Throw<ArgumentException>();
        }
    }

    private async Task<HttpResponseMessage> PostPhoto(string name, HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await _http.PostAsync(new Uri(_server.Url, "photo?name=" + Uri.EscapeDataString(name)), content, Cancel);
    }

    private async Task<string> Raw(string text)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Url.Port, Cancel);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), Cancel);
        var answer = new StringBuilder();
        var buffer = new byte[4096];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, Cancel)) > 0)
            {
                answer.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
        catch (IOException)
        {
            // Closed with unread bytes: whatever was answered before counts.
        }

        return answer.ToString();
    }

    private sealed class Host : IPhotoLinkHost
    {
        public string Page => "<!DOCTYPE html><p>Işık, gölge, ğ</p>";

        public List<bool> Cards { get; } = [];

        public List<(string Path, string Name)> Photos { get; } = [];

        public List<(byte[] Jpeg, bool Locked)> Frames { get; } = [];

        public string State() => "{\"ı\":1}";

        public void ShowCards(bool show) => Cards.Add(show);

        public void Received(string path, string name) => Photos.Add((path, name));

        public string Frame(byte[] jpeg, bool locked)
        {
            Frames.Add((jpeg, locked));
            return State();
        }
    }
}
