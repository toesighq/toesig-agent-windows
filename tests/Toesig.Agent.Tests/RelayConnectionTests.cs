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
/// @ac(W35-S2-AC1) @ac(W35-S3-AC5) @ac(W35-S4-AC8) The connection to the relay (ADR-0079 decision 8), against a relay inside the test under the
/// reserved name. No connection is opened without a credential the store gives for this configuration: a computer not enrolled, and
/// a configuration whose relay or server was repointed after enrolment, send nothing at all (W35-S3-AC5's half that the store could
/// not show). With one, the upgrade carries the credential as a bearer token to the relay's address; the relay greets first and the
/// agent answers with a hello that meets the schema copy, naming the tenant and the device the store kept; a second greeting is
/// ignored; each run starts afresh; a message that fails the schema is refused and never acted on, and an unknown kind is ignored and
/// counted; what passes after the greeting reaches the agent's handlers, and a handler that fails does not end the connection. A
/// redirect or a refusal of the upgrade is never followed, a stop sends the relay a close, and the log never holds the credential.
/// The live half, against the dev stack, needs virtualisation.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RelayConnectionTests
{
    private const string Version = "0.1.0";
    private const string Greeting = "{\"type\":\"serverHello\",\"protocolVersion\":\"1.16\",\"nonce\":\"abcdefghijklmnop0123\",\"serverTime\":\"2026-12-02T10:00:00Z\",\"heartbeatSeconds\":15,\"graceSeconds\":45,\"updateAvailable\":false}";
    private const string Ack = "{\"type\":\"heartbeatAck\",\"sequence\":1,\"lock\":null}";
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
            Ending(h, folder);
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

        h.Expect(Run(where, store, relay.Connect, out _).End == RelayEnd.NotEnrolled && relay.Connections == 0, "a computer not enrolled opens no connection to the relay");

        byte[] secret = RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);
        LaunchConfiguration otherRelay = Configure(authority, anchor: null, relay: "wss://" + TestAuthority.Host + ":8443/ws");
        LaunchConfiguration otherServer = Configure(authority, anchor: null, server: "https://" + TestAuthority.Host + ":8443");
        h.Expect(Run(otherRelay, store, relay.Connect, out List<string> said).End == RelayEnd.ForOtherDestinations && relay.Connections == 0, "a configuration whose relay was repointed after enrolment sends nothing: no connection is even opened");
        h.Expect(Run(otherServer, store, relay.Connect, out _).End == RelayEnd.ForOtherDestinations && relay.Connections == 0, "and nor does one whose server was repointed");
        h.Expect(said.Any(line => line.Contains("needs enrolling again", StringComparison.Ordinal)), "saying the computer needs enrolling again");

        h.Expect(Run(where, store, relay.Connect, out List<string> refused).End == RelayEnd.CertificateRefused && relay.Requests.Count == 0, "a relay whose chain this computer does not trust is refused at the handshake, and is sent no request, so the credential never leaves");
        h.Expect(refused.Any(line => line.Contains("could not be trusted", StringComparison.Ordinal)) && !Mentions(said.Concat(refused), secret), "saying so, and the log never holds the credential");

        // @ac(W35-S22-AC10) And the other way about (W26-S3-AC5): a refusal for trust is never written as a connection that closed or broke,
        // since none was made.
        h.Expect(!refused.Any(line => line.Contains("closed the connection", StringComparison.Ordinal) || line.Contains("broke", StringComparison.Ordinal)), "a refusal for trust is written as that, never as a connection closed or broken (W35-S22-AC10, as W26-S3-AC5)");

        int closed = new Uri(TestFileServer.Nowhere()).Port;
        h.Expect(Run(where, store, (_, cancel) => TestHttpsServer.Open(closed, cancel), out _).End == RelayEnd.Unreachable, "a relay with nothing listening is unreachable");
    }

#if TOESIG_DEVELOPMENT
    private static void Greeted(Harness h, string folder)
    {
        h.Section("the relay greets first and the agent answers it, once (W35-S2-AC1, development build)");

        using var authority = new TestAuthority();
        string? hello = null;
        string? more = null;
        using var relay = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            hello = await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, Greeting);
            await Send(socket, Greeting);
            more = await CloseAfter(socket, TimeSpan.FromMilliseconds(500), (WebSocketCloseStatus)4003, "identity mismatch");
        });
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "greeted", "credential"));
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        Guid device = Guid.NewGuid();
        store.Save(where, device, secret);

        RelayResult result = Run(where, store, relay.Connect, out List<string> said, out RelayConnection connection);
        ServedRequest? upgrade = relay.Requests.SingleOrDefault();
        h.Expect(upgrade is { Method: "GET", Path: "/ws" }, "the connection is the relay's own address");
        h.Expect(upgrade is not null && upgrade.Headers.TryGetValue("Authorization", out string? bearer) && bearer == "Bearer " + Base64Url.EncodeToString(secret), "carrying the credential as a bearer token, in the one spelling it travels in");

        using JsonDocument greeting = JsonDocument.Parse(hello ?? "{}");
        JsonElement sent = greeting.RootElement;
        h.Expect(hello is not null && ProtocolSchema.Embedded.Messages["AgentHello"].Validate(sent) is null, "the agent answers the greeting with a hello that meets the schema copy, checked here apart from the agent's own check");
        h.Expect(Field(sent, "tenantId") == _tenant.ToString("D") && Field(sent, "deviceId") == device.ToString("D"), "naming the configuration's tenant and the device the store kept");
        h.Expect(Field(sent, "protocolVersion") == ProtocolVersion.Current && Field(sent, "agentVersion") == Version && Field(sent, "platform") == "windows", "with the protocol version, the agent's version and the platform");
        h.Expect(Field(sent, "signatureStatus") == "unknown" && IsNull(sent, "activeMembershipId") && IsNull(sent, "activeExamSessionId"), "the signature unknown and no membership or exam held, since a start holds nothing");
        h.Expect(Field(sent, "screenPermission") == "unknown", "the screen permission unknown, since this agent cannot capture yet, so it cannot be admitted (ADR-0081)");
        h.Expect(Field(sent, "distributionTier") == "DEVELOPER", "and the distribution tier its build gives, a developer's for a build that names none");
        h.Expect(more is null && connection.Greeted && connection.Greeting is { } kept && kept.GetProperty("heartbeatSeconds").GetInt32() == 15, "a second and a third greeting are ignored, never answered, and the first is kept for the heartbeat");
        h.Expect(said.Count(line => line.Contains("a second time", StringComparison.Ordinal)) == 1, "said once in the log, however many come");
        h.Expect(!connection.Connected, "and with the connection ended, it is no longer connected, though it was greeted: the icon never says connected over a connection that is gone (W35-S6-AC4)");
        h.Expect(result is { End: RelayEnd.Closed, CloseStatus: 4003, CloseReason: "identity mismatch" }, $"when the relay closes, the agent reports its status and reason ({result.End} {result.CloseStatus})");
        h.Expect(!Mentions(said, secret), "and the log never holds the credential");

        // The same connection run again: nothing the first run saw is carried into the second.
        var hellos = new List<string>();
        using var twice = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            if (await Receive(socket, TimeSpan.FromSeconds(5)) is { } answer)
            {
                lock (hellos)
                {
                    hellos.Add(answer);
                }
            }

            await Send(socket, Greeting);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        });
        var againSaid = new List<string>();
        var again = new RelayConnection(where, store, Version, line =>
        {
            lock (againSaid)
            {
                againSaid.Add(line);
            }
        }, twice.Connect);
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            again.RunAsync(limit.Token).GetAwaiter().GetResult();
            again.RunAsync(limit.Token).GetAwaiter().GetResult();
        }

        h.Expect(hellos.Count == 2, "a connection run twice answers each run's greeting, so a reconnect starts afresh");
        h.Expect(againSaid.Count(line => line.Contains("a second time", StringComparison.Ordinal)) == 2, "and each run says once of its own second greeting, nothing carried over");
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
            RelayResult result = Run(where, store, malformed.Connect, out List<string> said, out RelayConnection connection);
            h.Expect(answered is null && !connection.Greeted && connection.Inbound.Refused == 1, "a greeting that fails the schema is refused and never answered");
            h.Expect(said.Any(line => line.Contains("refused and not acted on", StringComparison.Ordinal)) && result.End == RelayEnd.Closed, "saying so");
        }

        var received = new List<string>();
        string? helloAfterNewer = null;
        using (var newer = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Ack);
            await Send(socket, Ack);
            await Send(socket, "{\"type\":\"somethingNewer\",\"detail\":1}");
            await Send(socket, Greeting);
            helloAfterNewer = await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, Ack.Replace("\"sequence\":1", "\"sequence\":2", StringComparison.Ordinal));
            await Send(socket, "{\"type\":\"heartbeatAck\",\"sequence\":3}");
            await socket.SendAsync(Encoding.UTF8.GetBytes(Ack), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
            await socket.SendAsync(Encoding.UTF8.GetBytes(Ack), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            RelayResult result = Run(where, store, newer.Connect, out List<string> said, out RelayConnection connection, onReceived: message => received.Add(message.Body.GetRawText()));
            h.Expect(helloAfterNewer is not null && connection.Inbound.UnknownTypes == 1, "a kind of message from a newer relay is ignored and counted, and the connection goes on");
            h.Expect(said.Any(line => line.Contains("before its greeting", StringComparison.Ordinal)), "a message before the greeting is not acted on");
            h.Expect(received.Count == 1 && received[0].Contains("\"sequence\":2", StringComparison.Ordinal), "while one after it that passes the schema reaches the agent's handlers");
            h.Expect(connection.Inbound.Refused == 1 && said.Any(line => line.Contains("heartbeatAck message that fails its schema", StringComparison.Ordinal)), "and one after it that fails the schema is refused, never handed on");
            h.Expect(said.Any(line => line.Contains("binary message", StringComparison.Ordinal)), "and a binary message, which the relay never sends the agent, is not acted on, though it holds a message that would pass");
            h.Expect(said.Any(line => line.Contains("and 1 more early messages", StringComparison.Ordinal)) && said.Any(line => line.Contains("and 1 more binary messages", StringComparison.Ordinal)), "the second of each kind counted, and said once when the connection ends");
            h.Expect(result.End == RelayEnd.Closed, "and the relay's close ends the connection");
        }

        using (var flooding = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            for (int i = 0; i < 50; i++)
            {
                await Send(socket, "{\"type\":\"heartbeatAck\"}");
            }

            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            Run(where, store, flooding.Connect, out List<string> said, out RelayConnection connection);
            h.Expect(connection.Inbound.Refused == 50 && said.Count(line => line.Contains("refused and not acted on", StringComparison.Ordinal)) == 1 && said.Any(line => line.Contains("and 49 more refused messages", StringComparison.Ordinal)), "fifty refused messages make one line and a count, so a relay cannot flood the log");
        }

        var handled = new List<string>();
        using (var failing = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, Ack);
            await Send(socket, Ack.Replace("\"sequence\":1", "\"sequence\":2", StringComparison.Ordinal));
            await Send(socket, Ack.Replace("\"sequence\":1", "\"sequence\":3", StringComparison.Ordinal));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            RelayResult result = Run(where, store, failing.Connect, out List<string> said, out _, onReceived: message =>
            {
                handled.Add(message.Body.GetRawText());
                throw new InvalidOperationException("a handler's own fault");
            });
            h.Expect(handled.Count == 3 && result.End == RelayEnd.Closed && said.Count(line => line.Contains("handler for heartbeatAck failed (InvalidOperationException)", StringComparison.Ordinal)) == 1, "a handler that fails is logged by its kind, once, and the connection goes on to the next message");
            h.Expect(said.Any(line => line.Contains("and 2 more messages the agent's handlers failed on", StringComparison.Ordinal)), "the rest counted, so a failing handler cannot flood the log either");
        }

        int? capClose = null;
        using (var enormous = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, new string('x', InboundMessages.MaximumBytes + 1));
            await Receive(socket, TimeSpan.FromSeconds(5));
            capClose = (int?)socket.CloseStatus;
        }))
        {
            h.Expect(Run(where, store, enormous.Connect, out _).End == RelayEnd.MessageTooLarge && capClose == 1009, "a message larger than any the agent takes ends the connection with the status that says so, read no further");
        }

        var afterLargest = new List<string>();
        using (var largest = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await Send(socket, new string('x', InboundMessages.MaximumBytes));
            await Send(socket, Ack);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            RelayResult result = Run(where, store, largest.Connect, out _, out RelayConnection connection, onReceived: message => afterLargest.Add(message.Type));
            h.Expect(result.End == RelayEnd.Closed && connection.Inbound.Refused == 1 && afterLargest.Count == 1, "while one of exactly the largest size is read, refused by the check as no JSON, and the connection goes on");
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
    }

    private static void Ending(Harness h, string folder)
    {
        h.Section("how a connection ends (development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = Configure(authority, authority.WriteRoot(folder));
        var store = new CredentialStore(Path.Combine(folder, "ending", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        using var stop = new CancellationTokenSource();
        int? stopStatus = null;
        string? stopReason = null;
        using (var stopped = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await stop.CancelAsync();
            await Send(socket, Ack);
            await Receive(socket, TimeSpan.FromSeconds(5));
            (stopStatus, stopReason) = ((int?)socket.CloseStatus, socket.CloseStatusDescription);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }))
        {
            var duringStop = new List<string>();
            RelayResult result = Run(where, store, stopped.Connect, out _, out _, onReceived: message => duringStop.Add(message.Type), stop: stop);
            h.Expect(result.End == RelayEnd.Stopped && stopStatus == 1000 && stopReason == "stopped", "a stopped connection sends the relay a close, so the relay sees the agent leave rather than vanish");
            h.Expect(duringStop.Count == 0, "and a message still in flight once the stop is under way reaches no handler");
        }

        using (var dropping = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            socket.Abort();
        }))
        {
            h.Expect(Run(where, store, dropping.Connect, out List<string> broke).End == RelayEnd.Unreachable, "a connection that breaks is reported as such");

            // @ac(W35-S22-AC10) A disconnection and a trust note are different lines (W26-S3-AC5): the break is written as a break, and
            // nothing about trust, which was given.
            h.Expect(broke.Any(line => line.Contains("the connection to the relay broke", StringComparison.Ordinal)) && !broke.Any(line => line.Contains("trusted", StringComparison.Ordinal) || line.Contains("certificate", StringComparison.Ordinal)), "the break is written as a break, never as a note about trust (W35-S22-AC10, as W26-S3-AC5)");
        }

        using (var injecting = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "line one\nforged line", CancellationToken.None);
        }))
        {
            RelayResult result = Run(where, store, injecting.Connect, out List<string> said, out _);
            h.Expect(result.CloseReason == "line one?forged line" && !said.Any(line => line.Contains('\n', StringComparison.Ordinal)), "the relay's reason for a close is kept and logged as plain text, so it cannot forge a line of the log");
        }

        // A line separator and a direction override are not control characters, and could still break or disguise a line.
        string disguised = "a" + (char)0x2028 + "b" + (char)0x202E + "c";
        using (var disguising = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, disguised, CancellationToken.None);
        }))
        {
            h.Expect(Run(where, store, disguising.Connect, out _).CloseReason == "a?b?c", "and so are a line separator and a direction override, which are not control characters");
        }

        // A stop the relay never answers is given up on after a few seconds, never waited on for ever.
        using var silentStop = new CancellationTokenSource();
        using (var silent = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await silentStop.CancelAsync();
            await Task.Delay(TimeSpan.FromSeconds(15));
        }))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RelayResult result = Run(where, store, silent.Connect, out _, out _, stop: silentStop);
            h.Expect(result.End == RelayEnd.Stopped && clock.Elapsed < TimeSpan.FromSeconds(12), $"a stop the relay never answers ends after a few seconds all the same ({clock.Elapsed.TotalSeconds:F1} s)");
        }

        using (var early = new CancellationTokenSource())
        {
            early.Cancel();
            using var never = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: (_, _) => Task.CompletedTask);
            h.Expect(Run(where, store, never.Connect, out _, out _, stop: early).End == RelayEnd.Stopped, "and a stop before the connection is made stops it there");
        }

        // A connection runs once at a time: a second run while one is going is refused, never let loose on the first's state.
        using var holding = new CancellationTokenSource();
        using (var held = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            await Send(socket, Greeting);
            await Receive(socket, TimeSpan.FromSeconds(5));
            await Receive(socket, TimeSpan.FromSeconds(15));
        }))
        {
            var once = new RelayConnection(where, store, Version, null, held.Connect);
            Task<RelayResult> first = once.RunAsync(holding.Token);
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (!once.Greeted && waiting.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(20);
            }

            string? second = null;
            try
            {
                once.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException error)
            {
                second = error.Message;
            }

            h.Expect(once.Connected, "while the relay holds the connection, it is connected (W35-S6-AC4)");
            holding.Cancel();
            h.Expect(once.Greeted && second is not null && second.Contains("once at a time", StringComparison.Ordinal) && first.GetAwaiter().GetResult().End == RelayEnd.Stopped, "a second run while one is going is refused, and the first goes on until it is stopped");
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
        RelayResult redirected = Run(where, store, route, out List<string> said);
        h.Expect(redirected is { End: RelayEnd.Redirected, UpgradeStatus: 302 } && elsewhere.Connections == 0, "a redirect is never followed: where it points is never reached, so the credential goes nowhere else");

        using var refusing = new TestHttpsServer(authority.Server, _ => new ServedAnswer(401, "{}"));
        RelayResult refused = Run(where, store, refusing.Connect, out List<string> said2);
        using var busy = new TestHttpsServer(authority.Server, _ => new ServedAnswer(429, "{}"));
        RelayResult limited = Run(where, store, busy.Connect, out List<string> said3);
        h.Expect(refused is { End: RelayEnd.Refused, UpgradeStatus: 401 } && limited is { End: RelayEnd.Refused, UpgradeStatus: 429 }, "a refusal of the upgrade, the credential's or the rate limit's, is told apart by its status");
        h.Expect(!Mentions(said.Concat(said2).Concat(said3), secret), "and the log holds the credential in none of them");
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsNull(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Null;
#endif

    private static LaunchConfiguration Configure(TestAuthority authority, string? anchor, string? server = null, string? relay = null) =>
        LaunchConfiguration.Create(server ?? "https://" + TestAuthority.Host, relay ?? "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], anchor).Configuration
        ?? throw new InvalidOperationException("the test's configuration is refused");

    private static RelayResult Run(LaunchConfiguration where, CredentialStore store, Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect, out List<string> said) =>
        Run(where, store, connect, out said, out _);

    // One connection through the agent's own handler, given twenty seconds at most, so a connection that never ends fails the test.
    private static RelayResult Run(
        LaunchConfiguration where,
        CredentialStore store,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect,
        out List<string> said,
        out RelayConnection connection,
        Action<AcceptedMessage>? onReceived = null,
        string agentVersion = Version,
        CancellationTokenSource? stop = null)
    {
        var lines = new List<string>();
        connection = new RelayConnection(where, store, agentVersion, line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        }, connect);
        if (onReceived is not null)
        {
            connection.Received += onReceived;
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, stop?.Token ?? CancellationToken.None);
        RelayResult result = connection.RunAsync(either.Token).GetAwaiter().GetResult();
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

    // The next text message, or null when none comes in time or the socket closes. A beat is passed over: the agent beats at once with its
    // hello since W53-S1, and none of these tests is about the beat, which HeartbeatTests holds.
    private static async Task<string?> Receive(WebSocket socket, TimeSpan wait)
    {
        using var limit = new CancellationTokenSource(wait);
        byte[] chunk = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var message = new MemoryStream();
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
                string text = Encoding.UTF8.GetString(message.ToArray());
                if (!text.StartsWith("{\"type\":\"heartbeat\",", StringComparison.Ordinal))
                {
                    return text;
                }
            }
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
