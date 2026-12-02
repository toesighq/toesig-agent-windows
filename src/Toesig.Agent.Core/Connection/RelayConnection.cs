using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Core.Connection;

/// <summary>Why a connection to the relay ended, or why none was opened.</summary>
public enum RelayEnd
{
    /// <summary>No credential is kept: the computer is not enrolled, and nothing was sent.</summary>
    NotEnrolled,

    /// <summary>The credential kept is for another server or relay: the computer needs enrolling again, and nothing was sent.</summary>
    ForOtherDestinations,

    /// <summary>The credential kept will not open: the computer needs enrolling again, and nothing was sent.</summary>
    CredentialWillNotOpen,

    /// <summary>The credential could not be read just now: nothing was sent, and the agent tries again later.</summary>
    CredentialUnreadable,

    /// <summary>The relay's certificate was not the pinned one, or could not be shown not revoked.</summary>
    CertificateRefused,

    /// <summary>The relay answered the upgrade with a redirect, which is never followed.</summary>
    Redirected,

    /// <summary>The relay answered the upgrade with another status, its credential check or its rate limit among them.</summary>
    Refused,

    /// <summary>The relay could not be reached, or the connection broke.</summary>
    Unreachable,

    /// <summary>The relay closed the connection, with the status and reason it gave.</summary>
    Closed,

    /// <summary>The relay sent a message larger than any the agent takes, so the agent closed the connection.</summary>
    MessageTooLarge,

    /// <summary>The caller stopped the connection, and the relay was sent a close.</summary>
    Stopped,
}

/// <summary>How a connection to the relay ended: why, with the relay's close status and reason, or the status it answered the upgrade with.</summary>
public sealed record RelayResult(RelayEnd End, int? CloseStatus = null, string? CloseReason = null, int? UpgradeStatus = null);

/// <summary>
/// The connection to the relay (W35-S2-AC1, ADR-0079 decision 8). No connection is opened without a credential the store gives for
/// this configuration, so a repointed configuration sends nothing (W35-S3-AC5). With one, the relay's address is opened through the
/// agent's one handler (decision 1), the credential as a bearer token. The relay greets first; the agent answers with its hello,
/// checked against the schema copy before it is sent, and a second greeting on one connection is ignored. Every message is checked
/// against the schema copy before anything acts on it (ADR-0077); those that pass, after the greeting, go to <see cref="Received"/>,
/// and a handler that fails is logged and the connection goes on. One run at a time; each starts afresh. Stopping sends the relay a
/// close. Heartbeats, resuming and reconnecting are W35-S4's.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RelayConnection
{
    // How long a stopped connection waits for the relay to answer its close before giving up on it.
    private static readonly TimeSpan _closeWait = TimeSpan.FromSeconds(5);

    private readonly LaunchConfiguration _where;
    private readonly CredentialStore _store;
    private readonly string _agentVersion;
    private readonly Action<string>? _log;
    private readonly Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? _connect;
    private bool _secondGreetingSaid;
    private int _running;
    private volatile bool _greeted;
    private volatile object? _greeting;

    // What each run did not act on, by kind: the first of each is logged, the rest counted, so a relay cannot flood the log.
    private int _binary;
    private int _refused;
    private int _early;
    private int _failed;

    public RelayConnection(LaunchConfiguration where, CredentialStore store, string agentVersion, Action<string>? log = null)
        : this(where, store, agentVersion, log, connect: null)
    {
    }

    internal RelayConnection(
        LaunchConfiguration where,
        CredentialStore store,
        string agentVersion,
        Action<string>? log,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect)
    {
        _where = where;
        _store = store;
        _agentVersion = agentVersion;
        _log = log;
        _connect = connect;
    }

    /// <summary>The check every message from the relay passes through, with its counts of refused and unknown messages.</summary>
    public InboundMessages Inbound { get; } = InboundMessages.ForThisAgent();

    /// <summary>Whether the relay greeted the current run's connection and the agent answered it.</summary>
    public bool Greeted => _greeted;

    /// <summary>The relay's greeting on the current run's connection, as the schema took it: W35-S4 needs its timings.</summary>
    public JsonElement? Greeting => _greeting as JsonElement?;

    /// <summary>Each message the relay sent after its greeting that passed the schema and is one the agent acts on.</summary>
    public event Action<AcceptedMessage>? Received;

    /// <summary>
    /// Connects, answers the relay's greeting and reads until the connection ends. Never throws for what the relay or the network does;
    /// it throws only when called while a run of this connection is already going, since a connection runs once at a time.
    /// </summary>
    public async Task<RelayResult> RunAsync(CancellationToken cancel = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            throw new InvalidOperationException("this connection is already running, and it runs once at a time");
        }

        try
        {
            return await RunOnceAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<RelayResult> RunOnceAsync(CancellationToken cancel)
    {
        // Each run starts afresh: nothing a previous connection saw is carried into this one.
        _greeted = false;
        _greeting = null;
        _secondGreetingSaid = false;
        _binary = _refused = _early = _failed = 0;

        CredentialState state = _store.Load(_where, out Guid device, out byte[]? secret);
        if (state != CredentialState.Kept)
        {
            return NotOpened(state);
        }

        try
        {
            using var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.SetRequestHeader("Authorization", "Bearer " + Base64Url.EncodeToString(secret));
            using var invoker = new HttpMessageInvoker(AgentConnections.Handler(_where, _log, _connect));
            if (await ConnectAsync(socket, invoker, cancel).ConfigureAwait(false) is { } failed)
            {
                return failed;
            }

            // One send at a time, as the socket allows: the hello now, a stop's close, and W35-S4's heartbeats later.
            using var sending = new SemaphoreSlim(1, 1);
            return await ReadAsync(socket, device, sending, cancel).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private RelayResult NotOpened(CredentialState state)
    {
        RelayEnd end = state switch
        {
            CredentialState.None => RelayEnd.NotEnrolled,
            CredentialState.ForOtherDestinations => RelayEnd.ForOtherDestinations,
            CredentialState.WillNotOpen => RelayEnd.CredentialWillNotOpen,
            _ => RelayEnd.CredentialUnreadable,
        };
        _log?.Invoke(end switch
        {
            RelayEnd.NotEnrolled => "no connection to the relay: this computer is not enrolled",
            RelayEnd.CredentialUnreadable => "no connection to the relay: the credential could not be read just now, so the agent tries again later",
            _ => "no connection to the relay: this computer needs enrolling again, and its credential goes nowhere meanwhile",
        });
        return new RelayResult(end);
    }

    private async Task<RelayResult?> ConnectAsync(ClientWebSocket socket, HttpMessageInvoker invoker, CancellationToken cancel)
    {
        try
        {
            await socket.ConnectAsync(_where.Relay, invoker, cancel).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new RelayResult(RelayEnd.Stopped);
        }
        catch (Exception error) when (error is WebSocketException or HttpRequestException or InvalidOperationException)
        {
            int status = (int)socket.HttpStatusCode;
            if (status is >= 300 and < 400)
            {
                _log?.Invoke($"the relay answered the connection with a redirect ({status}), which is never followed");
                return new RelayResult(RelayEnd.Redirected, UpgradeStatus: status);
            }

            if (status != 0)
            {
                _log?.Invoke($"the relay refused the connection ({status})");
                return new RelayResult(RelayEnd.Refused, UpgradeStatus: status);
            }

            if (Found<AuthenticationException>(error))
            {
                _log?.Invoke("the connection to the relay was refused because the relay could not be trusted");
                return new RelayResult(RelayEnd.CertificateRefused);
            }

            _log?.Invoke($"the relay could not be reached ({error.GetType().Name})");
            return new RelayResult(RelayEnd.Unreachable);
        }
    }

    private async Task<RelayResult> ReadAsync(ClientWebSocket socket, Guid device, SemaphoreSlim sending, CancellationToken cancel)
    {
        // A read is never cancelled by the stop itself, which would abort the socket: the stop sends the relay a close, and the read
        // ends with the relay's answer, or is given up on after a few seconds if none comes.
        using var abandon = new CancellationTokenSource();
        using CancellationTokenRegistration stopping = cancel.Register(() =>
        {
            _ = CloseAsync(socket, sending, WebSocketCloseStatus.NormalClosure, "stopped");
            abandon.CancelAfter(_closeWait);
        });

        byte[] chunk = new byte[16 * 1024];
        try
        {
            return await ReadUntilEndAsync(socket, device, sending, chunk, cancel, abandon.Token).ConfigureAwait(false);
        }
        finally
        {
            Summarise();
        }
    }

    private async Task<RelayResult> ReadUntilEndAsync(ClientWebSocket socket, Guid device, SemaphoreSlim sending, byte[] chunk, CancellationToken cancel, CancellationToken abandon)
    {
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(chunk, abandon).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        // The relay's answer to a stop's close; a close of its own, with another status, that crossed the stop is reported.
                        if (cancel.IsCancellationRequested && socket.CloseStatus is null or WebSocketCloseStatus.NormalClosure)
                        {
                            return new RelayResult(RelayEnd.Stopped);
                        }

                        int? status = (int?)socket.CloseStatus;
                        string? reason = Plain(socket.CloseStatusDescription);
                        _log?.Invoke($"the relay closed the connection ({status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no status"}{(string.IsNullOrEmpty(reason) ? "" : ": " + reason)})");
                        await CloseAsync(socket, sending, WebSocketCloseStatus.NormalClosure, null).ConfigureAwait(false);
                        return new RelayResult(RelayEnd.Closed, status, reason);
                    }

                    if (message.Length + received.Count > InboundMessages.MaximumBytes)
                    {
                        _log?.Invoke($"the relay sent a message larger than the {InboundMessages.MaximumBytes} bytes the agent takes, so the connection was closed");
                        await CloseAsync(socket, sending, WebSocketCloseStatus.MessageTooBig, null).ConfigureAwait(false);
                        await DrainAsync(socket, chunk).ConfigureAwait(false);
                        return new RelayResult(RelayEnd.MessageTooLarge);
                    }

                    message.Write(chunk, 0, received.Count);
                }
                while (!received.EndOfMessage);

                if (received.MessageType != WebSocketMessageType.Text)
                {
                    Once(ref _binary, "the relay sent a binary message, which it never sends the agent; it was not acted on");
                    continue;
                }

                await Handle(socket, device, sending, Inbound.Accept(message.ToArray()), cancel, abandon).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The relay never answered the stop's close in time.
            return new RelayResult(RelayEnd.Stopped);
        }
        catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (cancel.IsCancellationRequested)
            {
                return new RelayResult(RelayEnd.Stopped);
            }

            _log?.Invoke($"the connection to the relay broke ({error.GetType().Name})");
            return new RelayResult(RelayEnd.Unreachable);
        }
    }

    private async Task Handle(ClientWebSocket socket, Guid device, SemaphoreSlim sending, InboundResult result, CancellationToken stop, CancellationToken abandon)
    {
        switch (result)
        {
            case AcceptedMessage { Schema: "ServerHello" } when _greeted:
                // A second greeting on one connection is ignored: answering it would restart the connection's timers on demand (W4).
                if (!_secondGreetingSaid)
                {
                    _log?.Invoke("the relay greeted this connection a second time, which is ignored");
                    _secondGreetingSaid = true;
                }

                break;
            case AcceptedMessage { Schema: "ServerHello" } greeting:
                byte[] hello = AgentHello.Build(_where.Tenant, device, _agentVersion);
                if (AgentHello.Problem(hello) is { } problem)
                {
                    _log?.Invoke($"the agent's own hello does not meet the schema ({problem}), so it was not sent");
                    break;
                }

                await sending.WaitAsync(abandon).ConfigureAwait(false);
                try
                {
                    await socket.SendAsync(hello, WebSocketMessageType.Text, endOfMessage: true, abandon).ConfigureAwait(false);
                }
                finally
                {
                    sending.Release();
                }

                _greeted = true;
                _greeting = greeting.Body;
                break;
            case AcceptedMessage accepted when _greeted:
                // Once a stop is under way, no handler is given a message that was still in flight.
                if (!stop.IsCancellationRequested)
                {
                    Hand(accepted);
                }

                break;
            case AcceptedMessage accepted:
                Once(ref _early, $"the relay sent {accepted.Type} before its greeting; it was not acted on");
                break;
            case RefusedMessage refused:
                Once(ref _refused, $"the relay sent {refused.Reason}; it was refused and not acted on");
                break;
            default:
                // A kind of message this agent does not know, from a newer relay: ignored and counted (ADR-0012).
                break;
        }
    }

    private void Once(ref int count, string line)
    {
        if (++count == 1)
        {
            _log?.Invoke(line);
        }
    }

    // One line for the rest of each kind a run did not act on, when the connection ends.
    private void Summarise()
    {
        foreach ((int count, string what) in new[]
        {
            (_binary, "binary messages from the relay, none of them acted on"),
            (_refused, "refused messages from the relay, none of them acted on"),
            (_early, "early messages from the relay, none of them acted on"),
            (_failed, "messages the agent's handlers failed on"),
        })
        {
            if (count > 1)
            {
                _log?.Invoke($"and {count - 1} more {what}");
            }
        }
    }

    // A handler that fails is the agent's own fault, never the relay's: logged by its kind, and the connection goes on.
    private void Hand(AcceptedMessage accepted)
    {
        try
        {
            Received?.Invoke(accepted);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Once(ref _failed, $"the agent's handler for {accepted.Type} failed ({error.GetType().Name}); the connection goes on");
        }
    }

    // After the agent's own close, what the relay is still sending is read and dropped until it answers the close, a few seconds at
    // most, so the relay can finish and hear why rather than have the connection cut under it.
    private static async Task DrainAsync(ClientWebSocket socket, byte[] chunk)
    {
        using var limit = new CancellationTokenSource(_closeWait);
        try
        {
            while (socket.State == WebSocketState.CloseSent)
            {
                if ((await socket.ReceiveAsync(chunk, limit.Token).ConfigureAwait(false)).MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The relay never answered, or went: the connection is ending either way.
        }
    }

    // A close sent once the socket can still send; a socket that cannot is ending anyway.
    private static async Task CloseAsync(ClientWebSocket socket, SemaphoreSlim sending, WebSocketCloseStatus status, string? reason)
    {
        try
        {
            using var limit = new CancellationTokenSource(_closeWait);
            await sending.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(status, reason, limit.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                sending.Release();
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection is ending either way.
        }
    }

    // The relay's own words, as plain text, at most 123 characters: anything that is not text a person reads (a control or format
    // character, a line or paragraph separator, half a surrogate pair) replaced, so a reason can put nothing else in a log line.
    private static string? Plain(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var plain = new StringBuilder();
        for (int i = 0; i < text.Length && plain.Length < 123; i++)
        {
            bool pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (pair && plain.Length + 2 > 123)
            {
                break;
            }

            int point = pair ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            bool readable = CharUnicodeInfo.GetUnicodeCategory(point) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate);
            if (readable && pair)
            {
                plain.Append(text[i]).Append(text[i + 1]);
            }
            else
            {
                plain.Append(readable ? text[i] : '?');
            }

            i += pair ? 1 : 0;
        }

        return plain.ToString();
    }

    private static bool Found<T>(Exception error)
        where T : Exception
    {
        for (Exception? next = error; next is not null; next = next.InnerException)
        {
            if (next is T)
            {
                return true;
            }
        }

        return false;
    }
}
