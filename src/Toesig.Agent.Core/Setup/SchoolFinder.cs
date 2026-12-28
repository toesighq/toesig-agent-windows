using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Core.Setup;

/// <summary>A school's server's answer to the request for its card; an answer too long to be one has an empty body.</summary>
public sealed record CardAnswer(int Status, ReadOnlyMemory<byte> Body);

/// <summary>
/// Asks a school's server to prove itself (W61-S10, ADR-0121, as the macOS agent's SchoolFinder). The request carries nothing: no code, no
/// name of a computer. It cannot be pinned, because the pin is what it fetches; what makes the answer good is the signature on it, so a
/// connection that somebody stands in the middle of can only fail.
/// </summary>
public sealed class SchoolFinder
{
    private readonly IReadOnlyList<string> _keys;
    private readonly TimeProvider _time;
    private readonly Func<Uri, CancellationToken, Task<CardAnswer>> _ask;
    private readonly Action<string> _log;

    /// <summary>The finder setup runs with: the keys in this agent and a request of its own.</summary>
    public SchoolFinder(Action<string> log)
        : this(ServerCard.TrustedKeys, TimeProvider.System, new CardRequest().SendAsync, log)
    {
    }

    /// <summary>As the public one, with the keys, the clock and the request given: only the tests give any.</summary>
    internal SchoolFinder(IReadOnlyList<string> keys, TimeProvider time, Func<Uri, CancellationToken, Task<CardAnswer>> ask, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(log);
        _keys = keys;
        _time = time;
        _ask = ask;
        _log = log;
    }

    /// <summary>
    /// The card of the school's server, or what became of asking for it: no server by that name, one that could not be reached or did not
    /// answer, one that failed, and one that answered and is not proven. Never throws for anything the network or the server does.
    /// </summary>
    public async Task<(ServerCard? Card, EnrolmentOutcome Refused)> FindAsync(string school, CancellationToken cancel = default)
    {
        if (ServerCard.Address(school) is not { } address)
        {
            return (null, EnrolmentOutcome.SchoolNotFound);
        }

        CardAnswer answer;
        try
        {
            answer = await _ask(new Uri(address, "api/enrol/server-card"), cancel).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            EnrolmentOutcome refused = error.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => EnrolmentOutcome.SchoolNotFound,
                HttpRequestError.SecureConnectionError => error.InnerException is AuthenticationException ? EnrolmentOutcome.CertificateRefused : EnrolmentOutcome.ConnectionNotSetUp,
                _ => EnrolmentOutcome.Unreachable,
            };
            _log($"setup: {address.Host} was asked for its card and did not answer ({error.HttpRequestError}): {refused}");
            return (null, refused);
        }
        catch (Exception error) when (error is IOException || (error is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            EnrolmentOutcome refused = error is IOException ? EnrolmentOutcome.Unreachable : EnrolmentOutcome.CardNotInTime;
            _log($"setup: {address.Host} was asked for its card and did not answer ({error.GetType().Name}): {refused}");
            return (null, refused);
        }

        if (answer.Status is 429 or >= 500)
        {
            // Busy or failing: it has neither proved itself nor failed to, and it was sent nothing either way.
            _log($"setup: {address.Host} was asked for its card and answered {answer.Status}");
            return (null, answer.Status == 429 ? EnrolmentOutcome.TooManyTries : EnrolmentOutcome.ServerError);
        }

        CardRefusal why = CardRefusal.Unreadable;
        ServerCard? card = answer.Status == 200 ? ServerCard.Open(Card(answer.Body), school, _keys, _time.GetUtcNow(), out why) : null;
        _log(card is not null
            ? $"setup: {address.Host} proved that it is Toesig's"
            : $"setup: {address.Host} could not prove that it is Toesig's ({answer.Status}, {why}); nothing was sent to it");
        return (card, card is null ? EnrolmentOutcome.ServerNotProven : EnrolmentOutcome.Enrolled);
    }

    private static string? Card(ReadOnlyMemory<byte> body)
    {
        try
        {
            using JsonDocument answer = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            return answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("card", out JsonElement card) && card.ValueKind == JsonValueKind.String
                ? card.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// One GET, over a connection that Windows has to find good, with a small answer, no redirect followed, no cookie and nothing kept. Nothing a
/// certificate names is fetched, as on every connection the agent makes (ADR-0079).
/// </summary>
public sealed class CardRequest
{
    /// <summary>The most of an answer that is read: a card is under a kilobyte.</summary>
    public const int Most = 16 * 1024;

    private readonly Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? _connect;
    private readonly X509Certificate2? _root;

    public CardRequest()
    {
    }

    /// <summary>A test's own way to its own server, whose root Windows does not know; nothing outside the tests gives either.</summary>
    internal CardRequest(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect, X509Certificate2 root)
    {
        _connect = connect;
        _root = root;
    }

    /// <summary>How long the whole request may take.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Asks, and throws what HttpClient's handler throws when there is no answer; an operation cancelled is its own wait run out.</summary>
    public async Task<CardAnswer> SendAsync(Uri address, CancellationToken cancel)
    {
        using var http = new HttpMessageInvoker(Handler());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Wait);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        using HttpResponseMessage response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        int status = (int)response.StatusCode;
        if (status != 200)
        {
            return new CardAnswer(status, ReadOnlyMemory<byte>.Empty);
        }

        using Stream stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        byte[] body = new byte[Most + 1];
        int read = await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false);
        return new CardAnswer(status, read > Most ? ReadOnlyMemory<byte>.Empty : body.AsMemory(0, read));
    }

    private SocketsHttpHandler Handler()
    {
        var policy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };
        if (_root is not null)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.Add(_root);
        }

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = AgentConnections.ConnectWait,
            SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, CertificateChainPolicy = policy },
        };
        if (_connect is not null)
        {
            handler.ConnectCallback = _connect;
            handler.UseProxy = false;
        }

        return handler;
    }
}
