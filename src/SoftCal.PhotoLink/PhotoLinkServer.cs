using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SoftCal.PhotoLink;

/// <summary>What the phone's page shows and does; called on the server's threads.</summary>
public interface IPhotoLinkHost
{
    /// <summary>The page (HTML).</summary>
    string Page { get; }

    /// <summary>What happened so far (JSON), asked for about once a second.</summary>
    string State();

    /// <summary>The phone asks to show or hide the cards.</summary>
    void ShowCards(bool show);

    /// <summary>A photo arrived, whole, in this file; it is the host's now.</summary>
    void Received(string path, string name);

    /// <summary>A frame of the phone's live picture (JPEG); returns the state (JSON) it led to.</summary>
    /// <param name="locked">Whether the phone holds its white balance.</param>
    string Frame(byte[] jpeg, bool locked) => State();
}

/// <summary>
/// A small web server for one phone on the same network: it serves one page and takes photos. It listens on a single
/// private address, only while asked to, and answers only under a secret path (in the QR code) and to the exact address
/// it was given (so another web page cannot reach it under a name of its own). Photos are streamed to files and never
/// leave this PC. The same port also speaks HTTPS, because a phone's browser gives a page the live camera only there: with
/// a certificate made for this one run, installed nowhere, so the phone warns about it once.
/// </summary>
public sealed class PhotoLinkServer : IDisposable
{
    /// <summary>The largest photo taken (a 48-megapixel ProRAW is about 90 MB).</summary>
    public const long MaxPhotoBytes = 300L * 1024 * 1024;

    public const int DefaultPort = 48620;

    /// <summary>The largest frame of the live picture taken.</summary>
    public const int MaxFrameBytes = 8 * 1024 * 1024;

    /// <summary>The first byte of a TLS connection (a handshake record).</summary>
    private const byte Tls = 0x16;

    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxConnections = 16;

    private static readonly string[] Extensions = [".dng", ".jpg", ".jpeg", ".heic", ".heif", ".png", ".tif", ".tiff"];

    private readonly TcpListener _listener;
    private readonly Lazy<X509Certificate2> _certificate;
    private readonly IPhotoLinkHost _host;
    private readonly string _folder;
    private readonly byte[] _token;
    private readonly string _authority;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections);
    private int _received;
    private long _lastSeen;

    /// <summary>Starts listening. The port is <paramref name="port"/> when free, else any.</summary>
    public PhotoLinkServer(IPAddress address, IPhotoLinkHost host, string folder, int port = DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!LocalNetwork.IsPrivate(address) && !IPAddress.IsLoopback(address))
        {
            throw new ArgumentException("Only a private or loopback address can be served.", nameof(address));
        }

        _host = host ?? throw new ArgumentNullException(nameof(host));
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        _listener = Listen(address, port);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _token = Encoding.ASCII.GetBytes(token);
        _authority = string.Create(CultureInfo.InvariantCulture, $"{address}:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        Url = new Uri($"http://{_authority}/{token}/");
        SecureUrl = new Uri($"https://{_authority}/{token}/");
        _certificate = new Lazy<X509Certificate2>(() => Certificate(address));
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>The page's address, secret path included.</summary>
    public Uri Url { get; }

    /// <summary>The same page over HTTPS.</summary>
    public Uri SecureUrl { get; }

    /// <summary>When the phone last asked for something; null before the first time.</summary>
    public DateTime? LastSeen => Interlocked.Read(ref _lastSeen) is var ticks and not 0 ? new DateTime(ticks, DateTimeKind.Utc) : null;

    /// <summary>How long a connection may stay silent.</summary>
    internal TimeSpan Silence { get; set; } = TimeSpan.FromSeconds(30);

    public void Dispose()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
            _listener.Stop();
            if (_certificate.IsValueCreated)
            {
                _certificate.Value.Dispose();
            }
        }
    }

    /// <summary>A certificate for this address, signed by itself. It goes into no certificate store; Windows keeps its key
    /// with the user's keys until it is disposed (its TLS takes no key that is only in memory).</summary>
    private static X509Certificate2 Certificate(IPAddress address)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Soft Color Calibrator", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static TcpListener Listen(IPAddress address, int port)
    {
        foreach (var candidate in new[] { port, 0 }.Distinct())
        {
            var listener = new TcpListener(address, candidate) { ExclusiveAddressUse = true };
            try
            {
                listener.Start();
                return listener;
            }
            catch (SocketException) when (candidate != 0)
            {
                listener.Stop();
            }
        }

        throw new InvalidOperationException("No port could be opened.");
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            if (!_slots.Wait(0))
            {
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    {
                        await ServeAsync(client).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or AuthenticationException)
                {
                    // The phone went away, or the server stopped.
                }
                finally
                {
                    _slots.Release();
                }
            });
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        if (client.Client.RemoteEndPoint is not IPEndPoint { Address: var remote } || !(LocalNetwork.IsPrivate(remote) || IPAddress.IsLoopback(remote)))
        {
            return;
        }

        client.NoDelay = true;
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        silence.CancelAfter(Silence);
        var first = new byte[1];
        if (await client.Client.ReceiveAsync(first, SocketFlags.Peek, silence.Token).ConfigureAwait(false) == 0)
        {
            return;
        }

        if (first[0] != Tls)
        {
            await ServeAsync(client.GetStream(), silence).ConfigureAwait(false);
            return;
        }

        var secure = new SslStream(client.GetStream());
        await using (secure.ConfigureAwait(false))
        {
            await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate.Value }, silence.Token).ConfigureAwait(false);
            await ServeAsync(secure, silence).ConfigureAwait(false);
            await secure.ShutdownAsync().ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(Stream stream, CancellationTokenSource silence)
    {
        if (await RequestAsync(stream, silence.Token).ConfigureAwait(false) is not var (method, target, headers, rest))
        {
            await RespondAsync(stream, 400, "Bad Request", silence.Token).ConfigureAwait(false);
            return;
        }

        // /<secret>/<what>?<query>
        var parts = target.Split('?', 2);
        var path = parts[0].Split('/', 3);
        if (path.Length != 3 || path[0].Length != 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(path[1]), _token)
            || !headers.TryGetValue("Host", out var host) || host != _authority)
        {
            await RespondAsync(stream, 404, "Not Found", silence.Token).ConfigureAwait(false);
            return;
        }

        Interlocked.Exchange(ref _lastSeen, DateTime.UtcNow.Ticks);
        var query = parts.Length > 1 ? parts[1] : string.Empty;
        switch (method, path[2])
        {
            case ("GET", ""):
                await RespondAsync(stream, 200, "OK", silence.Token, _host.Page, "text/html; charset=utf-8").ConfigureAwait(false);
                break;
            case ("GET", "state"):
                await RespondAsync(stream, 200, "OK", silence.Token, _host.State(), "application/json").ConfigureAwait(false);
                break;
            case ("POST", "cards"):
                _host.ShowCards(query == "show=1");
                await RespondAsync(stream, 200, "OK", silence.Token, "{}", "application/json").ConfigureAwait(false);
                break;
            case ("POST", "photo"):
                await PhotoAsync(stream, headers, query, rest, silence).ConfigureAwait(false);
                break;
            case ("POST", "frame"):
                await FrameAsync(stream, headers, query, rest, silence).ConfigureAwait(false);
                break;
            default:
                await RespondAsync(stream, 404, "Not Found", silence.Token).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>Reads a request's line and headers; also whatever of the body came with them. Null when it is not HTTP.</summary>
    private static async Task<(string Method, string Target, Dictionary<string, string> Headers, byte[] Extra)?> RequestAsync(Stream stream, CancellationToken cancel)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        int end;
        while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
        {
            var read = length == buffer.Length ? 0 : await stream.ReadAsync(buffer.AsMemory(length), cancel).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            length += read;
        }

        var lines = Encoding.Latin1.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
            {
                return null;
            }
        }

        return (first[0], first[1], headers, buffer[(end + 4)..length]);
    }

    /// <summary>A frame of the live picture: kept in memory only.</summary>
    private async Task FrameAsync(Stream stream, Dictionary<string, string> headers, string query, byte[] rest, CancellationTokenSource silence)
    {
        if (headers.ContainsKey("Transfer-Encoding") || !headers.TryGetValue("Content-Length", out var lengthText)
            || !int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length == 0 || rest.Length > length)
        {
            await RespondAsync(stream, 411, "Length Required", silence.Token).ConfigureAwait(false);
            return;
        }

        if (length > MaxFrameBytes)
        {
            await RespondAsync(stream, 413, "Content Too Large", silence.Token).ConfigureAwait(false);
            return;
        }

        var frame = new byte[length];
        rest.CopyTo(frame, 0);
        await stream.ReadExactlyAsync(frame.AsMemory(rest.Length), silence.Token).ConfigureAwait(false);
        var state = _host.Frame(frame, query == "locked=1");
        silence.CancelAfter(Silence);
        await RespondAsync(stream, 200, "OK", silence.Token, state, "application/json").ConfigureAwait(false);
    }

    private async Task PhotoAsync(Stream stream, Dictionary<string, string> headers, string query, byte[] rest, CancellationTokenSource silence)
    {
        if (headers.ContainsKey("Transfer-Encoding") || !headers.TryGetValue("Content-Length", out var lengthText)
            || !long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length == 0 || rest.Length > length)
        {
            await RespondAsync(stream, 411, "Length Required", silence.Token).ConfigureAwait(false);
            return;
        }

        if (length > MaxPhotoBytes)
        {
            await RespondAsync(stream, 413, "Content Too Large", silence.Token).ConfigureAwait(false);
            return;
        }

        if (headers.TryGetValue("Expect", out var expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), silence.Token).ConfigureAwait(false);
        }

        // The phone's name for the photo is only shown; on disk it gets a name of ours.
        var name = Clean(query.StartsWith("name=", StringComparison.Ordinal) ? Uri.UnescapeDataString(query[5..]) : string.Empty);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var number = Interlocked.Increment(ref _received);
        var path = Path.Combine(_folder, string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{number:000}{(Extensions.Contains(extension) ? extension : ".bin")}"));
        var partial = path + ".part";
        try
        {
            Directory.CreateDirectory(_folder);
            var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            await using (file.ConfigureAwait(false))
            {
                await file.WriteAsync(rest, silence.Token).ConfigureAwait(false);
                var left = length - rest.Length;
                var buffer = new byte[1 << 17];
                while (left > 0)
                {
                    silence.CancelAfter(Silence);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), silence.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        throw new IOException("The phone closed the connection.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), silence.Token).ConfigureAwait(false);
                    left -= read;
                    Interlocked.Exchange(ref _lastSeen, DateTime.UtcNow.Ticks);
                }
            }

            File.Move(partial, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Delete(partial);
            if (!_stop.IsCancellationRequested)
            {
                using var brief = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RespondAsync(stream, 500, "Internal Server Error", brief.Token).ConfigureAwait(false);
            }

            return;
        }

        _host.Received(path, name.Length > 0 ? name : Path.GetFileName(path));
        await RespondAsync(stream, 200, "OK", silence.Token, "{}", "application/json").ConfigureAwait(false);
    }

    private static string Clean(string name)
    {
        var file = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        return string.Concat(file.Where(c => !char.IsControl(c)).Take(80));
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind in the folder; nothing else depends on it.
        }
    }

    private static async Task RespondAsync(Stream stream, int code, string reason, CancellationToken cancel, string body = "", string type = "text/plain")
    {
        var content = Encoding.UTF8.GetBytes(body);
        var head = string.Create(CultureInfo.InvariantCulture, $"""
            HTTP/1.1 {code} {reason}
            Content-Type: {type}
            Content-Length: {content.Length}
            Connection: close
            Cache-Control: no-store
            Referrer-Policy: no-referrer
            X-Content-Type-Options: nosniff
            X-Frame-Options: DENY
            Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'


            """).ReplaceLineEndings("\r\n");
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. content], cancel).ConfigureAwait(false);
    }
}
