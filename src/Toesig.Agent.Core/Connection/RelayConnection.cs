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

    /// <summary>The relay could not be reached, did not answer the upgrade in time, or the connection broke.</summary>
    Unreachable,

    /// <summary>The relay closed the connection, with the status and reason it gave.</summary>
    Closed,

    /// <summary>The relay sent a message larger than any the agent takes, so the agent closed the connection.</summary>
    MessageTooLarge,

    /// <summary>The caller stopped the connection, and the relay was sent a close.</summary>
    Stopped,

    /// <summary>The relay did not greet the connection in time, so the agent sent it a close (ADR-0080 decision 3).</summary>
    NotGreeted,

    /// <summary>The relay acknowledged no beat for the silence limit, so the agent took the connection as dead and sent a close (decision 4).</summary>
    Silent,
}

/// <summary>How a connection to the relay ended: why, with the relay's close status and reason, or the status it answered the upgrade with.</summary>
public sealed record RelayResult(RelayEnd End, int? CloseStatus = null, string? CloseReason = null, int? UpgradeStatus = null)
{
    /// <summary>Whether the relay greeted the connection and the agent answered it.</summary>
    public bool Greeted { get; init; }

    /// <summary>
    /// Whether the relay acknowledged a beat the connection sent an interval or more after its hello, which resets the link's attempt count
    /// (ADR-0080 decision 5, W53-S1-AC2): the beat sent with the hello alone does not, so a relay that acknowledges it and closes at once is
    /// tried again with the delay growing.
    /// </summary>
    public bool Answered { get; init; }
}

/// <summary>
/// The connection to the relay (W35-S2-AC1, ADR-0079 decision 8, with its beat and deadlines from ADR-0080). No connection is opened
/// without a credential the store gives for this configuration, so a repointed configuration sends nothing (W35-S3-AC5). With one, the
/// relay's address is opened through the agent's one handler (decision 1), the credential as a bearer token, and the upgrade must be
/// answered within thirty seconds. The relay greets first; the agent answers with its hello, checked against the schema copy before it
/// is sent, and a second greeting on one connection is ignored. Then it beats at once and at the relay's cadence after that, held within
/// bounds (W35-S4-AC1, W53-S1-AC1). Every message is checked against the schema copy before anything acts on it
/// (ADR-0077); those that pass, after the greeting, go to <see cref="Received"/>, and a handler that fails is logged and the connection
/// goes on. A relay that does not greet within thirty seconds, or acknowledges no beat for the silence limit, is sent a close and the
/// run ends. One run at a time; each starts afresh. Stopping sends the relay a close. Running it again after an ending is the link's
/// (<see cref="RelayLink"/>).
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
    private readonly TimeProvider _time;
    private readonly string _tier = DistributionTier.Parse(null);
    private bool _secondGreetingSaid;
    private int _running;
    private volatile bool _greeted;
    private volatile bool _live;
    private volatile object? _greeting;

    // The run's timings, once greeted; when the relay last acknowledged a beat (the greeting until the first), on the time provider's
    // clock; whether it has acknowledged one; the sequence of the last beat put on the wire, which an acknowledgement must not pass;
    // and the highest it has acknowledged, which the next must pass, so one acknowledgement counts once.
    private volatile RelayTimings? _timings;
    private long _lastAnswered;
    private volatile bool _answered;
    private long _lastSent;
    private Outbox? _outbox;
    private object? _device;
    private long _lastAcknowledged;

    // Why the run gave the relay up, once it has (ADR-0080 decisions 3 and 4); what wakes the watch when the greeting comes, so the
    // silence limit takes over at once; the run's beat, once it beats; and whether a beat of the agent's own that failed the schema has
    // been said on this run.
    private volatile object? _gaveUp;
    private CancellationTokenSource? _greetedWake;
    private Task? _beating;
    private bool _beatSaid;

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
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect,
        TimeProvider? time = null)
    {
        _where = where;
        _store = store;
        _agentVersion = agentVersion;
        _log = log;
        _connect = connect;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The check every message from the relay passes through, with its counts of refused and unknown messages, which run on across runs.</summary>
    public InboundMessages Inbound { get; } = InboundMessages.ForThisAgent();

    /// <summary>Whether the relay greeted the current run's connection and the agent answered it.</summary>
    public bool Greeted => _greeted;

    /// <summary>
    /// Whether the relay has greeted this agent on a connection that is open now: false again the moment that connection ends, through
    /// the wait before the next, so the notification-area icon never says connected over a connection that is gone (W35-S6-AC4).
    /// </summary>
    public bool Connected => _live;

    /// <summary>The relay's greeting on the current run's connection, as the schema took it.</summary>
    public JsonElement? Greeting => _greeting as JsonElement?;

    /// <summary>Each message the relay sent after its greeting that passed the schema and is one the agent acts on.</summary>
    public event Action<AcceptedMessage>? Received;

    /// <summary>Raised once each connection is greeted and answered, so the agent can say again what a new connection must hear.</summary>
    public event Action? NewConnection;

    /// <summary>Raised once a connection that was live has gone, before any attempt at the next one.</summary>
    public event Action? ConnectionLost;

    /// <summary>The school the launch configuration names.</summary>
    public Guid Tenant => _where.Tenant;

    /// <summary>The launch configuration this connection was made with, for the agent's other requests to the same server.</summary>
    public LaunchConfiguration Where => _where;

    /// <summary>The credential store this connection reads, for the agent's other requests with the same credential.</summary>
    public CredentialStore Store => _store;

    /// <summary>The device id of the run under way, once its credential is read; the acknowledgements and frames name it.</summary>
    public Guid? Device => Volatile.Read(ref _device) as Guid?;

    /// <summary>The membership the agent holds, asked at each greeting so the hello names it (W35-S7-AC3); null when it holds none.</summary>
    public Func<Guid?>? ActiveMembership { get; set; }

    /// <summary>The exam the agent holds, asked at each greeting so the hello names it (W35-S23-AC4); null when it holds none.</summary>
    public Func<Guid?>? ActiveExamSession { get; set; }

    /// <summary>
    /// What the hello reports for the screen permission (ADR-0081, ADR-0082 decision 7): <c>granted</c>, <c>denied</c> or
    /// <c>unknown</c>, asked at each greeting; anything else, or none given, is <c>unknown</c>.
    /// </summary>
    public Func<string>? ScreenPermission { get; set; }

    /// <summary>The agent's own signature status from its check at start (W35-S13-AC3), said in every hello; unknown when not set.</summary>
    public string SignatureStatus { get; set; } = "unknown";

    /// <summary>
    /// Whether the hello offers live video: only once an encoder has started on this computer (W35-S12-AC1, ADR-0089 decision 7), so a
    /// proctor is never offered the toggle for a computer that cannot send it.
    /// </summary>
    public bool LiveVideo { get; set; }

    /// <summary>
    /// Whether the hello says a teacher can listen in an exam (W57-S1, D293): only where this Windows has made the sound, asked once at the
    /// agent's start, and whatever is plugged in. The same answer decides whether a child may be asked about a microphone at all.
    /// </summary>
    public bool ExamMicrophone { get; set; }

    /// <summary>
    /// Whether this agent can keep the last minutes of its screen for a flag (W59-S2), found at its start and said in every hello: without it
    /// the server asks for nothing and a flag keeps still pictures.
    /// </summary>
    public bool ScreenRecording { get; set; }

    /// <summary>
    /// Whether the screen is locked by the agent's own reading (W50-S7-AC1) or capture is interrupted (W35-S5-AC8), asked at each beat: the
    /// beat then says <c>locked</c> instead of <c>active</c>. The session sets it.
    /// </summary>
    public Func<bool>? Locked { get; set; }

    /// <summary>The first beat's sequence on each connection: 1, and another only in a test of the schema's ceiling.</summary>
    internal long FirstSequence { get; set; } = 1;

    /// <summary>
    /// The distribution tier the hello names (ADR-0081 decision 5): the build's, DEVELOPER unless set, and whatever is set read through
    /// the same rule, so a value the protocol does not know can never make the hello fail its check and go unsent.
    /// </summary>
    public string Tier
    {
        get => _tier;
        init => _tier = DistributionTier.Parse(value);
    }

    /// <summary>
    /// The socket each run opens, carrying the credential as a bearer token, with .NET's own keep-alive frame off: the beat keeps the
    /// connection alive, and the family pays for every byte (ADR-0080 decision 4).
    /// </summary>
    internal static ClientWebSocket NewSocket(ReadOnlySpan<byte> secret)
    {
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        socket.Options.SetRequestHeader("Authorization", "Bearer " + Base64Url.EncodeToString(secret));
        return socket;
    }

    /// <summary>
    /// Connects, answers the relay's greeting, beats and reads until the connection ends. Never throws for what the relay or the network
    /// does; it throws only when called while a run of this connection is already going, since a connection runs once at a time.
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
        _timings = null;
        _answered = false;
        Volatile.Write(ref _lastSent, 0);
        _lastAcknowledged = 0;
        _gaveUp = null;
        _beating = null;
        _beatSaid = false;
        _secondGreetingSaid = false;
        _binary = _refused = _early = _failed = 0;

        CredentialState state = _store.Load(_where, out Guid device, out byte[]? secret);
        Volatile.Write(ref _device, state == CredentialState.Kept ? device : null);
        if (state != CredentialState.Kept)
        {
            return NotOpened(state);
        }

        try
        {
            using ClientWebSocket socket = NewSocket(secret);
            using var invoker = new HttpMessageInvoker(AgentConnections.Handler(_where, Say, _connect));
            if (await ConnectAsync(socket, invoker, cancel).ConfigureAwait(false) is { } failed)
            {
                return failed;
            }

            // One send at a time, as the socket allows: the hello, the beats, the agent's acknowledgements and frames, and a close.
            using var sending = new SemaphoreSlim(1, 1);
            RelayResult result = await ReadAsync(socket, device, sending, cancel).ConfigureAwait(false);
            return result with { Greeted = _greeted, Answered = _answered };
        }
        finally
        {
            bool was = _live;
            _live = false;
            CryptographicOperations.ZeroMemory(secret);
            if (was)
            {
                // Said once a live connection has gone, so what must not outlast it (a microphone listening, W35-S11-AC4) stops at once;
                // whatever a listener meets never changes how the run ended.
                try
                {
                    ConnectionLost?.Invoke();
                }
#pragma warning disable CA1031 // A listener's fault is its own; the run's result stands.
                catch (Exception)
#pragma warning restore CA1031
                {
                }
            }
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
        Say(end switch
        {
            RelayEnd.NotEnrolled => "no connection to the relay: this computer is not enrolled",
            RelayEnd.CredentialUnreadable => "no connection to the relay: the credential could not be read just now, so the agent tries again later",
            _ => "no connection to the relay: this computer needs enrolling again, and its credential goes nowhere meanwhile",
        });
        return new RelayResult(end);
    }

    private async Task<RelayResult?> ConnectAsync(ClientWebSocket socket, HttpMessageInvoker invoker, CancellationToken cancel)
    {
        // The upgrade must be answered in time too: a proxy that completes the handshake and then says nothing would otherwise hold the
        // run, and the link, for ever (ADR-0080 decision 3). Disposed as soon as the upgrade is done, so it times nothing after it.
        using var upgrade = new CancellationTokenSource(RelayTimings.UpgradeDeadline, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancel, upgrade.Token);
        try
        {
            await socket.ConnectAsync(_where.Relay, invoker, either.Token).ConfigureAwait(false);
            return null;
        }
        catch (Exception error) when (cancel.IsCancellationRequested && error is OperationCanceledException or WebSocketException or HttpRequestException)
        {
            return new RelayResult(RelayEnd.Stopped);
        }
        catch (Exception error) when (upgrade.IsCancellationRequested && error is OperationCanceledException or WebSocketException or HttpRequestException)
        {
            Say($"the relay did not answer the connection within {Number(RelayTimings.UpgradeDeadline.TotalSeconds)} s");
            return new RelayResult(RelayEnd.Unreachable);
        }
        catch (Exception error) when (error is WebSocketException or HttpRequestException or InvalidOperationException)
        {
            int status = (int)socket.HttpStatusCode;
            if (status is >= 300 and < 400)
            {
                Say($"the relay answered the connection with a redirect ({status}), which is never followed");
                return new RelayResult(RelayEnd.Redirected, UpgradeStatus: status);
            }

            if (status != 0)
            {
                Say($"the relay refused the connection ({status})");
                return new RelayResult(RelayEnd.Refused, UpgradeStatus: status);
            }

            if (Found<AuthenticationException>(error))
            {
                Say("the connection to the relay was refused because the relay could not be trusted");
                return new RelayResult(RelayEnd.CertificateRefused);
            }

            Say($"the relay could not be reached ({error.GetType().Name})");
            return new RelayResult(RelayEnd.Unreachable);
        }
    }

    private async Task<RelayResult> ReadAsync(ClientWebSocket socket, Guid device, SemaphoreSlim sending, CancellationToken cancel)
    {
        // A read is never cancelled by the stop itself, which would abort the socket: the stop sends the relay a close, and the read
        // ends with the relay's answer, or is given up on after a few seconds if none comes.
        using var abandon = new CancellationTokenSource();
        // Ends the run's watch and its beat when the run ends, however it ends.
        using var ending = new CancellationTokenSource();
        using var greetedWake = new CancellationTokenSource();
        _greetedWake = greetedWake;
        Task? stopClose = null;
        using CancellationTokenRegistration stopping = cancel.Register(() =>
        {
            stopClose = CloseAsync(socket, sending, WebSocketCloseStatus.NormalClosure, "stopped");
            abandon.CancelAfter(_closeWait);
        });

        long upgraded = _time.GetTimestamp();
        Task watching = WatchAsync(socket, sending, abandon, upgraded, greetedWake.Token, ending.Token);
        byte[] chunk = new byte[16 * 1024];
        try
        {
            return await ReadUntilEndAsync(socket, device, sending, chunk, cancel, abandon.Token, ending.Token).ConfigureAwait(false);
        }
        finally
        {
            // Nothing more is queued on this connection once it ends; a send already queued completes false as the socket goes.
            Volatile.Write(ref _outbox, null);

            // No stop's close starts after this, and one under way has started; then nothing the run started may wait on the socket any
            // longer, so the run's end can never be held by a send stuck on a peer that has stopped reading.
            await stopping.DisposeAsync().ConfigureAwait(false);
            await ending.CancelAsync().ConfigureAwait(false);
            await abandon.CancelAsync().ConfigureAwait(false);
            await Quietly(watching, "watch").ConfigureAwait(false);
            await Quietly(_beating, "beat").ConfigureAwait(false);
            await Quietly(stopClose, "close").ConfigureAwait(false);

            _greetedWake = null;
            Summarise();
        }
    }

    private async Task<RelayResult> ReadUntilEndAsync(
        ClientWebSocket socket,
        Guid device,
        SemaphoreSlim sending,
        byte[] chunk,
        CancellationToken cancel,
        CancellationToken abandon,
        CancellationToken ending)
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

                        // The relay's answer to the close the agent sent when it gave the relay up.
                        if (_gaveUp is RelayEnd gaveUp)
                        {
                            return new RelayResult(gaveUp);
                        }

                        int? status = (int?)socket.CloseStatus;
                        string? reason = Plain(socket.CloseStatusDescription);
                        Say($"the relay closed the connection ({status?.ToString(CultureInfo.InvariantCulture) ?? "no status"}{(string.IsNullOrEmpty(reason) ? "" : ": " + reason)})");
                        await CloseAsync(socket, sending, WebSocketCloseStatus.NormalClosure, null).ConfigureAwait(false);
                        return new RelayResult(RelayEnd.Closed, status, reason);
                    }

                    if (message.Length + received.Count > InboundMessages.MaximumBytes)
                    {
                        Say($"the relay sent a message larger than the {InboundMessages.MaximumBytes} bytes the agent takes, so the connection was closed");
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

                await Handle(socket, device, sending, Inbound.Accept(message.ToArray()), cancel, abandon, ending).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The relay never answered the stop's close in time.
            return new RelayResult(RelayEnd.Stopped);
        }
        catch (OperationCanceledException) when (_gaveUp is RelayEnd gaveUp)
        {
            // The agent gave the relay up and waited for no answer.
            return new RelayResult(gaveUp);
        }
        catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (cancel.IsCancellationRequested)
            {
                return new RelayResult(RelayEnd.Stopped);
            }

            if (_gaveUp is RelayEnd gaveUp)
            {
                return new RelayResult(gaveUp);
            }

            Say($"the connection to the relay broke ({error.GetType().Name})");
            return new RelayResult(RelayEnd.Unreachable);
        }
    }

    private async Task Handle(
        ClientWebSocket socket,
        Guid device,
        SemaphoreSlim sending,
        InboundResult result,
        CancellationToken stop,
        CancellationToken abandon,
        CancellationToken ending)
    {
        // An acknowledgement of a beat this connection sent is what shows the relay has recorded presence (ADR-0080 decisions 4 and 5). The
        // silence watch counts every one. Only one of a beat sent an interval or more after the hello shows the connection has done its one
        // job, which resets the link's attempt count (W53-S1-AC2): the first beat goes with the hello, and a relay that acknowledged it and
        // closed at once, as one whose resume fails while presence is still recorded may, would otherwise be met by every agent within a
        // second, again and again.
        if (_greeted && result is AcceptedMessage { Schema: "HeartbeatAck" } acknowledgement && Acknowledged(acknowledgement.Body) is { } number)
        {
            _lastAcknowledged = number;
            Volatile.Write(ref _lastAnswered, _time.GetTimestamp());
            if (number > FirstSequence)
            {
                _answered = true;
            }
        }

        switch (result)
        {
            case AcceptedMessage { Schema: "ServerHello" } when _greeted:
                // A second greeting on one connection is ignored: answering it would restart the connection's timers on demand (W4).
                if (!_secondGreetingSaid)
                {
                    Say("the relay greeted this connection a second time, which is ignored");
                    _secondGreetingSaid = true;
                }

                break;
            case AcceptedMessage { Schema: "ServerHello" } greeting:
                // The screen permission as the agent's hook reports it (ADR-0082 decision 7), unknown without one, and the membership held.
                byte[] hello = AgentHello.Build(_where.Tenant, device, _agentVersion, Tier, Permission(), Held(), SignatureStatus, LiveVideo, HeldExam(), ExamMicrophone, ScreenRecording);
                if (AgentHello.Problem(hello) is { } problem)
                {
                    Say($"the agent's own hello does not meet the schema ({problem}), so it was not sent");
                    break;
                }

                if (!await SendIfOpenAsync(socket, hello, sending, null, stop, abandon).ConfigureAwait(false))
                {
                    break;
                }

                // The timings before the greeted mark, which the watch reads them by; the silence is counted from the greeting until the
                // relay acknowledges the first beat; and the watch is woken, so the silence limit takes over from the greeting's deadline.
                RelayTimings timings = RelayTimings.From(greeting.Body);
                Adjusted(timings);
                _timings = timings;
                _greeting = greeting.Body;
                Volatile.Write(ref _lastAnswered, _time.GetTimestamp());
                _greeted = true;
                _live = true;
                await (_greetedWake?.CancelAsync() ?? Task.CompletedTask).ConfigureAwait(false);
                _beating = BeatAsync(socket, device, Nonce(greeting.Body), timings.Beat, sending, stop, abandon, ending);
                Volatile.Write(ref _outbox, new Outbox(socket, sending, stop, abandon));
                try
                {
                    NewConnection?.Invoke();
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Once(ref _failed, $"the agent's handler for a new connection failed ({error.GetType().Name}); the connection goes on");
                }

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

    // The beat an acknowledgement answers, when it names one this connection has put on the wire and none acknowledged before it: one
    // naming any other, or repeating one, is not an answer to the agent.
    private long? Acknowledged(JsonElement acknowledgement) =>
        acknowledgement.TryGetProperty("sequence", out JsonElement sequence) && sequence.TryGetInt64(out long number)
        && number >= FirstSequence && number > _lastAcknowledged && number <= Volatile.Read(ref _lastSent) ? number : null;

    // A beat at once, the hello being on the wire before it through the one send gate, then at the interval, each due an interval after the
    // one before was due, so the beats do not drift; one sent a whole interval or more late starts the cadence again from itself, so a
    // computer that slept makes up with one beat, never a burst. The moment it was sent is taken once the send is done, so a send held up by
    // a congested link counts as lateness too, and is not followed at once by another. Each is checked against the schema copy, and none
    // is sent once a stop is under way (ADR-0080 decision 1, amended by W53-S1-AC1: until then the first beat came an interval after the
    // hello, for fear the relay had not yet taken the hello, which it takes in the order it reads its messages; the relay holds a Windows
    // computer's pictures until a beat says its screen is not locked, so for those ten seconds after every reconnect they reached nobody,
    // and presence came back ten seconds late too).
    private async Task BeatAsync(
        ClientWebSocket socket,
        Guid device,
        string nonce,
        TimeSpan interval,
        SemaphoreSlim sending,
        CancellationToken stop,
        CancellationToken abandon,
        CancellationToken ending)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(stop, ending);
        long origin = _time.GetTimestamp();
        TimeSpan due = TimeSpan.Zero;
        long sequence = FirstSequence;
        try
        {
            while (true)
            {
                TimeSpan left = due - _time.GetElapsedTime(origin);
                if (left > TimeSpan.Zero)
                {
                    await Task.Delay(left, _time, over.Token).ConfigureAwait(false);
                }

                long number = sequence++;
                byte[] beat = AgentHeartbeat.Build(_where.Tenant, device, number, nonce, IsLocked() ? "locked" : "active");
                if (AgentHeartbeat.Problem(beat) is { } problem)
                {
                    if (!_beatSaid)
                    {
                        _beatSaid = true;
                        Say($"the agent's own beat does not meet the schema ({problem}), so it was not sent");
                    }
                }
                else if (!await SendIfOpenAsync(socket, beat, sending, () => Volatile.Write(ref _lastSent, number), stop, abandon).ConfigureAwait(false))
                {
                    return;
                }

                TimeSpan sent = _time.GetElapsedTime(origin);
                due += interval;
                if (due <= sent)
                {
                    due = sent + interval;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The run is ending, or the connection broke, which the read sees too.
        }
    }

    // A message through the send gate, unless a stop is under way or the socket can no longer send: false when it was not sent for that.
    // What is about to be sent is noted first, inside the gate, so an answer to it can never arrive before the note.
    private static async Task<bool> SendIfOpenAsync(ClientWebSocket socket, byte[] message, SemaphoreSlim sending, Action? noting, CancellationToken stop, CancellationToken abandon, WebSocketMessageType type = WebSocketMessageType.Text, Func<bool>? still = null)
    {
        await sending.WaitAsync(abandon).ConfigureAwait(false);
        try
        {
            if (stop.IsCancellationRequested || socket.State != WebSocketState.Open || still?.Invoke() == false)
            {
                return false;
            }

            noting?.Invoke();
            await socket.SendAsync(message, type, endOfMessage: true, abandon).ConfigureAwait(false);
            return true;
        }
        finally
        {
            sending.Release();
        }
    }

    // A relay that has not greeted the connection within thirty seconds of the upgrade, or has acknowledged no beat for the silence
    // limit since the greeting or its last acknowledgement, is given up on: it is sent a close that says why, no answer is waited for,
    // and the run ends (ADR-0080 decisions 3 and 4). The greeting wakes the watch, so a silence limit shorter than the greeting's
    // deadline is kept. After a sleep longer than the silence limit the watch wakes past it, and the connection is replaced at once.
    private async Task WatchAsync(
        ClientWebSocket socket,
        SemaphoreSlim sending,
        CancellationTokenSource abandon,
        long upgraded,
        CancellationToken greeted,
        CancellationToken ending)
    {
        try
        {
            while (true)
            {
                RelayTimings? timings = _greeted ? _timings : null;
                TimeSpan left = timings is null
                    ? RelayTimings.GreetingDeadline - _time.GetElapsedTime(upgraded)
                    : timings.Silence - _time.GetElapsedTime(Volatile.Read(ref _lastAnswered));
                if (left <= TimeSpan.Zero)
                {
                    _gaveUp = timings is null ? RelayEnd.NotGreeted : RelayEnd.Silent;
                    Say(timings is null
                        ? $"the relay did not greet the connection within {Number(RelayTimings.GreetingDeadline.TotalSeconds)} s, so it was closed"
                        : $"the relay acknowledged no beat for {Number(timings.Silence.TotalSeconds)} s, so the connection was taken as dead and closed");
                    await CloseAsync(socket, sending, WebSocketCloseStatus.NormalClosure, timings is null ? "no greeting" : "silent").ConfigureAwait(false);
                    await abandon.CancelAsync().ConfigureAwait(false);
                    return;
                }

                if (timings is null)
                {
                    using var waking = CancellationTokenSource.CreateLinkedTokenSource(ending, greeted);
                    try
                    {
                        await Task.Delay(left, _time, waking.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ending.IsCancellationRequested)
                    {
                        // Greeted: the silence limit takes over at once.
                    }
                }
                else
                {
                    await Task.Delay(left, _time, ending).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            // The run ended first.
        }
    }

    // An adjusted timing is said once on the connection, with what the relay asked for and what the agent uses (ADR-0080 decision 2).
    private void Adjusted(RelayTimings timings)
    {
        if (timings.BeatAdjusted)
        {
            Say($"the relay asked for a beat every {Number(timings.AskedBeat)} s, so the agent beats every {Number(timings.Beat.TotalSeconds)} s, the nearest it takes");
        }

        if (timings.SilenceAdjusted)
        {
            Say($"the relay named a grace of {Number(timings.AskedGrace)} s, so the agent takes it as silent after {Number(timings.Silence.TotalSeconds)} s, the nearest it takes");
        }
    }

    // The greeting's nonce, which the schema has shown is a string; an empty one, were it not, makes every beat fail the schema.
    private static string Nonce(JsonElement greeting) =>
        greeting.TryGetProperty("nonce", out JsonElement nonce) && nonce.ValueKind == JsonValueKind.String ? nonce.GetString() ?? "" : "";

    private static string Number(double value) => value.ToString("G", CultureInfo.InvariantCulture);

    // The connection's own lines: a log that fails takes nothing with it, least of all the run's machinery.
    private void Say(string line)
    {
        try
        {
            _log?.Invoke(line);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Nowhere left to say it.
        }
    }

    // What the run started is waited for at its end, each apart, and a fault in it, which would be the agent's own, is said by its kind
    // rather than left to cut the rest of the run's end short.
    private async Task Quietly(Task? task, string what)
    {
        if (task is null)
        {
            return;
        }

        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say($"the connection's {what} failed ({error.GetType().Name})");
        }
    }

    private void Once(ref int count, string line)
    {
        if (++count == 1)
        {
            Say(line);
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
                Say($"and {count - 1} more {what}");
            }
        }
    }

    /// <summary>
    /// Queues a text message the schema copy has passed on the connection now greeted, through the same gate as the beat; completes
    /// true once it is written, and false at once when no connection is greeted, or when it could not be written or the connection ended.
    /// </summary>
    public Task<bool> SendTextAsync(byte[] message) => Send(message, WebSocketMessageType.Text);

    /// <summary>
    /// Queues a frame in its envelope as a binary message, as <see cref="SendTextAsync"/> does a text one. <paramref name="still"/> is asked
    /// when its turn comes, and one that may no longer be sent is not: false.
    /// </summary>
    public Task<bool> SendBinaryAsync(byte[] frame, Func<bool>? still = null) => Send(frame, WebSocketMessageType.Binary, still);

    private Task<bool> Send(byte[] message, WebSocketMessageType type, Func<bool>? still = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Volatile.Read(ref _outbox) is { } outbox ? SendQuietlyAsync(outbox, message, type, still) : Task.FromResult(false);
    }

    private static async Task<bool> SendQuietlyAsync(Outbox outbox, byte[] message, WebSocketMessageType type, Func<bool>? still)
    {
        try
        {
            return await SendIfOpenAsync(outbox.Socket, message, outbox.Sending, null, outbox.Stop, outbox.Abandon, type, still).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    private string Permission()
    {
        try
        {
            string? said = ScreenPermission?.Invoke();
            return said is "granted" or "denied" ? said : "unknown";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return "unknown";
        }
    }

    private Guid? Held()
    {
        try
        {
            return ActiveMembership?.Invoke();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    // As Held: an exam that cannot be read is named as none, which the relay answers by sending the whole exam again, the safe direction.
    private Guid? HeldExam()
    {
        try
        {
            return ActiveExamSession?.Invoke();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    // Whether the beat says locked: a reading that throws counts as locked, as the agent's own reader takes a state it cannot read (D210),
    // so a beat never says active on a screen nobody could ask about. That beat is what ends the relay's hold of the connection's pictures,
    // and since W53-S1 the first goes with the hello (the security review of W53, finding 1).
    private bool IsLocked()
    {
        try
        {
            return Locked?.Invoke() == true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return true;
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

/// <summary>The greeted connection's socket, send gate and tokens, through which the agent's own messages and frames are queued.</summary>
internal sealed record Outbox(ClientWebSocket Socket, SemaphoreSlim Sending, CancellationToken Stop, CancellationToken Abandon);
