using System.Buffers.Text;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC2) Enrolment over the pinned connection (ADR-0079 decision 6), against a server inside the test under the reserved
/// name: the code normalised as the server does and refused before anything is sent unless it can be one; the request carrying the
/// code, the serial, the platform, the computer's name and the version, and no credential; a 201 read strictly and kept with its
/// device id; each refusal by its kind; a redirect never followed; and nothing sent to a server whose chain is not trusted. The code
/// itself is a parameter, never read from a command line: setup's window gives it (W35-S8). The live half needs the dev stack.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class EnrolmentTests
{
    private const string Version = "0.1.0";
    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    public static void Run(Harness h)
    {
        Codes(h);
        Answers(h);
        string folder = Path.Combine(Path.GetTempPath(), "toesig-enrolment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NothingSent(h, folder);
#if TOESIG_DEVELOPMENT
            Redeemed(h, folder);
            Refusals(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Codes(Harness h)
    {
        h.Section("the code, as the server reads it");

        h.Equal(EnrolmentClient.NormalisedCode("abcd-efgh"), "ABCDEFGH", "a code typed in lower case with its hyphen is read as the server reads it");
        h.Equal(EnrolmentClient.NormalisedCode("  AbCd EfGh \t"), "ABCDEFGH", "and so is one typed with spaces around and inside it");
        h.Expect(EnrolmentClient.NormalisedCode("ABCD-EFG") is null && EnrolmentClient.NormalisedCode("ABCD-EFGHJ") is null, "seven or nine characters are no code");
        h.Expect(EnrolmentClient.NormalisedCode("ABCD-EFGO") is null && EnrolmentClient.NormalisedCode("ABCD-EFG0") is null && EnrolmentClient.NormalisedCode("ABCD-EFGI") is null && EnrolmentClient.NormalisedCode("ABCD-EFG1") is null && EnrolmentClient.NormalisedCode("ABCD-EFGL") is null, "nor are characters the server never uses: O, 0, I, 1 and L");
        h.Expect(EnrolmentClient.NormalisedCode("") is null && EnrolmentClient.NormalisedCode(null) is null, "nor is nothing at all");
    }

    private static void Answers(Harness h)
    {
        h.Section("the server's answer to an enrolment, read strictly");

        byte[] secret = RandomNumberGenerator.GetBytes(32);
        string credential = Convert.ToBase64String(secret).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Guid device = Guid.NewGuid();
        h.Expect(EnrolmentClient.TryReadAnswer(Answer(device, credential, again: true), out Guid id, out byte[]? read, out bool reEnrolled) && id == device && read.AsSpan().SequenceEqual(secret) && reEnrolled, "a device id, a credential and whether it was enrolled again are read as the server writes them");
        h.Expect(EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"credential\":\"{credential}\",\"reEnrolled\":false,\"newer\":1}}"), out _, out _, out bool first) && !first, "and a field a newer server adds is let be");

        // The credential's one spelling: canonical base64url of exactly 32 bytes, with no padding. Its last character carries four
        // bits of the secret and two that must be nought; setting one of those is another spelling, as is a space in place of a digit.
        const string Digits = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        string strayBits = credential[..^1] + Digits[Digits.IndexOf(credential[^1], StringComparison.Ordinal) | 1];
        string spaced = credential[..20] + " " + credential[21..];
        string withStandardDigits = Convert.ToBase64String([0xFB, 0xFF, .. secret[2..]]).TrimEnd('=');
        h.Expect(!EnrolmentClient.TryReadCredential(strayBits, out _) && !EnrolmentClient.TryReadCredential(spaced, out _), "a credential with stray bits in its last character, or a space among its digits, is refused, and reading it never throws");
        h.Expect(!EnrolmentClient.TryReadCredential(credential + "=", out _) && !EnrolmentClient.TryReadCredential(Convert.ToBase64String(secret), out _), "and so are padding and standard base64");
        h.Expect(!EnrolmentClient.TryReadCredential(withStandardDigits, out _), "and base64's own digits, + and /, in place of base64url's");
        h.Expect(!EnrolmentClient.TryReadCredential(credential[..^1], out _) && !EnrolmentClient.TryReadCredential(credential + "A", out _) && !EnrolmentClient.TryReadCredential(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(31)), out _), "and a credential a character short or long, or of 31 bytes");
        h.Expect(EnrolmentClient.TryReadCredential(credential, out byte[]? exact) && exact.AsSpan().SequenceEqual(secret), "while the one spelling is read to the 32 bytes it names");

        h.Expect(!EnrolmentClient.TryReadAnswer(Answer(Guid.Empty, credential, false), out _, out _, out _), "the nil device id is refused");
        h.Expect(!EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device:N}\",\"credential\":\"{credential}\",\"reEnrolled\":false}}"), out _, out _, out _), "and a device id that is not written as a UUID with hyphens");
        h.Expect(!EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"reEnrolled\":false}}"), out _, out _, out _) && !EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"credential\":\"{credential}\"}}"), out _, out _, out _), "an answer missing its credential, or whether it enrolled again, is refused");
        h.Expect(!EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"credential\":\"{credential}\",\"reEnrolled\":\"no\"}}"), out _, out _, out _) && !EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes("[]"), out _, out _, out _) && !EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes("{"), out _, out _, out _), "and so are a field of the wrong kind, an answer that is no object and one that is not JSON");
    }

    private static void NothingSent(Harness h, string folder)
    {
        h.Section("nothing sent where nothing should be");

        using var authority = new TestAuthority();
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], anchor: null);
        var store = new CredentialStore(Path.Combine(folder, "nothing-sent", "credential"));

        EnrolmentResult typo = Redeem(where, store, server.Connect, "ABCD-EFG0", out _);
        h.Expect(typo.Outcome == EnrolmentOutcome.CodeNotValid && server.Connections == 0, "a code with a character the server never uses is refused before any connection is made");

        var said = new List<string>();
        EnrolmentResult untrusted = Redeem(where, store, server.Connect, "ABCD-EFGH", out _, said);
        h.Expect(untrusted.Outcome == EnrolmentOutcome.CertificateRefused && server.Requests.Count == 0, "a server whose chain this computer does not trust is refused at the handshake, however its pin matches, and is sent no request");
        h.Expect(said.Any(line => line.Contains("could not be trusted", StringComparison.Ordinal)) && !said.Any(line => line.Contains("ABCD", StringComparison.Ordinal)), "saying so in the log, which never holds the code");
        h.Expect(store.Load(where, out _, out _) == CredentialState.None, "and nothing is kept");

        int closed = new Uri(TestFileServer.Nowhere()).Port;
        EnrolmentResult unreachable = Redeem(where, store, (_, cancel) => TestHttpsServer.Open(closed, cancel), "ABCD-EFGH", out _);
        h.Expect(unreachable.Outcome == EnrolmentOutcome.Unreachable, "a server that cannot be reached is told apart from one that refused");
    }

#if TOESIG_DEVELOPMENT
    private static void Redeemed(Harness h, string folder)
    {
        h.Section("a code redeemed over the pinned connection, and the credential kept with its device (development build, its trust anchor)");

        using var authority = new TestAuthority();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        Guid device = Guid.NewGuid();
        string credential = Base64Url.EncodeToString(secret);
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(device, credential, again: false))));
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "redeemed", "credential"));

        var said = new List<string>();
        EnrolmentResult result = Redeem(where, store, server.Connect, "abcd-efgh", out _, said);
        h.Expect(result.Outcome == EnrolmentOutcome.Enrolled && !result.ReEnrolled, $"the server's 201 enrols the computer ({result.Outcome})");
        h.Expect(store.Load(where, out Guid kept, out byte[]? keptSecret) == CredentialState.Kept && kept == device && keptSecret.AsSpan().SequenceEqual(secret), "and the credential it returned is kept, with the device it names");

        ServedRequest? request = server.Requests.SingleOrDefault();
        h.Expect(request is { Method: "POST", Path: "/api/enrol/redeem" }, "one request, a POST to the server's redemption");
        h.Expect(request is not null && !request.Headers.ContainsKey("Authorization") && request.Headers.TryGetValue("Content-Type", out string? type) && type.StartsWith("application/json", StringComparison.Ordinal), "carrying JSON and no credential");
        using JsonDocument body = JsonDocument.Parse(request?.Body ?? Encoding.UTF8.GetBytes("{}"));
        JsonElement sent = body.RootElement;
        h.Expect(Field(sent, "code") == "ABCDEFGH", "the code as the server reads it");
        h.Expect(Field(sent, "serial") is { Length: 64 } serial && serial == DeviceIdentity.Serial(Guid.Parse(_tenant)), "the serial, the computer's pseudonym for this school (ADR-0078 decision 6)");
        h.Expect(Field(sent, "platform") == "WINDOWS" && Field(sent, "hostname") == Environment.MachineName && Field(sent, "agentVersion") == Version, "the platform, the computer's name and the agent's version");
        h.Expect(sent.EnumerateObject().Count() == 5, "and nothing else");
        h.Expect(!said.Any(line => line.Contains("ABCD", StringComparison.Ordinal) || line.Contains(credential, StringComparison.Ordinal)), "the log holds neither the code nor the credential");

        using var again = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(device, credential, again: true))));
        h.Expect(Redeem(where, store, again.Connect, "ABCD-EFGH", out _).ReEnrolled, "a computer the server enrolled again is told so");

        using var malformed = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(Guid.NewGuid(), credential + "=", again: false))));
        var fresh = new CredentialStore(Path.Combine(folder, "malformed", "credential"));
        h.Expect(Redeem(where, fresh, malformed.Connect, "ABCD-EFGH", out _).Outcome == EnrolmentOutcome.Malformed && fresh.Load(where, out _, out _) == CredentialState.None, "a 201 whose credential is not in its one spelling keeps nothing");

        using var enormous = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(device, credential, again: false)) + new string(' ', 70 * 1024)));
        var large = new CredentialStore(Path.Combine(folder, "enormous", "credential"));
        h.Expect(Redeem(where, large, enormous.Connect, "ABCD-EFGH", out _).Outcome == EnrolmentOutcome.Malformed && large.Load(where, out _, out _) == CredentialState.None, "an answer larger than 64 KiB is not read to its end, and keeps nothing");

        string blocked = Path.Combine(folder, "blocked", "credential");
        Directory.CreateDirectory(blocked);
        var said2 = new List<string>();
        h.Expect(Redeem(where, new CredentialStore(blocked), server.Connect, "ABCD-EFGH", out _, said2).Outcome == EnrolmentOutcome.NotKept && said2.Any(line => line.Contains("could not be kept", StringComparison.Ordinal)), "a credential that cannot be kept is said plainly, since the server returns it once");

        LaunchConfiguration otherPin = Configure([TestAuthority.PinOf(authority.Root) is var rootPin && rootPin != TestAuthority.PinOf(authority.Server) ? Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("another key"))) : rootPin], authority.WriteRoot(folder));
        using var pinned = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        h.Expect(Redeem(otherPin, new CredentialStore(Path.Combine(folder, "other-pin", "credential")), pinned.Connect, "ABCD-EFGH", out _).Outcome == EnrolmentOutcome.CertificateRefused && pinned.Requests.Count == 0, "a server whose chain is trusted but whose key no pin names is refused, and sent nothing");
    }

    private static void Refusals(Harness h, string folder)
    {
        h.Section("each refusal by its kind, and a redirect never followed (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "refusals", "credential"));

        foreach (string reason in EnrolmentClient.ToldApart)
        {
            using var refusing = new TestHttpsServer(authority.Server, _ => new ServedAnswer(400, $"{{\"error\":\"enrolment_failed\",\"message\":\"m\",\"reason\":\"{reason}\"}}"));
            EnrolmentResult told = Redeem(where, store, refusing.Connect, "ABCD-EFGH", out _);
            h.Expect(told.Outcome == EnrolmentOutcome.Refused && told.Reason == reason, $"the refusal {reason} reaches setup by its reason");
        }

        using (var plain = new TestHttpsServer(authority.Server, _ => new ServedAnswer(400, "{\"error\":\"enrolment_failed\",\"message\":\"m\"}")))
        {
            h.Expect(Redeem(where, store, plain.Connect, "ABCD-EFGH", out _) is { Outcome: EnrolmentOutcome.NotAccepted, Reason: null }, "a refusal with no reason is the one plain refusal");
        }

        using (var unknown = new TestHttpsServer(authority.Server, _ => new ServedAnswer(400, "{\"error\":\"enrolment_failed\",\"message\":\"m\",\"reason\":\"something_newer\"}")))
        {
            h.Expect(Redeem(where, store, unknown.Connect, "ABCD-EFGH", out _) is { Outcome: EnrolmentOutcome.NotAccepted, Reason: null }, "and so is one whose reason the agent does not know");
        }

        using (var busy = new TestHttpsServer(authority.Server, _ => new ServedAnswer(429, "{}")))
        {
            h.Expect(Redeem(where, store, busy.Connect, "ABCD-EFGH", out _).Outcome == EnrolmentOutcome.TooManyTries, "too many tries asks the parent to wait");
        }

        using (var failing = new TestHttpsServer(authority.Server, _ => new ServedAnswer(503, "{}")))
        {
            h.Expect(Redeem(where, store, failing.Connect, "ABCD-EFGH", out _).Outcome == EnrolmentOutcome.ServerError, "a failure of the server's own is told apart from a refusal");
        }

        using var elsewhere = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        using var redirecting = new TestHttpsServer(authority.Server, _ => new ServedAnswer(307, "", Location: "https://api.example.invalid:8443/api/enrol/redeem"));
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> route = (context, cancel) =>
            TestHttpsServer.Open(context.DnsEndPoint.Port == 8443 ? elsewhere.Port : redirecting.Port, cancel);
        var said = new List<string>();
        h.Expect(Redeem(where, store, route, "ABCD-EFGH", out _, said).Outcome == EnrolmentOutcome.Redirected && elsewhere.Connections == 0, "a redirect is never followed: where it points is never reached, so the code goes nowhere else");
        h.Expect(said.Any(line => line.Contains("redirect (307)", StringComparison.Ordinal)), "and the log names the redirect by its status");
        h.Expect(store.Load(where, out _, out _) == CredentialState.None, "none of these keeps anything");
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
#endif

    private static LaunchConfiguration Configure(IReadOnlyList<string> pins, string? anchor) =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant, [.. pins], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    private static EnrolmentResult Redeem(
        LaunchConfiguration where,
        CredentialStore store,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect,
        string code,
        out EnrolmentClient client,
        List<string>? said = null)
    {
        using var http = new HttpClient(AgentConnections.Handler(where, said is null ? null : said.Add, connect));
        client = new EnrolmentClient(where, store, http, Version, said is null ? null : said.Add);
        return client.RedeemAsync(code).GetAwaiter().GetResult();
    }

    private static byte[] Answer(Guid device, string credential, bool again) =>
        Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"credential\":\"{credential}\",\"reEnrolled\":{(again ? "true" : "false")}}}");
}
