using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Toesig.Agent.Tests;

/// <summary>
/// A root that signs certificates and revocation lists, and a server certificate for the tests' reserved host, issued by the root
/// or, when asked, by an intermediate that only an address in the server's certificate names. The server's key is
/// kept by Windows under a name of its own, since Windows serves TLS from no key that lives only in memory, and is deleted when the
/// authority is disposed. Pins are computed here, apart from the code under test.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class TestAuthority : IDisposable
{
    public const string Host = "api.example.invalid";

    private readonly ECDsa _rootKey;
    private readonly ECDsa? _intermediateKey;
    private readonly CngKey _serverKey;

    public TestAuthority(string? revocationList = null, string? intermediateAt = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new CertificateRequest("CN=Toesig test authority", _rootKey, HashAlgorithmName.SHA256);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        root.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(root.PublicKey, false));
        Root = root.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(1));

        X509Certificate2 issuer = Root;
        if (intermediateAt is not null)
        {
            _intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var middle = new CertificateRequest("CN=Toesig test intermediate", _intermediateKey, HashAlgorithmName.SHA256);
            middle.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            middle.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            middle.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(middle.PublicKey, false));
            middle.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
            using X509Certificate2 signed = middle.Create(Root, now.AddMinutes(-10), now.AddDays(1), RandomNumberGenerator.GetBytes(8));
            Intermediate = signed.CopyWithPrivateKey(_intermediateKey);
            issuer = Intermediate;
        }

        _serverKey = CngKey.Create(CngAlgorithm.ECDsaP256, "toesig-test-" + Guid.NewGuid().ToString("N"), new CngKeyCreationParameters { KeyUsage = CngKeyUsages.AllUsages });
        using var serverKey = new ECDsaCng(_serverKey);
        var server = new CertificateRequest("CN=" + Host, serverKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Host);
        server.CertificateExtensions.Add(names.Build());
        server.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        server.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        server.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        if (intermediateAt is not null)
        {
            server.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [intermediateAt]));
        }

        if (revocationList is not null)
        {
            server.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([revocationList]));
        }

        ServerSerial = RandomNumberGenerator.GetBytes(8);
        ServerSerial[0] &= 0x7F;
        using X509Certificate2 issued = server.Create(issuer, now.AddMinutes(-5), now.AddHours(12), ServerSerial);
        Server = issued.CopyWithPrivateKey(serverKey);
    }

    public X509Certificate2 Root { get; }

    /// <summary>The intermediate that issued the server's certificate, when one was asked for; the server never presents it.</summary>
    public X509Certificate2? Intermediate { get; }

    public X509Certificate2 Server { get; }

    public byte[] ServerSerial { get; }

    /// <summary>The pin of a certificate: base64 of SHA-256 over its SubjectPublicKeyInfo, computed here.</summary>
    public static string PinOf(X509Certificate2 certificate) =>
        Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    /// <summary>The root's revocation list, with the server's certificate on it or not.</summary>
    public byte[] RevocationList(bool serverRevoked)
    {
        var list = new CertificateRevocationListBuilder();
        if (serverRevoked)
        {
            list.AddEntry(ServerSerial, DateTimeOffset.UtcNow.AddMinutes(-1), X509RevocationReason.KeyCompromise);
        }

        return list.Build(Root, 1, DateTimeOffset.UtcNow.AddHours(6), HashAlgorithmName.SHA256);
    }

    /// <summary>The root written as a PEM file, for a development build's trust anchor.</summary>
    public string WriteRoot(string folder)
    {
        string path = Path.Combine(folder, "anchor-" + Guid.NewGuid().ToString("N") + ".crt");
        File.WriteAllText(path, Root.ExportCertificatePem());
        return path;
    }

    public void Dispose()
    {
        Server.Dispose();
        _serverKey.Delete();
        _serverKey.Dispose();
        Intermediate?.Dispose();
        _intermediateKey?.Dispose();
        Root.Dispose();
        _rootKey.Dispose();
    }
}

/// <summary>A request as the test server read it.</summary>
internal sealed record ServedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>An answer for the test server to give.</summary>
internal sealed record ServedAnswer(int Status, string Body = "", string? Location = null);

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
    private readonly Func<ServedRequest, ServedAnswer> _answer;
    private readonly List<ServedRequest> _requests = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private int _connections;

    public TestHttpsServer(X509Certificate2 certificate, Func<ServedRequest, ServedAnswer> answer)
    {
        _certificate = certificate;
        _answer = answer;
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

    /// <summary>Opens a socket to a port on this computer's loopback.</summary>
    public static async ValueTask<Stream> Open(int port, CancellationToken cancel)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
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
            try
            {
                using var tls = new SslStream(client.GetStream());
                // Built offline, so the server itself fetches nothing its certificate names and presents only that certificate.
                var context = SslStreamCertificateContext.Create(_certificate, additionalCertificates: null, offline: true);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context }).ConfigureAwait(false);
                if (await ReadRequestAsync(tls).ConfigureAwait(false) is not { } request)
                {
                    return;
                }

                lock (_requests)
                {
                    _requests.Add(request);
                }

                ServedAnswer answer = _answer(request);
                byte[] body = Encoding.UTF8.GetBytes(answer.Body);
                var head = new StringBuilder();
                head.Append(System.Globalization.CultureInfo.InvariantCulture, $"HTTP/1.1 {answer.Status} Answer\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n");
                if (answer.Location is not null)
                {
                    head.Append(System.Globalization.CultureInfo.InvariantCulture, $"Location: {answer.Location}\r\n");
                }

                head.Append("\r\n");
                await tls.WriteAsync(Encoding.ASCII.GetBytes(head.ToString())).ConfigureAwait(false);
                await tls.WriteAsync(body).ConfigureAwait(false);
                await tls.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
            {
                // The client refused the handshake, or went away: recorded as a connection with no request.
            }
        }
    }

    private static async Task<ServedRequest?> ReadRequestAsync(Stream stream)
    {
        var received = new List<byte>();
        byte[] one = new byte[1];
        while (received.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one).ConfigureAwait(false) == 0)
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
        await stream.ReadExactlyAsync(body).ConfigureAwait(false);
        return new ServedRequest(start[0], start.Length > 1 ? start[1] : "", headers, body);
    }
}

/// <summary>A plain HTTP server on the loopback that hands out one file, as an authority's revocation list is published, counting asks.</summary>
internal sealed class TestFileServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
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

    public int Asked => Volatile.Read(ref _asked);

    /// <summary>The address of the file, built from the loopback's own address rather than written out.</summary>
    public string Address => $"http://{IPAddress.Loopback}:{Port}/list.crl";

    /// <summary>An address on the loopback where nothing listens, for a revocation service that cannot be reached.</summary>
    public static string Nowhere()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return $"http://{IPAddress.Loopback}:{port}/list.crl";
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
                byte[] buffer = new byte[4096];
                _ = await stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _asked);
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/pkix-crl\r\nContent-Length: {Content.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token).ConfigureAwait(false);
                await stream.WriteAsync(Content, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
            {
                if (_stop.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }
}
