using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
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

    /// <summary>The caller stopped the connection.</summary>
    Stopped,
}

/// <summary>How a connection to the relay ended: why, with the relay's close status and reason, or the status it answered the upgrade with.</summary>
public sealed record RelayResult(RelayEnd End, int? CloseStatus = null, string? CloseReason = null, int? UpgradeStatus = null);

/// <summary>
/// The connection to the relay (W35-S2-AC1, ADR-0079 decision 8). No connection is opened without a credential the store gives for
/// this configuration, so a repointed configuration sends nothing (W35-S3-AC5). With one, the relay's address is opened through the
/// agent's one handler (decision 1), the credential as a bearer token. The relay greets first; the agent answers with its hello,
/// checked against the schema copy before it is sent, and a second greeting on one connection is ignored. Every message is checked
/// against the schema copy before anything acts on it (ADR-0077); those that pass, after the greeting, go to <see cref="Received"/>.
/// Heartbeats, resuming and reconnecting are W35-S4's.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RelayConnection
{
    private readonly LaunchConfiguration _where;
    private readonly CredentialStore _store;
    private readonly string _agentVersion;
    private readonly Action<string>? _log;
    private readonly Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? _connect;
    private bool _secondGreetingSaid;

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

    /// <summary>Whether the relay greeted this connection and the agent answered it.</summary>
    public bool Greeted { get; private set; }

    /// <summary>Each message the relay sent after its greeting that passed the schema and is one the agent acts on.</summary>
    public event Action<AcceptedMessage>? Received;

    /// <summary>Connects, answers the relay's greeting and reads until the connection ends. Never throws for what the relay or the network does.</summary>
    public async Task<RelayResult> RunAsync(CancellationToken cancel = default)
    {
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

            return await ReadAsync(socket, device, cancel).ConfigureAwait(false);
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
        catch (Exception error) when (error is WebSocketException or HttpRequestException)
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

    private async Task<RelayResult> ReadAsync(ClientWebSocket socket, Guid device, CancellationToken cancel)
    {
        byte[] chunk = new byte[16 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(chunk, cancel).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        int? status = (int?)socket.CloseStatus;
                        string? reason = socket.CloseStatusDescription;
                        _log?.Invoke($"the relay closed the connection ({status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no status"}{(string.IsNullOrEmpty(reason) ? "" : ": " + reason)})");
                        await CloseQuietly(socket, WebSocketCloseStatus.NormalClosure).ConfigureAwait(false);
                        return new RelayResult(RelayEnd.Closed, status, reason);
                    }

                    if (message.Length + received.Count > InboundMessages.MaximumBytes)
                    {
                        _log?.Invoke($"the relay sent a message larger than the {InboundMessages.MaximumBytes} bytes the agent takes, so the connection was closed");
                        await CloseQuietly(socket, WebSocketCloseStatus.MessageTooBig).ConfigureAwait(false);
                        return new RelayResult(RelayEnd.MessageTooLarge);
                    }

                    message.Write(chunk, 0, received.Count);
                }
                while (!received.EndOfMessage);

                if (received.MessageType != WebSocketMessageType.Text)
                {
                    _log?.Invoke("the relay sent a binary message, which it never sends the agent; it was not acted on");
                    continue;
                }

                await Handle(socket, device, Inbound.Accept(message.ToArray()), cancel).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await CloseQuietly(socket, WebSocketCloseStatus.NormalClosure).ConfigureAwait(false);
            return new RelayResult(RelayEnd.Stopped);
        }
        catch (Exception error) when (error is WebSocketException or IOException)
        {
            _log?.Invoke($"the connection to the relay broke ({error.GetType().Name})");
            return new RelayResult(RelayEnd.Unreachable);
        }
    }

    private async Task Handle(ClientWebSocket socket, Guid device, InboundResult result, CancellationToken cancel)
    {
        switch (result)
        {
            case AcceptedMessage { Schema: "ServerHello" } when Greeted:
                // A second greeting on one connection is ignored: answering it would restart the connection's timers on demand (W4).
                if (!_secondGreetingSaid)
                {
                    _log?.Invoke("the relay greeted this connection a second time, which is ignored");
                    _secondGreetingSaid = true;
                }

                break;
            case AcceptedMessage { Schema: "ServerHello" }:
                byte[] hello = AgentHello.Build(_where.Tenant, device, _agentVersion);
                if (AgentHello.Problem(hello) is { } problem)
                {
                    _log?.Invoke($"the agent's own hello does not meet the schema ({problem}), so it was not sent");
                    break;
                }

                await socket.SendAsync(hello, WebSocketMessageType.Text, endOfMessage: true, cancel).ConfigureAwait(false);
                Greeted = true;
                break;
            case AcceptedMessage accepted when Greeted:
                Received?.Invoke(accepted);
                break;
            case AcceptedMessage accepted:
                _log?.Invoke($"the relay sent {accepted.Type} before its greeting; it was not acted on");
                break;
            case RefusedMessage refused:
                _log?.Invoke($"the relay sent {refused.Reason}; it was refused and not acted on");
                break;
            default:
                // A kind of message this agent does not know, from a newer relay: ignored and counted (ADR-0012).
                break;
        }
    }

    private static async Task CloseQuietly(ClientWebSocket socket, WebSocketCloseStatus status)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseOutputAsync(status, null, limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The connection is ending either way.
        }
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
