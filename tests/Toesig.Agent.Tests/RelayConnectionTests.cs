using System.Buffers.Text;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC1) @ac(W35-S3-AC5) The connection to the relay (ADR-0079 decision 8), against a relay inside the test under the
/// reserved name. No connection is opened without a credential the store gives for this configuration: a computer not enrolled, and
/// a configuration whose relay or server was repointed after enrolment, send nothing at all (W35-S3-AC5's half that the store could
/// not show). With one, the upgrade carries the credential as a bearer token to the relay's address; the relay greets first and the
/// agent answers with a hello that meets the schema copy, naming the tenant and the device the store kept; a second greeting is
/// ignored; a greeting that fails the schema is refused and never answered; an unknown kind of message is ignored and counted; and
/// what passes after the greeting reaches the agent's handlers. A redirect or a refusal of the upgrade is never followed, and the log
/// never holds the credential. The live half, against the dev stack, needs virtualisation.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RelayConnectionTests
{
    private const string Version = "0.1.0";
    private const string Greeting = "{\"type\":\"serverHello\",\"protocolVersion\":\"1.16\",\"nonce\":\"abcdefghijklmnop0123\",\"serverTime\":\"2026-12-02T10:00:00Z\",\"heartbeatSeconds\":15,\"graceSeconds\":45,\"updateAvailable\":false}";
    private static readonly Guid _tenant = Guid.NewGuid();

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-relay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            NothingSent(h, folder);
#if TOESIG_DEVELOPMENT
            Greeted(h, folder);
            Messages(h, folder);
            Refusals(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void NothingSent(Harness h, string folder)
    {
        h.Section("no connection without a credential for this configuration (W35-S3-AC5)");

        using var authority = new TestAuthority();
        using var relay = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: (_, _) => Task.CompletedTask);
        LaunchConfiguration where = Configure(authority, anchor: null);
        var store = new CredentialStore(Path.Combine(folder, "nothing-sent", "credential"));

        h.Expect(Run(where, store, relay, out _).End == RelayEnd.NotEnrolled && relay.Connections == 0, "a computer not enrolled opens no connection to the relay");

        byte[] secret = RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);
        LaunchConfiguration otherRelay = Configure(authority, anchor: null, relay: "wss://" + TestAuthority.Host + ":8443/ws");
        LaunchConfiguration otherServer = Configure(authority, anchor: null, server: "https://" + TestAuthority.Host + ":8443");
        h.Expect(Run(otherRelay, store, relay, out List<string> said).End == RelayEnd.ForOtherDestinations && relay.Connections == 0, "a configuration whose relay was repointed after enrolment sends nothing: no connection is even opened");
        h.Expect(Run(otherServer, store, relay, out _).End == RelayEnd.ForOtherDestinations && relay.Connections == 0, "and nor does one whose server was repointed");
        h.Expect(said.Any(line => line.Contains("needs enrolling again", StringComparison.Ordinal)), "saying the computer needs enrolling again");

        h.Expect(Run(where, store, relay, out List<string> refused).End == RelayEnd.CertificateRefused && relay.Requests.Count == 0, "a relay whose chain this computer does not trust is refused at the handshake, and is sent no request, so the credential never leaves");
        h.Expect(refused.Any(line => line.Contains("could not be trusted", StringComparison.Ordinal)) && !Mentions(said.Concat(refused), secret), "saying so, and the log never holds the credential");
    }

#if TOESIG_DEVELOPMENT
    private static void Greeted(Harness h, string folder)
    {
        h.Section("the relay greets first and the agent answers it (W35-S2-AC1, development build)");

        using var authority = new TestAuthority();
        string? hello = null;
        string? second = null;
        using var relay = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            hello = await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, Greeting);
            second = await CloseAfter(socket, TimeSpan.FromMilliseconds(500), (WebSocketCloseStatus)4003, "identity mismatch");
        });
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "greeted", "credential"));
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        Guid device = Guid.NewGuid();
        store.Save(where, device, secret);

        RelayResult result = Run(where, store, relay, out List<string> said, out RelayConnection connection);
        ServedRequest? upgrade = relay.Requests.SingleOrDefault();
        h.Expect(upgrade is { Method: "GET", Path: "/ws" }, "the connection is the relay's own address");
        h.Expect(upgrade is not null && upgrade.Headers.TryGetValue("Authorization", out string? bearer) && bearer == "Bearer " + Base64Url.EncodeToString(secret), "carrying the credential as a bearer token, in the one spelling it travels in");

        using JsonDocument greeting = JsonDocument.Parse(hello ?? "{}");
        JsonElement sent = greeting.RootElement;
        h.Expect(hello is not null && ProtocolSchema.Embedded.Messages["AgentHello"].Validate(sent) is null, "the agent answers the greeting with a hello that meets the schema copy, checked here apart from the agent's own check");
        h.Expect(Field(sent, "tenantId") == _tenant.ToString("D") && Field(sent, "deviceId") == device.ToString("D"), "naming the configuration's tenant and the device the store kept");
        h.Expect(Field(sent, "protocolVersion") == ProtocolVersion.Current && Field(sent, "agentVersion") == Version && Field(sent, "platform") == "windows", "with the protocol version, the agent's version and the platform");
        h.Expect(Field(sent, "signatureStatus") == "unknown" && sent.TryGetProperty("activeMembershipId", out JsonElement held) && held.ValueKind == JsonValueKind.Null, "the signature unknown and no membership held, since a start holds nothing");
        h.Expect(second is null && connection.Greeted, "a second greeting on one connection is ignored, never answered with a second hello");
        h.Expect(said.Any(line => line.Contains("a second time", StringComparison.Ordinal)), "and said once in the log");
        h.Expect(result is { End: RelayEnd.Closed, CloseStatus: 4003, CloseReason: "identity mismatch" }, $"when the relay closes, the agent reports its status and reason ({result.End} {result.CloseStatus})");
        h.Expect(!Mentions(said, secret), "and the log never holds the credential");
    }

    private static void Messages(Harness h, string folder)
    {
        h.Section("every message checked before anything acts on it (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "messages", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        string? answered = null;
        using (var malformed = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting.Replace("\"nonce\":\"abcdefghijklmnop0123\",", "", StringComparison.Ordinal));
            answered = await CloseAfter(socket, TimeSpan.FromMilliseconds(800), WebSocketCloseStatus.NormalClosure, null);
        }))
        {
            RelayResult result = Run(where, store, malformed, out List<string> said, out RelayConnection connection);
            h.Expect(answered is null && !connection.Greeted && connection.Inbound.Refused == 1, "a greeting that fails the schema is refused and never answered");
            h.Expect(said.Any(line => line.Contains("refused and not acted on", StringComparison.Ordinal)) && result.End == RelayEnd.Closed, "saying so");
        }

        var received = new List<string>();
        string? helloAfterNewer = null;
        using (var newer = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, "{\"type\":\"heartbeatAck\",\"sequence\":1,\"lock\":null}");
            await Send(socket, "{\"type\":\"somethingNewer\",\"detail\":1}");
            await Send(socket, Greeting);
            helloAfterNewer = await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, "{\"type\":\"heartbeatAck\",\"sequence\":2,\"lock\":null}");
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"heartbeatAck\",\"sequence\":3,\"lock\":null}"), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
            await Task.Delay(300);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            RelayResult result = Run(where, store, newer, out List<string> said, out RelayConnection connection, onReceived: message => received.Add(message.Body.GetRawText()));
            h.Expect(helloAfterNewer is not null && connection.Inbound.UnknownTypes == 1, "a kind of message from a newer relay is ignored and counted, and the connection goes on");
            h.Expect(said.Any(line => line.Contains("before its greeting", StringComparison.Ordinal)), "a message before the greeting is not acted on");
            h.Expect(received.Count == 1 && received[0].Contains("\"sequence\":2", StringComparison.Ordinal), "while one after it that passes the schema reaches the agent's handlers");
            h.Expect(said.Any(line => line.Contains("binary message", StringComparison.Ordinal)), "and a binary message, which the relay never sends the agent, is not acted on, though it holds a message that would pass");
            h.Expect(result.End == RelayEnd.Closed, "and the relay's close ends the connection");
        }

        string? unsent = null;
        using (var greeting = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            unsent = await CloseAfter(socket, TimeSpan.FromMilliseconds(800), WebSocketCloseStatus.NormalClosure, null);
        }))
        {
            Run(where, store, greeting.Connect, out List<string> said, out RelayConnection connection, agentVersion: "");
            h.Expect(unsent is null && !connection.Greeted && said.Any(line => line.Contains("does not meet the schema", StringComparison.Ordinal)), "a hello of the agent's own that fails the schema, here with no version, is never sent");
        }

        using (var enormous = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, new string('x', InboundMessages.MaximumBytes + 1));
            await Receive(socket, TimeSpan.FromSeconds(5));
        }))
        {
            h.Expect(Run(where, store, enormous, out _).End == RelayEnd.MessageTooLarge, "a message larger than any the agent takes ends the connection, read no further");
        }
    }

    private static void Refusals(Harness h, string folder)
    {
        h.Section("an upgrade redirected or refused is never followed (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "refusals", "credential"));
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);

        using var elsewhere = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: (_, _) => Task.CompletedTask);
        using var redirecting = new TestHttpsServer(authority.Server, _ => new ServedAnswer(302, "", Location: "wss://api.example.invalid:8443/ws"));
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> route = (context, cancel) =>
            TestHttpsServer.Open(context.DnsEndPoint.Port == 8443 ? elsewhere.Port : redirecting.Port, cancel);
        RelayResult redirected = Run(where, store, route, out List<string> said, out _);
        h.Expect(redirected is { End: RelayEnd.Redirected, UpgradeStatus: 302 } && elsewhere.Connections == 0, "a redirect is never followed: where it points is never reached, so the credential goes nowhere else");

        using var refusing = new TestHttpsServer(authority.Server, _ => new ServedAnswer(401, "{}"));
        RelayResult refused = Run(where, store, refusing.Connect, out List<string> said2, out _);
        h.Expect(refused is { End: RelayEnd.Refused, UpgradeStatus: 401 }, "a refusal of the upgrade is told apart by its status");
        h.Expect(!Mentions(said.Concat(said2), secret), "and the log holds the credential in neither");
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
#endif

    private static LaunchConfiguration Configure(TestAuthority authority, string? anchor, string? server = null, string? relay = null) =>
        LaunchConfiguration.Create(server ?? "https://" + TestAuthority.Host, relay ?? "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    private static RelayResult Run(LaunchConfiguration where, CredentialStore store, TestHttpsServer relay, out List<string> said) =>
        Run(where, store, relay.Connect, out said, out _);

    private static RelayResult Run(LaunchConfiguration where, CredentialStore store, TestHttpsServer relay, out List<string> said, out RelayConnection connection, Action<AcceptedMessage>? onReceived = null) =>
        Run(where, store, relay.Connect, out said, out connection, onReceived);

    // One connection through the agent's own handler, given twenty seconds at most, so a connection that never ends fails the test.
    private static RelayResult Run(
        LaunchConfiguration where,
        CredentialStore store,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect,
        out List<string> said,
        out RelayConnection connection,
        Action<AcceptedMessage>? onReceived = null,
        string agentVersion = Version)
    {
        var lines = new List<string>();
        connection = new RelayConnection(where, store, agentVersion, lines.Add, connect);
        if (onReceived is not null)
        {
            connection.Received += onReceived;
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        RelayResult result = connection.RunAsync(limit.Token).GetAwaiter().GetResult();
        said = lines;
        return result;
    }

    private static Task Send(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

    // After a pause, the relay's end closes, and whatever text the agent sent before answering the close is given back (null for none).
    // A receive cancelled by a timeout would abort the socket instead, so waiting for nothing is done by pausing, never by timing out.
    private static async Task<string?> CloseAfter(WebSocket socket, TimeSpan pause, WebSocketCloseStatus status, string? reason)
    {
        await Task.Delay(pause);
        await socket.CloseOutputAsync(status, reason, CancellationToken.None);
        return await Receive(socket, TimeSpan.FromSeconds(5));
    }

    // The next text message, or null when none comes in time or the socket closes.
    private static async Task<string?> Receive(WebSocket socket, TimeSpan wait)
    {
        using var limit = new CancellationTokenSource(wait);
        var message = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        try
        {
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(chunk, limit.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                message.Write(chunk, 0, received.Count);
            }
            while (!received.EndOfMessage);
            return Encoding.UTF8.GetString(message.ToArray());
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException)
        {
            return null;
        }
    }

    private static bool Mentions(IEnumerable<string> lines, byte[] secret)
    {
        string spelled = Base64Url.EncodeToString(secret);
        return lines.Any(line => line.Contains(spelled, StringComparison.Ordinal));
    }
}
