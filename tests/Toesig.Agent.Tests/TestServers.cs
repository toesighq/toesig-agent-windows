using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Toesig.Agent.Tests;

/// <summary>
/// A root that signs certificates and revocation lists, and a server certificate for the tests' reserved host, issued by the root or,
/// when asked, by an intermediate: one the server presents, or one that only an address in the server's certificate names. Every name
/// carries a GUID, so a certificate Windows filed away during an earlier run can never be taken for one of this authority's, and any
/// copy of its certificates that Windows files in the user's own store is removed when it is disposed. The server's key is kept by
/// Windows under a name of its own, since Windows serves TLS from no key that lives only in memory, and is deleted too. Pins are
/// computed here, apart from the code under test.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class TestAuthority : IDisposable
{
    public const string Host = "api.example.invalid";

    private readonly ECDsa _rootKey;
    private readonly ECDsa? _intermediateKey;
    private readonly CngKey _serverKey;
    private readonly string _serverName;

    /// <param name="revocationList">Where the server's certificate says its issuer publishes its revocation list.</param>
    /// <param name="intermediateAt">Where the server's certificate says its issuer is: an intermediate the server never presents.</param>
    /// <param name="presentedIntermediate">
    /// An intermediate the server presents, whose certificate says the root publishes its revocation list here; an empty string for
    /// one that names no list.
    /// </param>
    /// <param name="serverName">The name the server's certificate is issued for; the reserved host unless a test names another.</param>
    public TestAuthority(string? revocationList = null, string? intermediateAt = null, string? presentedIntermediate = null, string? serverName = null)
    {
        _serverName = serverName ?? Host;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string run = Guid.NewGuid().ToString("N");
        _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new CertificateRequest($"CN=Toesig test authority {run}", _rootKey, HashAlgorithmName.SHA256);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        root.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(root.PublicKey, false));
        Root = root.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(1));

        X509Certificate2 issuer = Root;
        if (intermediateAt is not null || presentedIntermediate is not null)
        {
            _intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var middle = new CertificateRequest($"CN=Toesig test intermediate {run}", _intermediateKey, HashAlgorithmName.SHA256);
            middle.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            middle.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            middle.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(middle.PublicKey, false));
            middle.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
            if (!string.IsNullOrEmpty(presentedIntermediate))
            {
                middle.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([presentedIntermediate]));
            }

            IntermediateSerial = Serial();
            using X509Certificate2 signed = middle.Create(Root, now.AddMinutes(-10), now.AddDays(1), IntermediateSerial);
            Intermediate = signed.CopyWithPrivateKey(_intermediateKey);
            PresentsIntermediate = presentedIntermediate is not null;
            issuer = Intermediate;
        }

        _serverKey = CngKey.Create(CngAlgorithm.ECDsaP256, "toesig-test-" + run, new CngKeyCreationParameters { KeyUsage = CngKeyUsages.AllUsages });
        try
        {
            ServerSerial = Serial();
            Server = Issue(revocationList, intermediateAt, issuer, now);
        }
        catch
        {
            // Windows keeps the key until it is deleted, so a constructor that fails must not leave it behind.
            _serverKey.Delete();
            _serverKey.Dispose();
            throw;
        }
    }

    public X509Certificate2 Root { get; }

    /// <summary>The intermediate that issued the server's certificate, when one was asked for.</summary>
    public X509Certificate2? Intermediate { get; }

    public byte[]? IntermediateSerial { get; }

    /// <summary>Whether the server presents the intermediate in its handshake, rather than leaving it at an address.</summary>
    public bool PresentsIntermediate { get; }

    public X509Certificate2 Server { get; }

    public byte[] ServerSerial { get; }

    /// <summary>What the server presents beside its own certificate.</summary>
    public X509Certificate2Collection Presented => PresentsIntermediate && Intermediate is not null ? [Intermediate] : [];

    /// <summary>The pin of a certificate: base64 of SHA-256 over its SubjectPublicKeyInfo, computed here.</summary>
    public static string PinOf(X509Certificate2 certificate) =>
        Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    /// <summary>The revocation list of the server's issuer, with the server's certificate on it or not, current or past its next update.</summary>
    public byte[] RevocationList(bool serverRevoked, bool expired = false) =>
        List(Intermediate ?? Root, serverRevoked ? ServerSerial : null, expired);

    /// <summary>The root's revocation list, with the intermediate on it or not.</summary>
    public byte[] RootRevocationList(bool intermediateRevoked) => List(Root, intermediateRevoked ? IntermediateSerial : null, expired: false);

    /// <summary>The root written as a PEM file, for a development build's trust anchor.</summary>
    public string WriteRoot(string folder)
    {
        string path = Path.Combine(folder, "anchor-" + Guid.NewGuid().ToString("N") + ".crt");
        File.WriteAllText(path, Root.ExportCertificatePem());
        return path;
    }

    public void Dispose()
    {
        // Windows files a certificate that a chain build fetched in the user's own store of intermediates; none of this authority's stays.
        Forget(Intermediate);
        Forget(Root);
        Server.Dispose();
        _serverKey.Delete();
        _serverKey.Dispose();
        Intermediate?.Dispose();
        _intermediateKey?.Dispose();
        Root.Dispose();
        _rootKey.Dispose();
    }

    private static byte[] Serial()
    {
        byte[] serial = RandomNumberGenerator.GetBytes(8);
        // Positive and with no redundant leading byte (a zero first byte made one in 256 runs' revocation lists refuse the serial).
        serial[0] = (byte)((serial[0] & 0x7F) | 0x40);
        return serial;
    }

    private static byte[] List(X509Certificate2 issuer, byte[]? revoked, bool expired)
    {
        var list = new CertificateRevocationListBuilder();
        if (revoked is not null)
        {
            list.AddEntry(revoked, DateTimeOffset.UtcNow.AddMinutes(-1), X509RevocationReason.KeyCompromise);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        return expired
            ? list.Build(issuer, 1, now.AddMinutes(-1), HashAlgorithmName.SHA256, thisUpdate: now.AddHours(-2))
            : list.Build(issuer, 1, now.AddHours(6), HashAlgorithmName.SHA256);
    }

    private static void Forget(X509Certificate2? certificate)
    {
        if (certificate is null)
        {
            return;
        }

        try
        {
            using var store = new X509Store(StoreName.CertificateAuthority, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            foreach (X509Certificate2 filed in store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false))
            {
                store.Remove(filed);
                filed.Dispose();
            }
        }
        catch (CryptographicException)
        {
            // The store could not be opened; the GUID in every name still keeps a leftover from matching a later run.
        }
    }

    private X509Certificate2 Issue(string? revocationList, string? intermediateAt, X509Certificate2 issuer, DateTimeOffset now)
    {
        using var serverKey = new ECDsaCng(_serverKey);
        var server = new CertificateRequest("CN=" + _serverName, serverKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(_serverName);
        server.CertificateExtensions.Add(names.Build());
        server.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        server.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        if (intermediateAt is not null)
        {
            server.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [intermediateAt]));
        }

        if (revocationList is not null)
        {
            server.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([revocationList]));
        }

        using X509Certificate2 issued = server.Create(issuer, now.AddMinutes(-5), now.AddHours(12), ServerSerial);
        return issued.CopyWithPrivateKey(serverKey);
    }
}

/// <summary>A request as the test server read it.</summary>
internal sealed record ServedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>An answer for the test server to give; a status of nought is no answer at all, the connection held until the server's limit.</summary>
internal sealed record ServedAnswer(int Status, string Body = "", string? Location = null, string? ETag = null, byte[]? Bytes = null, string ContentType = "application/json", bool NoLength = false, bool StallAfterHead = false);

/// <summary>
/// An HTTPS server on this computer's loopback, serving the authority's certificate. It records every connection and every request,
/// and answers each request as the test says. A client reaches it through <see cref="Connect"/>, which opens a socket to it whatever
/// host and port the request names, so the request keeps the reserved host's name for its TLS and its Host header.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class TestHttpsServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2Collection? _presented;
    private readonly Func<ServedRequest, ServedAnswer> _answer;
    private readonly Func<WebSocket, ServedRequest, Task>? _webSocket;
    private readonly List<ServedRequest> _requests = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private int _connections;

    /// <param name="webSocket">When given, a request to upgrade to a WebSocket is accepted and this runs on the server's end of it.</param>
    public TestHttpsServer(
        X509Certificate2 certificate,
        Func<ServedRequest, ServedAnswer> answer,
        X509Certificate2Collection? presented = null,
        Func<WebSocket, ServedRequest, Task>? webSocket = null)
    {
        _certificate = certificate;
        _presented = presented;
        _answer = answer;
        _webSocket = webSocket;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = Task.Run(ServeAsync);
    }

    public int Port { get; }

    public int Connections => Volatile.Read(ref _connections);

    public IReadOnlyList<ServedRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>A way to open the socket that reaches this server, whatever the request names.</summary>
    public Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect => (_, cancel) => Open(Port, cancel);

    /// <summary>Opens a socket to a port on this computer's loopback, small writes sent at once, as the agent's own handler sends them.</summary>
    public static async ValueTask<Stream> Open(int port, CancellationToken cancel)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, cancel).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            _serving.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The listener was stopped under it.
        }

        _stop.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => AnswerAsync(client));
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            // Small writes sent at once, so a relay's answer is never held back waiting for the agent's acknowledgement of the last.
            client.NoDelay = true;

            // Ten seconds for each connection, so a client that stalls, the test's own or any other, cannot hold the server.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                using var tls = new SslStream(client.GetStream());
                // Built offline, so the server itself fetches nothing its certificate names and presents only that certificate.
                var context = SslStreamCertificateContext.Create(_certificate, _presented, offline: true);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context }, limit.Token).ConfigureAwait(false);
                if (await ReadRequestAsync(tls, limit.Token).ConfigureAwait(false) is not { } request)
                {
                    return;
                }

                lock (_requests)
                {
                    _requests.Add(request);
                }

                if (_webSocket is not null && request.Headers.TryGetValue("Upgrade", out string? upgrade) && upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
                    && _answer(request) is { Status: 101 })
                {
                    await AcceptWebSocketAsync(tls, request).ConfigureAwait(false);
                    return;
                }

                ServedAnswer answer = _answer(request);
                if (answer.Status == 0)
                {
                    // Held, as a proxy that completed the handshake and then went quiet would hold it, until the limit ends it.
                    await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token).ConfigureAwait(false);
                }

                byte[] body = answer.Bytes ?? Encoding.UTF8.GetBytes(answer.Body);
                var head = new StringBuilder();
                head.Append(System.Globalization.CultureInfo.InvariantCulture, $"HTTP/1.1 {answer.Status} Answer\r\nContent-Type: {answer.ContentType}\r\nConnection: close\r\n");
                if (!answer.NoLength)
                {
                    head.Append(System.Globalization.CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n");
                }

                if (answer.Location is not null)
                {
                    head.Append(System.Globalization.CultureInfo.InvariantCulture, $"Location: {answer.Location}\r\n");
                }

                if (answer.ETag is not null)
                {
                    head.Append(System.Globalization.CultureInfo.InvariantCulture, $"ETag: {answer.ETag}\r\n");
                }

                head.Append("\r\n");
                await tls.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), limit.Token).ConfigureAwait(false);
                if (answer.StallAfterHead)
                {
                    // The head sent and then nothing, as a server that stalls in the body would, until the limit ends it.
                    await tls.FlushAsync(limit.Token).ConfigureAwait(false);
                    await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token).ConfigureAwait(false);
                }

                await tls.WriteAsync(body, limit.Token).ConfigureAwait(false);
                await tls.FlushAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException or OperationCanceledException or WebSocketException)
            {
                // The client refused the handshake, or went away: recorded as a connection with no request.
            }
        }
    }

    // RFC 6455's handshake, then the test's script on the server's end of the socket.
    private async Task AcceptWebSocketAsync(Stream tls, ServedRequest request)
    {
        string key = request.Headers.TryGetValue("Sec-WebSocket-Key", out string? sent) ? sent : "";
#pragma warning disable CA5350 // The WebSocket handshake names SHA-1 for its accept key; it protects nothing here.
        string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n")).ConfigureAwait(false);
        using WebSocket socket = WebSocket.CreateFromStream(tls, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        await _webSocket!(socket, request).ConfigureAwait(false);
    }

    private static async Task<ServedRequest?> ReadRequestAsync(Stream stream, CancellationToken cancel)
    {
        var received = new List<byte>();
        byte[] one = new byte[1];
        while (received.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one, cancel).ConfigureAwait(false) == 0)
            {
                return null;
            }

            received.Add(one[0]);
            if (received.Count >= 4 && received[^4] == '\r' && received[^3] == '\n' && received[^2] == '\r' && received[^1] == '\n')
            {
                break;
            }
        }

        string[] lines = Encoding.ASCII.GetString([.. received]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        string[] start = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        int length = headers.TryGetValue("Content-Length", out string? value) && int.TryParse(value, out int parsed) ? parsed : 0;
        byte[] body = new byte[Math.Clamp(length, 0, 1024 * 1024)];
        await stream.ReadExactlyAsync(body, cancel).ConfigureAwait(false);
        return new ServedRequest(start[0], start.Length > 1 ? start[1] : "", headers, body);
    }
}

/// <summary>
/// A plain HTTP server on the loopback that hands out one file, as an authority publishes its revocation list or its certificate,
/// counting the asks for that file by a name no other server uses, so a stray request to a port the system handed out before never
/// counts.
/// </summary>
internal sealed class TestFileServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private readonly string _name = Guid.NewGuid().ToString("N");
    private int _asked;

    public TestFileServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serving = Task.Run(ServeAsync);
    }

    public int Port { get; }

    /// <summary>What it hands out; set before anything asks.</summary>
    public byte[] Content { get; set; } = [];

    /// <summary>The type it says the file is: a revocation list unless set to a certificate's.</summary>
    public string ContentType { get; set; } = "application/pkix-crl";

    public int Asked => Volatile.Read(ref _asked);

    /// <summary>The address of the file, built from the loopback's own address rather than written out.</summary>
    public string Address => $"http://{IPAddress.Loopback}:{Port}/{_name}";

    /// <summary>An address on the loopback where nothing listens, for a revocation service that cannot be reached.</summary>
    public static string Nowhere()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return $"http://{IPAddress.Loopback}:{port}/{Guid.NewGuid():N}";
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            _serving.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The listener was stopped under it.
        }

        _stop.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                byte[] buffer = new byte[4096];
                int read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                bool ours = Encoding.ASCII.GetString(buffer, 0, read).Split('\r')[0].Contains("/" + _name, StringComparison.Ordinal);
                if (!ours)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token).ConfigureAwait(false);
                    continue;
                }

                Interlocked.Increment(ref _asked);
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {ContentType}\r\nContent-Length: {Content.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token).ConfigureAwait(false);
                await stream.WriteAsync(Content, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
            {
                // A client that sent nothing for five seconds is dropped, so it cannot hold the server from the next one.
                if (_stop.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }
}
