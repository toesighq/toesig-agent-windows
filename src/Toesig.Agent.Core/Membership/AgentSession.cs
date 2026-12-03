using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Inventory;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Membership;

/// <summary>
/// The agent's side of a membership on the relay connection (W35-S7, W35-S5): an admission's and a release's effects applied and
/// acknowledged, a capture configuration and a still-keyframe request handed to capture for the membership they name, the topology said
/// again to each new connection, and capture's frames and messages sent on the connection. Every directive has passed the schema copy
/// before it reaches here; what the copy cannot say is checked here, and refused rather than guessed. It is the capture service's sink.
/// The relay's receive loop calls it, one message at a time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AgentSession : IFrameSink, IDisposable
{
    private readonly RelayConnection _connection;
    private readonly Guid _tenant;
    private readonly Action<string> _log;
    private readonly CaptureService _capture;
    private readonly MembershipEffects _effects;
    private readonly ChatController? _chat;
    private readonly EvasionScanner? _scanner;
    private readonly IAppInventory? _inventory;
    private readonly TimeProvider _time;
    private readonly long _epoch;
    private readonly ITimer? _appTimer;
    private volatile bool _disposed;
    private readonly AppSampler _sampler = new();
    private Guid? _sampledFor;

    /// <summary>How often the application list is looked at during a membership; whether it is sent is the sampler's.</summary>
    public static readonly TimeSpan SampleEvery = TimeSpan.FromSeconds(5);
    private long _lastScan = long.MinValue / 2;

    /// <param name="connection">The connection whose directives this session answers and whose socket carries capture.</param>
    /// <param name="tenant">The school the launch configuration names.</param>
    /// <param name="indicator">The indicator on the student's screen.</param>
    /// <param name="capture">Makes the capture service, given this session as the place its frames go.</param>
    /// <param name="log">The agent's log, which names no value from a message.</param>
    /// <param name="theme">The school's branding kept on this computer, which the indicator carries; Toesig's own when none is kept.</param>
    /// <param name="chat">The conversation with the teacher (W35-S9), cleared with the indicator at a release; none when not given.</param>
    /// <param name="scanner">The findings' scanner (W35-S13), which answers the server's scan requests; none when not given.</param>
    /// <param name="inventory">The applications on the student's screen (W35-S13-AC4), listed during a membership only; none when not given.</param>
    /// <param name="time">The clock the application list is sampled by, every five seconds; the system's when not given.</param>
    public AgentSession(RelayConnection connection, Guid tenant, IIndicatorSurface indicator, Func<IFrameSink, CaptureService> capture, Action<string> log, ThemeCache? theme = null, ChatController? chat = null, EvasionScanner? scanner = null, IAppInventory? inventory = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _scanner = scanner;
        _inventory = inventory;
        _time = time ?? TimeProvider.System;
        _epoch = _time.GetTimestamp();
        ArgumentNullException.ThrowIfNull(capture);
        _connection = connection;
        _tenant = tenant;
        _log = log;
        _capture = capture(this);
        _chat = chat;
        _effects = new MembershipEffects(indicator, _capture, admission => Content(theme, admission), chat is null ? null : chat.Clear);
        if (chat is not null)
        {
            // Each sent only for the membership whose indicator is on the screen, on a connection open now; false otherwise, so the
            // panel never says a statement went that did not.
            chat.Send = (reference, body) => SendOwn((t, d, m) => ChatWire.StudentMessage(t, d, m, reference, body), "StudentMessage", "the student's message", () => chat.Unsent(reference, body));
            chat.DeclareAway = away => SendOwn((t, d, m) => ChatWire.Away(t, d, m, away), "AwayStatus", "the student's break");
            chat.RequestRelease = () => SendOwn(ChatWire.ReleaseRequest, "ReleaseRequest", "the student's request to be released");
            chat.Confirm = ids =>
            {
                foreach (string[] part in ids.Chunk(ChatWire.MaximumDelivered))
                {
                    _ = SendOwn((t, d, m) => ChatWire.Delivered(t, d, m, part), "ChatDelivered", "a delivery acknowledgement");
                }
            };
        }

        connection.Received += Handle;
        connection.NewConnection += _capture.SayTopology;
        connection.ActiveMembership = () => _effects.Held is { IsActive: true } held ? held.Id : null;

        // Last, once everything it uses is in place.
        _appTimer = inventory is null ? null : _time.CreateTimer(_ => SampleApps(), null, SampleEvery, SampleEvery);
    }

    /// <summary>The admission whose indicator is on the screen, or null: what the notification-area icon says the student is in.</summary>
    public Admission? Admitted => _effects.Admitted;

    /// <summary>The capture service, which the beat asks whether capture is interrupted.</summary>
    public CaptureService Capture => _capture;

    public Task<bool> SendFrameAsync(byte[] frame) => _connection.SendBinaryAsync(frame);

    public Task<bool> SendMessageAsync(byte[] message) => _connection.SendTextAsync(message);

    public void Report(string line) => _log(line);

    public void Dispose()
    {
        _disposed = true;
        _appTimer?.Dispose();
        _connection.Received -= Handle;
        _connection.NewConnection -= _capture.SayTopology;
        _capture.Dispose();
    }

    /// <summary>
    /// What the indicator shows for <paramref name="admission"/>: the school's branding kept for this school, or Toesig's own saying the
    /// school's is unavailable. Nothing the cache meets keeps the indicator from showing.
    /// </summary>
    internal static IndicatorContent Content(ThemeCache? theme, Admission admission)
    {
        ThemeTokens? school;
        try
        {
            school = theme?.Read();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            school = null;
        }

        return school is not null
            ? new IndicatorContent(school.DisplayName, school.AccentColour, school.ForegroundColour, school.HasLogo, null, admission.RoomName, admission.Watchers, Logo: school.Logo)
            : IndicatorContent.Unbranded(admission.RoomName, admission.Watchers);
    }

    private static Guid? Id(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && Guid.TryParse(value.GetString(), out Guid id) ? id : null;

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[] Effects(JsonElement body) =>
        body.TryGetProperty("effects", out JsonElement effects) && effects.ValueKind == JsonValueKind.Array
            ? [.. effects.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
            : [];

    private void Handle(AcceptedMessage message)
    {
        switch (message.Schema)
        {
            case "AdmitDirective":
                Admit(message.Body);
                break;
            case "ReleaseDirective":
                Release(message.Body);
                break;
            case "CaptureConfig":
                Configure(message.Body);
                break;
            case "ChatMessage":
                // Only for the membership whose indicator is on the screen: a message for another room is not this student's to see.
                // A body with nothing left once cleaned is not drawn, so not acknowledged.
                if (_chat is not null && Id(message.Body, "membershipId") is { } room && _effects.Admitted?.Membership == room
                    && Text(message.Body, "messageId") is { } id && Text(message.Body, "body") is { } words && StudentChatCopy.CleanBody(words) is { Length: > 0 } cleaned)
                {
                    _chat.Received(id, Surfaces.IndicatorContent.Clean(Text(message.Body, "fromName")) ?? "Your teacher", cleaned, Text(message.Body, "scope") == "ROOM");
                }

                break;
            case "StudentMessageAck":
                if (_chat is not null && Text(message.Body, "clientRef") is { } reference && Text(message.Body, "messageId") is { } acknowledged)
                {
                    _chat.Acknowledged(reference, acknowledged);
                }

                break;
            case "EvasionScanRequest":
                Scan(Text(message.Body, "requestId"), Text(message.Body, "reason"));
                break;
            case "SignatureUpdate":
                // Accepted and not used on Windows: its names are a Mac's, and a list the server fills would let it ask whether any program
                // it named were running. The scanner looks only for the VPNs on the agent's own list (EvasionSignatures).
                break;
            case "StillKeyframeDirective":
                if (Id(message.Body, "membershipId") is { } wanted && !_capture.StillKeyframe(wanted))
                {
                    _log("a still keyframe was asked for that capture could not give now (another membership, nothing captured, or inside five seconds)");
                }

                break;
        }
    }

    // A message of the student's own, for the membership whose indicator is on the screen: built, checked against the schema and handed to
    // the connection; true when it was handed over, false when there is no such membership, no device id or no connection.
    private bool SendOwn(Func<Guid, Guid, Guid, byte[]> build, string schema, string what, Action? notWritten = null)
    {
        if (_effects.Admitted is not { } admitted || _connection.Device is not { } device || device == Guid.Empty || !_connection.Connected)
        {
            return false;
        }

        byte[] message = build(_tenant, device, admitted.Membership);
        if (ChatWire.Problem(message, schema) is { } wrong)
        {
            _log($"{what} does not meet the schema ({wrong}), so it was not sent");
            return false;
        }

        _ = _connection.SendTextAsync(message).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log($"{what} could not be written");
                    notWritten?.Invoke();
                }
            },
            TaskScheduler.Default);
        return true;
    }

    /// <summary>
    /// Looks at the applications on the student's screen, during a membership only, and sends the list when the sampler says it goes
    /// (W35-S13-AC4): read afresh each time, reduced to what the room collects before the message is built, and never outside a membership.
    /// </summary>
    public void SampleApps()
    {
        if (_inventory is null || _disposed)
        {
            return;
        }

        Admission? admitted;
        IReadOnlyList<RunningApp> apps;

        // A tick that finds the last still reading the screen is skipped, never queued behind it.
        if (!Monitor.TryEnter(_sampler))
        {
            return;
        }

        try
        {
            admitted = _effects.Admitted;
            if (admitted is null)
            {
                _sampler.Reset();
                _sampledFor = null;
                return;
            }

            if (_sampledFor != admitted.Membership)
            {
                _sampler.Reset();
                _sampledFor = admitted.Membership;
            }

            try
            {
                apps = AppSampler.Reduce(_inventory.Running(), admitted.FullTitle);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _log($"the applications could not be listed ({error.GetType().Name})");
                return;
            }

            // Still the same membership once the list is read, which can take a moment: a release or another admission meanwhile, and
            // this list belongs to no membership now held.
            if (_effects.Admitted?.Membership != admitted.Membership || !_sampler.ShouldSend(apps, _time.GetElapsedTime(_epoch)))
            {
                return;
            }
        }
        finally
        {
            Monitor.Exit(_sampler);
        }

        if (_disposed || _connection.Device is not { } device || device == Guid.Empty || !_connection.Connected)
        {
            return;
        }

        byte[] list = AppSampler.Message(_tenant, device, admitted.Membership, apps);
        if (AppSampler.Problem(list, admitted.FullTitle) is { } wrong)
        {
            _log($"an application list does not meet the schema ({wrong}), so it was not sent");
            return;
        }

        _ = _connection.SendTextAsync(list).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log("an application list could not be written");
                }
            },
            TaskScheduler.Default);
    }

    // A scan the server asked for, before an admission or during a membership: every finding, said as what it is and never acted on. A
    // membership's scan only while there is one; at most one scan in five seconds; and off the thread that reads the relay, so a release
    // never waits behind it.
    private void Scan(string? requestId, string? reason)
    {
        if (_scanner is null || requestId is null || _connection.Device is not { } device || device == Guid.Empty)
        {
            return;
        }

        if (reason == "membership" && _effects.Admitted is null)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastScan) < 5000)
        {
            _log("a scan the server asked for came within five seconds of the last, so it was not made again");
            return;
        }

        Interlocked.Exchange(ref _lastScan, now);
        EvasionScanner scanner = _scanner;
        _ = Task.Run(() => ScanAndReport(scanner, device, requestId));
    }

    private void ScanAndReport(EvasionScanner scanner, Guid device, string requestId)
    {
        IReadOnlyList<EvasionFinding> findings;
        try
        {
            findings = scanner.Scan();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A scan that could not be made is not a scan that found nothing: no report is sent, and the server sees none came.
            _log($"a scan the server asked for could not be made ({error.GetType().Name})");
            return;
        }

        byte[] report = FindingsWire.Report(_tenant, device, requestId, findings);
        if (FindingsWire.Problem(report, "EvasionReport") is { } wrong)
        {
            _log($"a findings report does not meet the schema ({wrong}), so it was not sent");
            return;
        }

        _ = _connection.SendTextAsync(report).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log("a findings report could not be written");
                }
            },
            TaskScheduler.Default);
    }

    private void Admit(JsonElement body)
    {
        if (Id(body, "membershipId") is not { } membership)
        {
            return;
        }

        string scopeText = body.TryGetProperty("profile", out JsonElement profile) ? Text(profile, "captureScope") ?? "" : "";

        // A study room unless the admission plainly says the whole desktop: the narrower scope is the safe reading (ADR-0020).
        CaptureScope scope = scopeText == "FULL_DESKTOP" ? CaptureScope.FullDesktop : CaptureScope.StudyWindows;
        // Titles only where the room's profile plainly says FULL_TITLE: the narrower reading otherwise (W4-S4-AC8).
        bool fullTitle = body.TryGetProperty("profile", out JsonElement titles) && Text(titles, "windowTitleDetail") == "FULL_TITLE";
        var admission = new Admission(membership, scope, Text(body, "roomName"), Text(body, "watchers"), fullTitle);
        bool running = _effects.Held is { IsActive: true } held && held.Id == membership && _capture.IsCapturing;
        EffectOutcome outcome = _effects.ApplyAdmission(admission, Effects(body));

        // A re-admission after a reconnect finds capture already running: the topology is said again for the connection that now has
        // it. A first admission's start has said it already.
        if (running && outcome.Applied.Contains(MembershipEffects.CaptureStart))
        {
            _capture.SayTopology();
        }

        // Admitted on a connection greeted now: what the student wrote while nothing could be sent goes, as they were told it would; and
        // the membership's first application list goes at once, not at the next tick.
        if (_effects.Admitted?.Membership == membership)
        {
            _chat?.SendKept();
            if (_inventory is not null)
            {
                _ = Task.Run(SampleApps);
            }
        }

        Acknowledge(membership, MembershipAcks.Admit, MembershipAcks.AdmitProblem, "admission", outcome);
    }

    private void Release(JsonElement body)
    {
        if (Id(body, "membershipId") is not { } membership)
        {
            return;
        }

        EffectOutcome outcome = _effects.ApplyRelease(membership, Effects(body));
        Acknowledge(membership, MembershipAcks.Release, MembershipAcks.ReleaseProblem, "release", outcome);
    }

    private void Configure(JsonElement body)
    {
        (CaptureConfiguration? configuration, string? refusal) = CaptureConfiguration.Read(body);
        if (configuration is null)
        {
            _log($"a capture configuration was refused: {refusal}");
            return;
        }

        ReconfigureOutcome outcome = _capture.Configure(configuration);
        if (outcome != ReconfigureOutcome.Applied)
        {
            _log($"a capture configuration was not applied ({outcome})");
        }
    }

    private void Acknowledge(Guid membership, Func<Guid, Guid, Guid, EffectOutcome, byte[]> build, Func<ReadOnlyMemory<byte>, string?> problem, string what, EffectOutcome outcome)
    {
        if (outcome.Failed.Count > 0)
        {
            _log($"the {what} could not apply {string.Join(", ", outcome.Failed.Select(f => f.Effect))}: {string.Join("; ", outcome.Failed.Select(f => f.Detail))}");
        }

        if (_connection.Device is not { } device || device == Guid.Empty)
        {
            _log($"the {what}'s acknowledgement was not sent: this run has no device id");
            return;
        }

        byte[] ack = build(_tenant, device, membership, outcome);
        if (problem(ack) is { } wrong)
        {
            _log($"the {what}'s acknowledgement does not meet the schema ({wrong}), so it was not sent");
            return;
        }

        // A lost acknowledgement is said; the relay sends an admission or a release it is still owed again on the next connection.
        _ = _connection.SendTextAsync(ack).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log($"the {what}'s acknowledgement could not be written; the relay sends it again when it reconnects");
                }
            },
            TaskScheduler.Default);
    }
}
