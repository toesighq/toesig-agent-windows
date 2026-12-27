using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC2) Enrolment over the pinned connection (ADR-0079 decision 6), against a server inside the test under the reserved
/// name: the code normalised as the server does and refused before anything is sent unless it can be one; the request carrying the
/// code, the serial, the platform, the computer's name and the version, and no credential; a 201 read strictly and kept with its
/// device id; each refusal by its kind, each other answer by its status; a redirect never followed; nothing sent to a server whose
/// chain is not trusted; and, across every scenario, a log that never holds the code or a credential. The code itself is a parameter,
/// never read from a command line: setup's window gives it (W35-S8). The live half needs the dev stack.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class EnrolmentTests
{
    private const string Version = "0.1.0";
    private const string Code = "ABCD-EFGH";
    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    // Everything every enrolment in this suite logged, and every credential a server inside it returned, checked against each other last.
    private static readonly List<string> _said = [];
    private static readonly List<string> _credentials = [];

#if TOESIG_DEVELOPMENT
    // Statuses at and between the edges of each kind of answer.
    private static readonly int[] _serverFailures = [500, 503, 599];
    private static readonly int[] _redirects = [300, 307, 399];
    private static readonly int[] _neverGiven = [200, 202, 401, 403, 404, 413];
#endif

    public static void Run(Harness h)
    {
        _said.Clear();
        _credentials.Clear();
        Codes(h);
        Answers(h);
        string folder = Path.Combine(Path.GetTempPath(), "toesig-enrolment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NothingSent(h, folder);
            ToldApart(h, folder);
#if TOESIG_DEVELOPMENT
            Redeemed(h, folder);
            Refusals(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        h.Section("what enrolment logs");
        h.Expect(_said.Count > 0 && !_said.Any(line => line.Contains("ABCD", StringComparison.Ordinal) || line.Contains("EFGH", StringComparison.Ordinal) || _credentials.Any(credential => line.Contains(credential, StringComparison.Ordinal))), $"across every enrolment here ({_said.Count} lines), the log holds neither the code nor any credential");
    }

    private static void Codes(Harness h)
    {
        h.Section("the code, as the server reads it");

        h.Equal(EnrolmentClient.NormalisedCode("abcd-efgh"), "ABCDEFGH", "a code typed in lower case with its hyphen is read as the server reads it");
        h.Equal(EnrolmentClient.NormalisedCode("  AbCd EfGh \t"), "ABCDEFGH", "and so is one typed with spaces around and inside it");
        string[] whole = ["ABCDEFGH", "JKMNPQRS", "TUVWXYZ2", "3456789A"];
        h.Expect(whole.All(code => EnrolmentClient.NormalisedCode(code) == code) && string.Concat(whole).Distinct().Count() == 31, "every one of the alphabet's 31 characters is taken");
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
        h.Expect(!EnrolmentClient.TryReadAnswer(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Answer(device, credential, again: false)) + "garbage"), out _, out _, out _), "but anything after the one object refuses the answer");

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

    // @ac(W35-S22-AC11) A connection setup could not make secure is said as one of three things, in the Mac's words, as the Mac tells them
    // apart (W18-S7-AC2): a chain this computer does not trust, a valid certificate that is not the pinned server's, and a handshake that
    // failed below the agent's own check. Each sends the parent somewhere different, none to their internet connection, and only an
    // enrolment, before anything is set up, says that nothing has been.
    private static void ToldApart(Harness h, string folder)
    {
        h.Section("a connection setup could not make secure is said as one of three things, in the Mac's words (W35-S22-AC11, as W18-S7-AC2)");

        using var authority = new TestAuthority();
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        using var plain = new TestFileServer();
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> toPlain = (_, cancel) => TestHttpsServer.Open(plain.Port, cancel);

        // A chain this computer does not trust: the test's authority, no anchor, and so only the system's roots.
        LaunchConfiguration roots = Configure([TestAuthority.PinOf(authority.Server)], anchor: null);
        EnrolmentResult chain = Redeem(roots, new CredentialStore(Path.Combine(folder, "told-chain", "credential")), server.Connect, Code, out _);
        h.Expect(chain.Outcome == EnrolmentOutcome.CertificateRefused && SetupCopy.ForEnrolment(chain) == $"{SetupCopy.CertificateNotAccepted} {SetupCopy.NothingSetUpYet}", $"a chain this computer does not trust: its certificate not accepted, in the Mac's words ({chain.Outcome})");

        // A server that answers in plain HTTP: the handshake fails before the agent's check is asked anything.
        EnrolmentResult below = Redeem(roots, new CredentialStore(Path.Combine(folder, "told-below", "credential")), toPlain, Code, out List<string> belowSaid);
        h.Expect(below.Outcome == EnrolmentOutcome.ConnectionNotSetUp && SetupCopy.ForEnrolment(below) == $"{SetupCopy.ConnectionNotSetUp} {SetupCopy.NothingSetUpYet}", $"a handshake that fails below the agent's own check: the connection not set up, in the Mac's words, never blamed on the certificate ({below.Outcome})");
        h.Expect(!belowSaid.Any(line => line.Contains("certificate", StringComparison.Ordinal)), "and the log does not say a certificate was refused, since none was");

        string[] three = [SetupCopy.CertificateNotAccepted, SetupCopy.ServerNotRecognised, SetupCopy.ConnectionNotSetUp];
        h.Expect(three.Distinct().Count() == 3 && three.All(text => !text.Contains("internet connection", StringComparison.Ordinal) && text.Contains("Please tell the school and show them this message.", StringComparison.Ordinal)), "the three are three sentences, each sending the parent to the school with the message, none to their internet connection, which works in all three");
        DeviceAnswer[] refusals = [DeviceAnswer.CertificateRefused, DeviceAnswer.ServerNotRecognised, DeviceAnswer.ConnectionNotSetUp];
        h.Expect(refusals.Select(SetupCopy.ForAnswer).SequenceEqual(three) && !refusals.Any(answer => SetupCopy.ForAnswer(answer).Contains(SetupCopy.NothingSetUpYet, StringComparison.Ordinal)), "after a code is redeemed the same three are said without saying nothing has been set up, which would no longer be true");

        // @ac(W35-S22-AC10) @ac(W55-S2-AC1) No answer in time: the enrolment's own wait runs out, and that is said in the Mac's words for a
        // server that has not answered (W15-S1-AC1), never as one that could not be reached, and never as one that was, because a wait that ran
        // out shows neither (W54-S7-AC6). The listener takes the connection into its queue and nothing ever answers it.
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        try
        {
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            EnrolmentResult quiet = Redeem(roots, new CredentialStore(Path.Combine(folder, "told-quiet", "credential")), (_, cancel) => TestHttpsServer.Open(port, cancel), Code, out List<string> quietSaid, wait: TimeSpan.FromSeconds(2));
            watch.Stop();
            h.Expect(quiet.Outcome == EnrolmentOutcome.TimedOut && SetupCopy.ForEnrolment(quiet) == $"{SetupCopy.ServerTimedOut} {SetupCopy.CodeMayBeUsed}", $"no answer in time: said as that, in the Mac's words ({quiet.Outcome})");
            h.Equal(SetupCopy.ServerTimedOut, "The school's server has not answered in time. It may be busy, or this computer may not be able to reach it just now. Check that this computer is online, wait a few minutes and try again. If it keeps happening, tell the school.", "word for word as the Mac says it: it claims neither that the server was reached nor that it could not be (W55-S2-AC1)");
            h.Expect(!SetupCopy.ForEnrolment(quiet).Contains(SetupCopy.NothingSetUpYet, StringComparison.Ordinal), "and never that nothing has been set up, since the server may have taken the code before its answer was lost");
            h.Expect(watch.Elapsed < TimeSpan.FromSeconds(10) && quietSaid.Any(line => line.Contains("did not answer the enrolment in time", StringComparison.Ordinal)), $"once the wait has run out, and said so in the log ({watch.Elapsed.TotalSeconds:0.0} s)");
            h.Expect(SetupCopy.ForEnrolment(quiet) != SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Unreachable)) && SetupCopy.ForAnswer(DeviceAnswer.TimedOut) == SetupCopy.ServerTimedOut, "and it is not the sentence for a server that could not be reached, before a code or after it");
            var stored = new CredentialStore(Path.Combine(folder, "told-quiet-device", "credential"));
            stored.Save(roots, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
            using var quietHttp = new HttpClient(AgentConnections.Handler(roots, null, (_, cancel) => TestHttpsServer.Open(port, cancel), new HandshakeVerdicts()));
            h.Expect(new DeviceClient(roots, stored, quietHttp) { Wait = TimeSpan.FromSeconds(2) }.StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.TimedOut, "and setup's own calls after the code are told apart the same way");
        }
        finally
        {
            silent.Stop();
        }

#if TOESIG_DEVELOPMENT
        // A chain trusted through the dev stack's anchor whose key no pin names: a server that is not the one this copy was set up for.
        LaunchConfiguration otherPin = Configure([Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("another key")))], authority.WriteRoot(folder));
        EnrolmentResult pin = Redeem(otherPin, new CredentialStore(Path.Combine(folder, "told-pin", "credential")), server.Connect, Code, out _);
        h.Expect(pin.Outcome == EnrolmentOutcome.ServerNotRecognised && SetupCopy.ForEnrolment(pin) == $"{SetupCopy.ServerNotRecognised} {SetupCopy.NothingSetUpYet}", $"a valid certificate whose key no pin names: not the server this copy was set up for, in the Mac's words ({pin.Outcome})");

        // Setup's own calls after the code, with the computer's credential: the same three told apart, and the verdict forgotten between
        // calls, so a refusal before never names the next failure.
        var store = new CredentialStore(Path.Combine(folder, "told-device", "credential"));
        store.Save(otherPin, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var verdicts = new HandshakeVerdicts();
        using (var http = new HttpClient(AgentConnections.Handler(otherPin, null, server.Connect, verdicts)))
        {
            h.Expect(new DeviceClient(otherPin, store, http, null, verdicts).StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.ServerNotRecognised, "setup's own call to a valid server whose key no pin names: not the server this copy was set up for");
        }

        using (var http = new HttpClient(AgentConnections.Handler(otherPin, null, toPlain, verdicts)))
        {
            h.Expect(new DeviceClient(otherPin, store, http, null, verdicts).StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.ConnectionNotSetUp, "and the next, to a server that answers in plain HTTP, is the connection not set up, never the refusal before it");
        }
#endif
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

        EnrolmentResult untrusted = Redeem(where, store, server.Connect, Code, out List<string> said);
        h.Expect(untrusted.Outcome == EnrolmentOutcome.CertificateRefused && server.Requests.Count == 0, "a server whose chain this computer does not trust is refused at the handshake, however its pin matches, and is sent no request");
        h.Expect(said.Any(line => line.Contains("could not be made secure (CertificateNotAccepted)", StringComparison.Ordinal)), "saying so in the log");
        h.Expect(store.Load(where, out _, out _) == CredentialState.None, "and nothing is kept");

        int closed = new Uri(TestFileServer.Nowhere()).Port;
        h.Expect(Redeem(where, store, (_, cancel) => TestHttpsServer.Open(closed, cancel), Code, out _).Outcome == EnrolmentOutcome.Unreachable, "a server that cannot be reached is told apart from one that refused");

        // A server that takes the connection and drops it before any handshake: unreachable, never mistaken for an untrusted one.
        var dropping = new TcpListener(IPAddress.Loopback, 0);
        dropping.Start();
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using TcpClient dropped = await dropping.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (Exception error) when (error is SocketException or ObjectDisposedException)
                {
                    // Stopped before anything connected.
                }
            });
            int port = ((IPEndPoint)dropping.LocalEndpoint).Port;
            // Reached, and the handshake ended below the agent's own check: the connection not set up, in the Mac's words, never a refusal of
            // a certificate nobody sent (W35-S22-AC11). Until W35-S22 this was said as a server that could not be reached.
            EnrolmentResult dropped = Redeem(where, store, (_, cancel) => TestHttpsServer.Open(port, cancel), Code, out _);
            h.Expect(dropped.Outcome == EnrolmentOutcome.ConnectionNotSetUp, $"and so is a server that drops the connection during the handshake: reached, the connection not set up, which is no refusal of its certificate ({dropped.Outcome})");
        }
        finally
        {
            dropping.Stop();
        }
    }

#if TOESIG_DEVELOPMENT
    private static void Redeemed(Harness h, string folder)
    {
        h.Section("a code redeemed over the pinned connection, and the credential kept with its device (development build, its trust anchor)");

        using var authority = new TestAuthority();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        Guid device = Guid.NewGuid();
        string credential = Base64Url.EncodeToString(secret);
        _credentials.Add(credential);
        string answer = Encoding.UTF8.GetString(Answer(device, credential, again: false));
        using var server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, answer));
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "redeemed", "credential"));

        EnrolmentResult result = Redeem(where, store, server.Connect, "abcd-efgh", out _);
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

        using var again = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(device, credential, again: true))));
        h.Expect(Redeem(where, store, again.Connect, Code, out _).ReEnrolled, "a computer the server enrolled again is told so");

        using var malformed = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, Encoding.UTF8.GetString(Answer(Guid.NewGuid(), credential + "=", again: false))));
        var fresh = new CredentialStore(Path.Combine(folder, "malformed", "credential"));
        h.Expect(Redeem(where, fresh, malformed.Connect, Code, out _).Outcome == EnrolmentOutcome.Malformed && fresh.Load(where, out _, out _) == CredentialState.None, "a 201 whose credential is not in its one spelling keeps nothing");

        // The most of an answer the agent reads is 64 KiB: an answer padded to exactly that is read, one byte more is not.
        using var full = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, answer.PadRight(64 * 1024)));
        h.Expect(Redeem(where, new CredentialStore(Path.Combine(folder, "full", "credential")), full.Connect, Code, out _).Outcome == EnrolmentOutcome.Enrolled, "an answer of exactly 64 KiB is read");
        using var enormous = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, answer.PadRight((64 * 1024) + 1)));
        var large = new CredentialStore(Path.Combine(folder, "enormous", "credential"));
        h.Expect(Redeem(where, large, enormous.Connect, Code, out _).Outcome == EnrolmentOutcome.Malformed && large.Load(where, out _, out _) == CredentialState.None, "and one byte more is not read to its end, and keeps nothing");

        string blocked = Path.Combine(folder, "blocked", "credential");
        Directory.CreateDirectory(blocked);
        h.Expect(Redeem(where, new CredentialStore(blocked), server.Connect, Code, out List<string> refused).Outcome == EnrolmentOutcome.NotKept && refused.Any(line => line.Contains("could not be kept (UnauthorizedAccessException)", StringComparison.Ordinal)), "a credential that cannot be kept, with a folder where its file should be, is said plainly, since the server returns it once");
        string aFile = Path.Combine(folder, "a-file");
        File.WriteAllText(aFile, "");
        h.Expect(Redeem(where, new CredentialStore(Path.Combine(aFile, "credential")), server.Connect, Code, out List<string> failed).Outcome == EnrolmentOutcome.NotKept && failed.Any(line => line.Contains("could not be kept (IOException)", StringComparison.Ordinal)), "and so is one whose folder is a file");

        LaunchConfiguration otherPin = Configure([Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("another key")))], authority.WriteRoot(folder));
        using var pinned = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        h.Expect(Redeem(otherPin, new CredentialStore(Path.Combine(folder, "other-pin", "credential")), pinned.Connect, Code, out List<string> unpinned).Outcome == EnrolmentOutcome.ServerNotRecognised && pinned.Requests.Count == 0 && unpinned.Any(line => line.Contains("not the pinned one", StringComparison.Ordinal)), "a server whose chain is trusted but whose key no pin names is refused, sent nothing, and said to be no pinned server");
    }

    private static void Refusals(Harness h, string folder)
    {
        h.Section("each refusal by its kind, each other answer by its status, and a redirect never followed (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure([TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "refusals", "credential"));
        ServedAnswer next = new(400, "{}");
        using var answering = new TestHttpsServer(authority.Server, _ => next);
        EnrolmentResult Given(ServedAnswer answer, out List<string> said)
        {
            next = answer;
            return Redeem(where, store, answering.Connect, Code, out said);
        }

        foreach (string reason in EnrolmentClient.ToldApart)
        {
            EnrolmentResult told = Given(new ServedAnswer(400, $"{{\"error\":\"enrolment_failed\",\"message\":\"m\",\"reason\":\"{reason}\"}}"), out _);
            h.Expect(told.Outcome == EnrolmentOutcome.Refused && told.Reason == reason, $"the refusal {reason} reaches setup by its reason");
        }

        h.Expect(Given(new ServedAnswer(400, "{\"error\":\"enrolment_failed\",\"message\":\"m\"}"), out _) is { Outcome: EnrolmentOutcome.NotAccepted, Reason: null }, "a refusal with no reason is the one plain refusal");
        h.Expect(Given(new ServedAnswer(400, "{\"error\":\"enrolment_failed\",\"message\":\"m\",\"reason\":\"something_newer\"}"), out _) is { Outcome: EnrolmentOutcome.NotAccepted, Reason: null }, "and so is one whose reason the agent does not know");
        h.Expect(Given(new ServedAnswer(429, "{}"), out _).Outcome == EnrolmentOutcome.TooManyTries, "too many tries asks the parent to wait");
        h.Expect(_serverFailures.All(status => Given(new ServedAnswer(status, "{}"), out _).Outcome == EnrolmentOutcome.ServerError), "a failure of the server's own, 500 to 599, is told apart from a refusal");
        h.Expect(_redirects.All(status => Given(new ServedAnswer(status, ""), out _).Outcome == EnrolmentOutcome.Redirected), "any answer from 300 to 399 is a redirect, never followed");

        // Answers the server never gives a well-formed enrolment: the agent's own mistake, never a refusal of the code.
        h.Expect(Given(new ServedAnswer(400, "{\"error\":\"invalid_request\"}"), out List<string> invalid).Outcome == EnrolmentOutcome.ProtocolError && invalid.Any(line => line.Contains("an unexpected answer (400)", StringComparison.Ordinal)), "the server finding the request itself malformed is the agent's own mistake, logged by its status");
        h.Expect(Given(new ServedAnswer(400, "{\"error\":\"other\",\"reason\":\"machine_already_enrolled\"}"), out _).Outcome == EnrolmentOutcome.ProtocolError, "a reason the server tells apart counts only on its refusal of a code");
        h.Expect(Given(new ServedAnswer(409, "{\"error\":\"enrolment_failed\",\"reason\":\"machine_already_enrolled\"}"), out _).Outcome == EnrolmentOutcome.ProtocolError, "and only with the status 400");
        string answer = Encoding.UTF8.GetString(Answer(Guid.NewGuid(), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)), again: false));
        h.Expect(_neverGiven.All(status => Given(new ServedAnswer(status, answer), out _).Outcome == EnrolmentOutcome.ProtocolError), "and any other status, a well-formed answer under 200 or 202 among them, enrols nothing");

        using var elsewhere = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, "{}"));
        using var redirecting = new TestHttpsServer(authority.Server, _ => new ServedAnswer(307, "", Location: "https://api.example.invalid:8443/api/enrol/redeem"));
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> route = (context, cancel) =>
            TestHttpsServer.Open(context.DnsEndPoint.Port == 8443 ? elsewhere.Port : redirecting.Port, cancel);
        h.Expect(Redeem(where, store, route, Code, out List<string> redirected).Outcome == EnrolmentOutcome.Redirected && elsewhere.Connections == 0, "a redirect is never followed: where it points is never reached, so the code goes nowhere else");
        h.Expect(redirected.Any(line => line.Contains("redirect (307)", StringComparison.Ordinal)), "and the log names the redirect by its status");
        h.Expect(store.Load(where, out _, out _) == CredentialState.None, "none of these keeps anything");
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
#endif

    private static LaunchConfiguration Configure(IReadOnlyList<string> pins, string? anchor) =>
        LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant, [.. pins], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    // One enrolment through the agent's own handler; what it logged goes to the suite's log and is handed back.
    private static EnrolmentResult Redeem(
        LaunchConfiguration where,
        CredentialStore store,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect,
        string code,
        out List<string> said,
        TimeSpan? wait = null)
    {
        var lines = new List<string>();
        void Log(string line)
        {
            lines.Add(line);
            _said.Add(line);
        }

        // As setup makes it: the handler's check and the client share their verdicts (W35-S22-AC11).
        var verdicts = new HandshakeVerdicts();
        using var http = new HttpClient(AgentConnections.Handler(where, Log, connect, verdicts));
        EnrolmentClient client = wait is { } shorter
            ? new(where, store, http, Version, Log, verdicts) { Wait = shorter }
            : new(where, store, http, Version, Log, verdicts);
        EnrolmentResult result = client.RedeemAsync(code).GetAwaiter().GetResult();
        said = lines;
        return result;
    }

    private static byte[] Answer(Guid device, string credential, bool again) =>
        Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",\"credential\":\"{credential}\",\"reEnrolled\":{(again ? "true" : "false")}}}");
}
