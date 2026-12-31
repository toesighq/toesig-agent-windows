using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Inventory;
using Toesig.Agent.Core.Policy;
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
    private readonly IIndicatorSurface _indicator;

    // How long a change of displays settles before they are read again, and whether a refresh is waiting (W35-S23-AC5).
    private static readonly TimeSpan _displaysSettle = TimeSpan.FromSeconds(1);
    private int _displaysPending;
    private readonly MembershipEffects _effects;
    private readonly ChatController? _chat;
    private readonly EvasionScanner? _scanner;
    private readonly IAppInventory? _inventory;
    private readonly ExtensionChannel? _extension;
    private readonly PolicyController? _policy;
    private readonly ExamController? _exam;
    private readonly Video.LiveVideoController? _video;

    // The screen's last minutes for a flag (W59), and which connection this is: one more at each greeting, so a chunk or an acknowledgement
    // of an earlier one is known for what it is.
    private readonly Video.ScreenRecording? _recording;
    private long _connections;

    // Exam work one at a time and in the order the relay sent it, off the relay's receive loop: asking the student can take as long as they
    // take, and an end or a stop must never overtake the start it follows.
    private readonly System.Threading.Channels.Channel<Func<Task>> _examWork = System.Threading.Channels.Channel.CreateUnbounded<Func<Task>>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });

    // The membership a release is ending, marked before anything else is done, so no exam work queued behind the release opens anything under it.
    private volatile object? _releasing;
    private int _withdrawn;
    private int _ignoredAfterWithdrawal;

    // What the extension said, waiting to go (W35-S14-AC3): one send at a time, the newest tab list only, and activity held to a budget,
    // so neither a flood from the student's own computer nor a slow connection queues without end, and what waits goes only if its
    // membership is still the one admitted when its turn comes.
    private readonly Lock _forwardGate = new();
    private readonly Queue<(Guid Membership, byte[] Message)> _activity = new();
    private readonly Queue<DateTimeOffset> _activitySent = new();
    private (Guid Membership, byte[] Message)? _tabs;
    private DateTimeOffset _tabsSent = DateTimeOffset.MinValue;
    private bool _forwarding;
    private DateTimeOffset? _forwardWake;
    private int _activityDropped;

    /// <summary>The least time between two tab lists sent.</summary>
    public static readonly TimeSpan TabsEvery = TimeSpan.FromSeconds(2);

    /// <summary>The most activity events sent in any minute, and the most that wait for the next; past that they are dropped and said.</summary>
    public const int ActivityPerMinute = 30;
    private readonly TimeProvider _time;
    private readonly long _epoch;
    private readonly ITimer? _appTimer;
    private volatile bool _disposed;
    private readonly AppSampler _sampler = new();
    private int _samplesDeferred;
    private int _sampleAgain;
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
    /// <param name="extension">The browser extension's channel (W35-S14-AC3): which browsers it covers, and what it matched; none when not given.</param>
    /// <param name="policy">The room's policy (W35-S14-AC1): the extension's web rules and the blocked applications; none when not given, and POLICY_APPLY then fails.</param>
    /// <param name="exam">Exam mode (W35-S11): the camera, the microphone and their notice; none when not given, and exams are not answered.</param>
    /// <param name="liveVideo">
    /// Live video's encoder (W35-S12), made with the session as the sink its frames go to; none when not given, and live video is not
    /// answered.
    /// </param>
    /// <param name="recording">
    /// The screen's last minutes, held and sent for a flag (W59-S2), made with what this session answers and does for it; none when not
    /// given, and the relay's orders for one are not answered.
    /// </param>
    public AgentSession(RelayConnection connection, Guid tenant, IIndicatorSurface indicator, Func<IFrameSink, CaptureService> capture, Action<string> log, ThemeCache? theme = null, ChatController? chat = null, EvasionScanner? scanner = null, IAppInventory? inventory = null, TimeProvider? time = null, ExtensionChannel? extension = null, PolicyController? policy = null, ExamController? exam = null, Func<IFrameSink, Video.ILiveVideoEncoder>? liveVideo = null, Func<Video.RecordingSurroundings, Video.ScreenRecording>? recording = null)
    {
        _exam = exam;
        if (exam is not null)
        {
            _ = Task.Run(ExamWorkAsync);
        }
        _policy = policy;
        ArgumentNullException.ThrowIfNull(connection);
        _extension = extension;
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
        _effects = new MembershipEffects(indicator, _capture, admission => Content(theme, admission), chat is null ? null : chat.Clear, policy);
        _indicator = indicator;
        indicator.DisplaysChanged += IndicatorDisplaysChanged;
        _video = liveVideo is null ? null : new Video.LiveVideoController(liveVideo(this), time ?? TimeProvider.System, LiveVideoFailed, (membership, on) => _effects.ShowLiveVideo(membership, on));
        _recording = recording?.Invoke(new Video.RecordingSurroundings
        {
            StillHeld = StillHeld,
            BannerShows = () => _effects.Admitted is not null && indicator.ShowsNow,
            Send = SendRecording,
            Failed = RecordingFailed,
            Note = log,
        });
        if (policy is not null)
        {
            policy.Closed += ReportClosed;
        }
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

        connection.NewConnection += CountConnection;
        connection.Received += Handle;
        connection.NewConnection += _capture.SayTopology;
        connection.ConnectionLost += ExamConnectionLost;
        connection.ActiveMembership = () => _effects.Held is { IsActive: true } held ? held.Id : null;
        connection.ActiveExamSession = () => HeldExam;

        // The beat says locked while capture's lock reading says the screen is locked (W50-S7-AC1), in a room or not, or while Windows
        // interrupts capture (W35-S5-AC8).
        connection.Locked = () => _capture.SaysLocked;
        if (exam is not null)
        {
            exam.CameraStoppedItself += CameraStoppedItself;
            exam.ListeningFailed += ListeningFailed;
            exam.ListeningDiscarded += ListeningDiscarded;
            connection.NewConnection += TellStandingStop;
        }

        // Last, once everything it uses is in place.
        _appTimer = inventory is null ? null : _time.CreateTimer(_ => SampleApps(), null, SampleEvery, SampleEvery);
    }

    /// <summary>The admission whose indicator is on the screen, or null: what the notification-area icon says the student is in.</summary>
    public Admission? Admitted => _effects.Admitted;

    /// <summary>Whether a membership is active now, asked of the live state: what the updater asks before anything it changes (ADR-0085 decision 5).</summary>
    public bool InMembership => _effects.Held is { IsActive: true };

    /// <summary>
    /// The membership this computer holds now, or none: one a release has begun to end is not held, so nothing made under it starts or
    /// goes on once the release has marked it (W35-S11, the exam camera's frames).
    /// </summary>
    public HeldMembership? Held => _effects.Held is { IsActive: true } held && !(_releasing is Guid releasing && releasing == held.Id) ? held : null;

    /// <summary>
    /// The exam this computer holds, or none (W35-S23-AC4): the one started and not yet ended, whose camera carries on across a lost link,
    /// as the macOS agent's exam controller holds it; none once its end is applied or a release has stopped it.
    /// </summary>
    public Guid? HeldExam => _exam?.Active;

    /// <summary>Whether an exam's camera may be on (it is, or its notice says it is), for the notification-area icon (W35-S18-AC6's review, R7-1).</summary>
    public bool CameraMayBeOn => _exam?.CameraMayBeOn ?? false;

    /// <summary>Whether a teacher may listen in the exam held, as its notice says, for the notification-area icon (W57-S4).</summary>
    public bool MayListen => _exam?.SaysMayListen ?? false;

    /// <summary>Whether an exam is running on this computer, for the icon's menu (W60-S5-AC5).</summary>
    public bool ExamIsRunning => _exam?.ExamIsRunning ?? false;

    /// <summary>Whether the bar says that enhanced screen view is on, for the icon's menu (W60-S5-AC5).</summary>
    public bool SaysLiveVideo => _effects.SaysLiveVideo;

    /// <summary>Whether the exam's microphone is open now, for the icon's menu (W57-S4).</summary>
    public bool MicrophoneIsOpen => _exam?.MicrophoneIsOpen ?? false;

    /// <summary>The capture service, which the beat asks whether the screen is locked or capture is interrupted.</summary>
    public CaptureService Capture => _capture;

    /// <summary>
    /// A consent withdrawal (W12-S7-AC3, W35-S22-AC1), raised once with what the household is to read: the server's headline and the
    /// paragraphs of its body, cleaned (WithdrawalCopy.FromServer); never its steps for removing Toesig, which are a Mac's. The agent then
    /// stops its link and is not started again (the program, ExitCodes.Clean).
    /// </summary>
    public event Action<string, IReadOnlyList<string>>? Withdrawn;

    public Task<bool> SendFrameAsync(byte[] frame) => _connection.SendBinaryAsync(frame);

    public Task<bool> SendMessageAsync(byte[] message) => _connection.SendTextAsync(message);

    public void Report(string line) => _log(line);

    public void Dispose()
    {
        _disposed = true;
        _appTimer?.Dispose();
        _indicator.DisplaysChanged -= IndicatorDisplaysChanged;
        _connection.Received -= Handle;
        _connection.NewConnection -= CountConnection;
        _connection.NewConnection -= _capture.SayTopology;
        _connection.ConnectionLost -= ExamConnectionLost;
        if (_exam is not null)
        {
            _exam.CameraStoppedItself -= CameraStoppedItself;
            _exam.ListeningFailed -= ListeningFailed;
            _exam.ListeningDiscarded -= ListeningDiscarded;
            _connection.NewConnection -= TellStandingStop;
        }

        _examWork.Writer.TryComplete();
        _video?.Dispose();
        _ = Guarded(() => { _recording?.Dispose(); return true; }, false, "letting go of the screen that was held as the session ended");
        _ = Guarded(() => _exam?.StopForRelease() ?? true, false, "stopping the exam as the session ended");
        if (_policy is not null)
        {
            _policy.Closed -= ReportClosed;
        }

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

        return IndicatorContent.ForSchool(school, admission.RoomName, admission.Watchers);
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
        // Once consent is withdrawn nothing more is acted on, whatever arrives before the link is stopped (the security review of W35's
        // fifty-first milestone, M1): the agent holds itself to the withdrawal, never only the server's ordering, for as long as it runs; an agent started
        // again relies on the server, which admits nobody without consent. Said once.
        if (Volatile.Read(ref _withdrawn) == 1)
        {
            if (Interlocked.Exchange(ref _ignoredAfterWithdrawal, 1) == 0)
            {
                _log($"a {message.Schema} arrived after consent was withdrawn, and nothing that arrives now is acted on");
            }

            return;
        }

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
            case "ExamStartDirective":
                ExamStarted(message.Body);
                break;
            case "ExamEndDirective":
                ExamEnded(message.Body);
                break;
            case "ListenStartDirective":
                ListenStarted(message.Body);
                break;
            case "ListenStopDirective":
                ListenStopped(message.Body);
                break;
            case "LiveVideoStartDirective":
                if (_video is not null && Id(message.Body, "membershipId") is { } watched && Text(message.Body, "spanId") is { } span)
                {
                    // A study room captures its study windows only (ADR-0020), and live video is the whole display: refused here too, whatever
                    // a server asks, so this computer never widens what a study room takes.
                    if (_effects.Admitted is { Scope: CaptureScope.StudyWindows } admitted && admitted.Membership == watched)
                    {
                        LiveVideoFailed(span, StudyRoomRefusal);
                        break;
                    }

                    _video.Start(
                        new Video.LiveVideoSpan(watched, span, Number(message.Body, "maxWidth"), Number(message.Body, "maxFps"), Number(message.Body, "maxBitsPerSecond")),
                        Held);
                }

                break;
            case "LiveVideoStopDirective":
                if (Text(message.Body, "spanId") is { } stopped)
                {
                    _video?.Stop(stopped);
                }

                break;
            case "LiveVideoKeyframeDirective":
                if (Text(message.Body, "spanId") is { } keyed)
                {
                    _video?.Keyframe(keyed);
                }

                break;
            case "RecordingKeepDirective":
                if (_recording is not null && Video.RecordingWire.Keep(message.Body) is { } keep)
                {
                    KeepScreen(keep);
                }

                break;
            case "RecordingStartDirective":
                if (_recording is not null && Video.RecordingWire.Start(message.Body) is { } begin && MayRecord(begin.Membership, begin.Recording))
                {
                    _recording.Start(begin, Interlocked.Read(ref _connections));
                }

                break;
            case "RecordingStopDirective":
                if (Video.RecordingWire.Stop(message.Body) is { } over)
                {
                    _recording?.Stop(over);
                }

                break;
            case "RecordingAck":
                if (Video.RecordingWire.Ack(message.Body) is { } taken)
                {
                    _recording?.Taken(taken, Interlocked.Read(ref _connections));
                }

                break;
            case "PolicyBundle":
                if (_policy is not null && RoomPolicy.Read(message.Body) is { } bundle)
                {
                    _policy.Received(bundle);
                }

                break;
            case "EgressCheck":
                _policy?.Egress(Text(message.Body, "nonce"), Text(message.Body, "url"));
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

                // Somebody has started watching, and the server keeps no list of this computer's displays: said again for them (W60-S7-AC4).
                if (Id(message.Body, "membershipId") is { } seen && _effects.Held?.Id == seen)
                {
                    _capture.SayTopology();
                }

                break;
            case "WithdrawDirective":
                Withdraw(message.Body);
                break;
        }
    }

    // A consent withdrawal: once. The relay sends it only after the release it made is confirmed (ADR-0015), so no membership is held; one
    // somehow still held is let go on this computer first, every effect stopped and nothing acknowledged, since no release was sent for it.
    private void Withdraw(JsonElement body)
    {
        if (Interlocked.Exchange(ref _withdrawn, 1) == 1)
        {
            return;
        }

        // Held for capture, or admitted with its indicator up and its policy in force though capture never started: either is let go. Until
        // 2026-12-15 only the first was, so an admission whose capture failed kept its banner and its block list through a withdrawal (the
        // independent review, W35-S18-AC6, R2-2).
        Guid? holding = _effects.Held is { IsActive: true } still ? still.Id : _effects.Admitted?.Membership;

        if (holding is { } id)
        {
            _log("a withdrawal arrived while a membership was still held or admitted, so it is let go on this computer before anything else");
            _releasing = id;

            // In a release's order, and what did not stop said as a release would say it (the reviews of W35's fifty-first milestone):
            // nothing is acknowledged, since no release was sent for it, so the log is the only place a partial one could show.
            string? videoRunning = Guarded(() => _video?.StopAll(), "stopping live video threw", "stopping live video for the withdrawal");
            string? recordingRunning = LetGoOfScreen("consent was withdrawn");
            bool examStopped = Guarded(() => _exam?.StopForRelease() ?? true, false, "stopping the exam for the withdrawal");
            EffectOutcome outcome = _effects.ApplyRelease(id, [MembershipEffects.CaptureStop, MembershipEffects.PolicyLift, MembershipEffects.IndicatorClear]);
            foreach (FailedEffect failed in outcome.Failed)
            {
                _log($"letting the membership go for the withdrawal, {failed.Effect} failed: {failed.Detail}");
            }

            if (videoRunning is not null)
            {
                _log($"letting the membership go for the withdrawal, live video did not stop: {videoRunning}");
            }

            if (recordingRunning is not null)
            {
                _log($"letting the membership go for the withdrawal, {recordingRunning}");
            }

            if (!examStopped)
            {
                _log("letting the membership go for the withdrawal, the exam's camera or microphone did not stop, or its notice did not clear");
            }
        }

        // What the child answered for an exam is kept no longer than consent is (W57-S1-AC4): forgotten after the exam is stopped, so an
        // answer written in the same moment goes with it, as at a release.
        _exam?.ForgetAnswers();

        (string headline, IReadOnlyList<string> paragraphs) = WithdrawalCopy.FromServer(Text(body, "headline"), Text(body, "body"));
        _log("consent was withdrawn: supervision has stopped on this computer, and the household is told why");
        _ = Guarded(() => { Withdrawn?.Invoke(headline, paragraphs); return true; }, false, "telling the household of the withdrawal");
    }

    // A step that must never keep what follows it from happening: whatever it throws is said by its kind and taken as not done, so a release's
    // own effects still run and its acknowledgement still goes (the independent review, W35-S18-AC6, R2-1).
    private T Guarded<T>(Func<T> step, T notDone, string what)
    {
        try
        {
            return step();
        }
#pragma warning disable CA1031 // Whatever a stop threw, the release goes on and says it was not done; nothing of it is thrown into the receive loop.
        catch (Exception error)
#pragma warning restore CA1031
        {
            _log($"{what} threw {error.GetType().Name}, so it is taken as not done");
            return notDone;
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

    /// <summary>How many samples found another still reading the screen and left it their turn.</summary>
    public int SamplesDeferred => Volatile.Read(ref _samplesDeferred);

    /// <summary>
    /// Looks at the applications on the student's screen, during a membership only, and sends the list when the sampler says it goes
    /// (W35-S13-AC4): read afresh each time, reduced to what the room collects before the message is built, and never outside a membership.
    /// </summary>
    public void SampleApps()
    {
        // A sample that finds another still reading the screen leaves it its turn, and that one samples again once done: so a membership
        // admitted while the last was being read still has its first list at once (the race W35-S13-AC4's test found in CI).
        do
        {
            if (!SampleOnce())
            {
                return;
            }
        }
        while (Interlocked.Exchange(ref _sampleAgain, 0) == 1);
    }

    // One sample, under the sampler: false when another holds it (and will sample again for this one), true when this one ran.
    private bool SampleOnce()
    {
        if (_inventory is null || _disposed)
        {
            return false;
        }

        if (!Monitor.TryEnter(_sampler))
        {
            _ = Interlocked.Increment(ref _samplesDeferred);
            Volatile.Write(ref _sampleAgain, 1);

            // Asked again once the turn is left: the one holding it may have finished in between, and would not have seen the note.
            if (!Monitor.TryEnter(_sampler))
            {
                return false;
            }
        }

        Admission admitted;
        IReadOnlyList<RunningApp> apps;
        Guid device;
        try
        {
            if (_effects.Admitted is not { } held)
            {
                _sampler.Reset();
                _sampledFor = null;
                return true;
            }

            admitted = held;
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
                return true;
            }

            // Still the same membership once the list is read, which can take a moment: a release or another admission meanwhile, and
            // this list belongs to no membership now held. And only a list that can go now is counted as sent: one counted while the
            // connection is down would hold back the next for five minutes.
            if (_effects.Admitted?.Membership != admitted.Membership || _disposed || _connection.Device is not { } known || known == Guid.Empty || !_connection.Connected
                || !_sampler.ShouldSend(apps, _time.GetElapsedTime(_epoch)))
            {
                return true;
            }

            device = known;
        }
        finally
        {
            Monitor.Exit(_sampler);
        }

        byte[] list = AppSampler.Message(_tenant, device, admitted.Membership, apps);
        if (AppSampler.Problem(list, admitted.FullTitle) is { } wrong)
        {
            _log($"an application list does not meet the schema ({wrong}), so it was not sent");
            return true;
        }

        _ = _connection.SendTextAsync(list).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log("an application list could not be written");

                    // Not written, so not sent: the next tick sends the membership's list afresh rather than five minutes later.
                    lock (_sampler)
                    {
                        if (_sampledFor == admitted.Membership)
                        {
                            _sampler.Reset();
                        }
                    }
                }
            },
            TaskScheduler.Default);
        return true;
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
        IReadOnlyList<(string Name, bool Covered)> browsers;
        try
        {
            (findings, browsers) = WithBrowsers(scanner.Scan());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A scan that could not be made is not a scan that found nothing: no report is sent, and the server sees none came.
            _log($"a scan the server asked for could not be made ({error.GetType().Name})");
            return;
        }

        byte[] report = FindingsWire.Report(_tenant, device, requestId, findings, browsers);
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

    // Layer 3 (W35-S14-AC3, AC4; W50-S2): each browser that is running, which on Windows means it has a window the taskbar shows (so Edge's
    // processes that outlive its windows do not count), known by its program's full path and with no window's title read, before a
    // membership as well as during one; covered only by a connection that very program started, as Windows names the browser that started
    // the bridge (BrowserCheck); a running browser it does not cover is a finding, worded as the macOS agent words it, and so is one whose
    // private windows Toesig may not run in; and the VPN extensions the covering browsers matched, as one finding; a hundred findings in all.
    private (IReadOnlyList<EvasionFinding> Findings, IReadOnlyList<(string Name, bool Covered)> Browsers) WithBrowsers(IReadOnlyList<EvasionFinding> scanned)
    {
        if (_extension is null || _inventory is null)
        {
            return (scanned, []);
        }

        RunningBrowser[] running = [.. _inventory.ProgramPaths().Select(path => BrowserIdentity.Of(path)).OfType<RunningBrowser>()];
        (IReadOnlyList<EvasionFinding> browserFindings, IReadOnlyList<(string Name, bool Covered)> browsers) = BrowserCheck.Report(running, _extension.Attached());
        var findings = new List<EvasionFinding>(scanned);
        findings.AddRange(browserFindings);

        // Layer 3's VPN extensions as one finding naming each (W50-S5-AC1): the server keeps one open finding per layer and kind for a kind
        // an allow hangs on, so a finding for each match lost all but one's words.
        if (LayerThree.Detail(_extension.Matches().Select(match => (match.Browser, match.Name.Length > 0 ? match.Name : match.Id))) is { } detail)
        {
            findings.Add(new EvasionFinding(3, "VPN_DETECTED", detail));
        }

        return ([.. findings.Take(FindingsWire.MaximumFindings)], browsers);
    }

    /// <summary>
    /// What a browser's extension said, carried to the server during a membership only (W35-S14-AC3, as the macOS agent's
    /// forwardFromExtension): its activity, the address only in a room that collects titles; its tabs as the server's tabList. Each
    /// checked against the schema before it goes. Nothing is sent outside a membership, though the relay would refuse it anyway: a
    /// family's computer never sends a child's browsing when nobody admitted it. A tab's browser is <paramref name="browser"/>, the one the
    /// agent named the connection by (W50-S2-AC3), never the extension's own label, which says "chrome" in Brave, Opera, Vivaldi and Arc.
    /// </summary>
    public void FromExtension(ExtensionInbound inbound, string? browser = null)
    {
        if (_effects.Admitted is not { } admitted || _connection.Device is not { } device || device == Guid.Empty || !_connection.Connected)
        {
            return;
        }

        (string schema, byte[] message)? outgoing = inbound switch
        {
            ExtensionActivity activity => (admitted.FullTitle ? "ActivityEventFull" : "ActivityEventReduced", ExtensionWire.Activity(_tenant, device, admitted.Membership, activity, admitted.FullTitle)),
            ExtensionTabs tabs => (admitted.FullTitle ? "TabListFull" : "TabListReduced", ExtensionWire.Tabs(_tenant, device, admitted.Membership, tabs, admitted.FullTitle, browser)),
            _ => null,
        };
        if (outgoing is not { } send)
        {
            return;
        }

        if (FindingsWire.Problem(send.message, send.schema) is { } wrong)
        {
            _log($"what the extension said does not meet the schema for this room ({wrong}), so it was not sent");
            return;
        }

        bool dropped = false;
        lock (_forwardGate)
        {
            if (inbound is ExtensionTabs)
            {
                _tabs = (admitted.Membership, send.message);
            }
            else if (_activity.Count < ActivityPerMinute)
            {
                _activity.Enqueue((admitted.Membership, send.message));
            }
            else
            {
                dropped = true;
            }
        }

        // The first drop said, then one in a hundred with the count, so a flood never pushes the rest of the log out.
        if (dropped && Interlocked.Increment(ref _activityDropped) % 100 == 1)
        {
            _log($"the extension's activity came faster than it may be sent, so some was dropped ({Volatile.Read(ref _activityDropped)} so far)");
        }

        Forward();
    }

    // Sends the next thing the extension said, when nothing else of its is being sent and its budget allows: activity first, then the
    // newest tab list; what must wait is tried again when it may go. Each goes only if its membership is still the one admitted.
    private void Forward()
    {
        (Guid Membership, byte[] Message) next;
        lock (_forwardGate)
        {
            if (_forwarding || _disposed)
            {
                return;
            }

            DateTimeOffset now = _time.GetUtcNow();

            // What an earlier membership left waiting is dropped before it can spend this one's budget.
            Guid? current = _effects.Admitted?.Membership;
            while (_activity.TryPeek(out (Guid Membership, byte[] Message) waiting) && waiting.Membership != current)
            {
                _ = _activity.Dequeue();
            }

            if (_tabs is { } stale && stale.Membership != current)
            {
                _tabs = null;
            }

            while (_activitySent.TryPeek(out DateTimeOffset sent) && now - sent >= TimeSpan.FromMinutes(1))
            {
                _ = _activitySent.Dequeue();
            }

            TimeSpan? wait = null;
            if (_activity.Count > 0 && _activitySent.Count < ActivityPerMinute)
            {
                next = _activity.Dequeue();
                _activitySent.Enqueue(now);
            }
            else if (_tabs is { } tabs && now - _tabsSent >= TabsEvery)
            {
                next = tabs;
                _tabs = null;
                _tabsSent = now;
            }
            else
            {
                if (_activity.Count > 0 && _activitySent.TryPeek(out DateTimeOffset oldest))
                {
                    wait = TimeSpan.FromMinutes(1) - (now - oldest);
                }

                if (_tabs is not null && (wait is null || TabsEvery - (now - _tabsSent) < wait))
                {
                    wait = TabsEvery - (now - _tabsSent);
                }

                // A wake-up sooner than the one already waiting is set as well, so a tab list never waits out activity's minute.
                if (wait is { } delay && (_forwardWake is not { } waking || now + delay < waking))
                {
                    DateTimeOffset wake = now + delay;
                    _forwardWake = wake;
                    _ = Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, _time).ContinueWith(
                        _ =>
                        {
                            lock (_forwardGate)
                            {
                                if (_forwardWake == wake)
                                {
                                    _forwardWake = null;
                                }
                            }

                            Forward();
                        },
                        TaskScheduler.Default);
                }

                return;
            }

            _forwarding = true;
        }

        if (_effects.Admitted?.Membership != next.Membership || !_connection.Connected)
        {
            Forwarded();
            return;
        }

        _ = _connection.SendTextAsync(next.Message).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log("what the extension said could not be written");
                }

                Forwarded();
            },
            TaskScheduler.Default);
    }

    private void Forwarded()
    {
        lock (_forwardGate)
        {
            _forwarding = false;
        }

        Forward();
    }

    // Whether a membership is held now and no release is ending it: asked before the student is asked, after they answer and before the camera.
    private bool StillHeld(Guid membership) =>
        !(_releasing is Guid releasing && releasing == membership) && _effects.Held is { IsActive: true } held && held.Id == membership;

    private async Task ExamWorkAsync()
    {
        await foreach (Func<Task> work in _examWork.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (_disposed)
            {
                continue;
            }

            try
            {
                await work().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Exam work that meets something nobody foresaw is said, and the next message is still handled.
            catch (Exception error)
#pragma warning restore CA1031
            {
                _log($"exam work ended early ({error.GetType().Name})");
            }
        }
    }

    private void Queue(Func<Task> work) => _ = _examWork.Writer.TryWrite(work);

    // Windows said the displays changed, as the indicator on the screen heard it (W35-S23-AC5): the capture service reads them again and
    // sends the topology again, which it does only while capturing, off the interface thread that heard it, as the macOS agent's
    // display-change observer has it (W28-S2-AC4). What reading them throws is said, never thrown into the interface thread.
    private void IndicatorDisplaysChanged()
    {
        // One refresh waiting at most, a second after the first message, however many come meanwhile: Windows says a change once or a few
        // times, and a flood of the message, which any program running as the student can send the window, costs the family's link no more
        // than one topology a second (the security review of W35's fifty-second milestone, L2).
        if (_disposed || Interlocked.Exchange(ref _displaysPending, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_displaysSettle, _time).ConfigureAwait(false);

                // Cleared before the displays are read, so a change said while they are read waits for a refresh of its own.
                _ = Interlocked.Exchange(ref _displaysPending, 0);
                if (!_disposed)
                {
                    _capture.DisplaysChanged();
                    _recording?.DisplaysChanged();
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _ = Interlocked.Exchange(ref _displaysPending, 0);
                _log($"the displays changed and could not be read again ({error.GetType().Name})");
            }
        });
    }

    // A lost connection: the microphone stops at once, whatever else exam work is doing; the camera and the exam carry on.
    private void ExamConnectionLost()
    {
        // Live video stops first, with the connection it was asked on, and is never resumed on the next (W35-S12-AC2): nothing the
        // microphone's stop throws can keep it running. What is held for a flag stays held, and the server asks for the rest (W59-S2-AC4).
        _ = _video?.StopAll();
        _recording?.LinkDropped();
        _exam?.ConnectionLost();
    }

    /// <summary>What the relay is told when live video is asked of a study room.</summary>
    public const string StudyRoomRefusal = "live video is not taken in a study room, which captures its study windows only";

    private static int Number(JsonElement body, string name) =>
        body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : 0;

    private void LiveVideoFailed(string span, string detail)
    {
        if (_connection.Device is { } device && device != Guid.Empty)
        {
            SendExam(Video.LiveVideoController.Failed(_tenant, device, span, detail), "LiveVideoFailed", "live video's failure");
        }
    }

    /// <summary>How much of a recording may wait for its turn on the connection: the two chunks of any size that are ever on their way, and as much again.</summary>
    public const long MostRecordingWaiting = 2_000_000;

    private long _recordingWaiting;

    private void CountConnection() => _ = Interlocked.Increment(ref _connections);

    /// <summary>What the relay is told when it asks for a recording of a room that is not captured whole.</summary>
    public const string StudyRoomNotRecorded = "this computer is not capturing the whole desktop, so a recording would hold more than the room allows";

    // The server asks for it in an assessment room alone; this is the agent's own hold on it (W59-S2-AC5). A recording is of the whole
    // display, and a study room's pictures are of its study windows (ADR-0020), so whatever is held for one goes as well.
    private bool MayRecord(Guid membership, Guid? recording)
    {
        if (_effects.Admitted is not { } admitted || admitted.Membership != membership || admitted.Scope == CaptureScope.FullDesktop)
        {
            return true;
        }

        _ = LetGoOfScreen(StudyRoomNotRecorded);
        _log($"the screen is not kept: {StudyRoomNotRecorded}");
        RecordingFailed(membership, recording, StudyRoomNotRecorded);
        return false;
    }

    private void KeepScreen(Video.RecordingKeep keep)
    {
        if (MayRecord(keep.Membership, null))
        {
            _recording?.Keep(keep);
        }
    }

    // Everything that is held of the screen for a flag, let go of before a release is confirmed: null when it is done, else what to say.
    private string? LetGoOfScreen(string why) =>
        Guarded(() => _recording?.LetGo(why) ?? true, false, "letting go of the screen that was held") ? null : "the recording of the screen did not stop in time, and nothing it still brings is kept";

    // One chunk, on the connection it is for and no other: false where that has gone, and the server asks for it again on the next. Called
    // under the recording's own lock, so it hands the chunk over and waits for nothing.
    private bool SendRecording(Video.RecordingChunkOut chunk)
    {
        try
        {
            return HandOver(chunk);
        }
        finally
        {
            Array.Clear(chunk.Payload);
        }
    }

    private bool HandOver(Video.RecordingChunkOut chunk)
    {
        long? letGo = _recording?.TimesLetGo;
        if (chunk.Connection != Interlocked.Read(ref _connections) || !_connection.Connected || _connection.Device is not { } device || device == Guid.Empty
            || Held is not { } held || held.Id != chunk.Membership)
        {
            return false;
        }

        // A server that asks again and again and reads nothing is given no more than this of the screen to leave waiting.
        if (Interlocked.Read(ref _recordingWaiting) > MostRecordingWaiting)
        {
            return false;
        }

        byte[]? frame = FrameEnvelope.Encode(FrameKind.Recording, new FrameIdentity(_tenant, device, held), 0, chunk.Sequence, _time.GetUtcNow().ToUnixTimeMilliseconds(), chunk.BeginsWithKeyframe, 0, chunk.Payload);
        if (frame is null)
        {
            return false;
        }

        // Asked again when its turn on the connection comes, which on a slow link is seconds later: what was let go of is not sent.
        _ = Interlocked.Add(ref _recordingWaiting, frame.Length);
        _ = _connection.SendBinaryAsync(frame, () => Held?.Id == chunk.Membership && chunk.Connection == Interlocked.Read(ref _connections) && letGo == _recording?.TimesLetGo).ContinueWith(
            sent =>
            {
                _ = Interlocked.Add(ref _recordingWaiting, -frame.Length);
                Array.Clear(frame);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return true;
    }

    private void RecordingFailed(Guid membership, Guid? recording, string detail)
    {
        if (_connection.Device is not { } device || device == Guid.Empty)
        {
            return;
        }

        byte[] message = Video.RecordingWire.Failed(_tenant, device, membership, recording, detail);
        if (Video.RecordingWire.Problem(message) is { } wrong)
        {
            _log($"the recording's failure does not meet the schema ({wrong}), so it was not sent");
            return;
        }

        _ = _connection.SendTextAsync(message).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log("the recording's failure could not be written");
                }
            },
            TaskScheduler.Default);
    }

    private void ExamStarted(JsonElement body)
    {
        if (_exam is null || Id(body, "examSessionId") is not { } session || Id(body, "membershipId") is not { } membership
            || _connection.Device is not { } device || device == Guid.Empty)
        {
            return;
        }

        var start = new ExamStart(
            session,
            membership,
            Effects(body),
            body.TryGetProperty("grantAlreadyGiven", out JsonElement given) && given.ValueKind == JsonValueKind.True,
            body.TryGetProperty("scanRequired", out JsonElement scan) && scan.ValueKind == JsonValueKind.True,
            body.TryGetProperty("grantRefused", out JsonElement refused) && refused.ValueKind == JsonValueKind.True);

        // One exam at a time, so the last one is over whether or not its end has come (W52-S15-AC1, as the Mac's W52-S14-AC1): a question
        // still open for it comes down now, on the receive path, as at its own end, since this start waits its turn behind that question.
        // Only for the membership held: another's start is not this computer's to answer, and takes nothing down.
        if (StillHeld(membership))
        {
            _exam.NextExamArrived(session);
        }

        Queue(async () =>
        {
            // Only for the membership this computer holds, and no release ending it; another's is not this computer's to answer.
            if (await _exam.StartAsync(start, StillHeld).ConfigureAwait(false) is not { } result)
            {
                return;
            }

            // A resumed exam's grant is not reported again: the student was not asked, and the server already holds their answer.
            if (result.ReportGrant)
            {
                SendExam(ExamWire.Grant(_tenant, device, session, result.Grant), "ExamGrantReport", "the exam's grant");
            }

            SendExam(ExamWire.StartAck(_tenant, device, session, result.Outcome), "ExamStartAck", "the exam's start acknowledgement");
        });
    }

    private void ExamEnded(JsonElement body)
    {
        if (_exam is null || Id(body, "examSessionId") is not { } session || _connection.Device is not { } device || device == Guid.Empty)
        {
            return;
        }

        string[] effects = Effects(body);

        // That exam's microphone asked to stop and its question, if it is still on the screen, taken down at once; the end itself waits its
        // turn behind the start, or behind a microphone that is still opening (W57-S3-AC2).
        _exam.EndArrived(session);
        Queue(() =>
        {
            SendExam(ExamWire.EndAck(_tenant, device, session, _exam.End(session, effects)), "ExamEndAck", "the exam's end acknowledgement");
            return Task.CompletedTask;
        });
    }

    private void ListenStarted(JsonElement body)
    {
        if (_exam is null || Id(body, "examSessionId") is not { } session || Id(body, "membershipId") is not { } membership
            || Text(body, "spanId") is not { } span || _connection.Device is not { } device || device == Guid.Empty)
        {
            return;
        }

        // Counted as it arrives: by its turn the connection it was asked on may have gone, and another come.
        long asked = _exam.Connection;
        Queue(() =>
        {
            // Never on a connection that has gone: a span from it is over, and nobody is there to hear. Nor in a study room, whatever a
            // server asks, as live video is refused there: an exam, and so a listening, is an assessment room's alone.
            string? problem = !_connection.Connected ? "the connection the span was asked on has gone"
                : !StillHeld(membership) ? "this computer holds no such membership"
                : _effects.Admitted is { Scope: CaptureScope.StudyWindows } admitted && admitted.Membership == membership ? StudyRoomNotHeard
                : _exam.Listen(session, span, asked, membership);
            if (problem is not null)
            {
                ListeningFailed(session, span, problem);
            }

            return Task.CompletedTask;
        });
    }

    /// <summary>What the relay is told when a teacher asks to listen in a study room.</summary>
    public const string StudyRoomNotHeard = "nobody listens in a study room, which captures its study windows only";

    // A listening span the computer could not open, or whose microphone stopped by itself: told once, naming the span, so one that has
    // ended meanwhile is never taken for the next (W57-S3-AC4).
    private void ListeningFailed(Guid examSession, string span, string why)
    {
        if (_connection.Device is { } device && device != Guid.Empty)
        {
            SendExam(ExamWire.ListenFailed(_tenant, device, examSession, span, why), "ListenFailed", "the listening span's failure");
        }
    }

    // Why the teacher who listens hears nothing, or that it is over (W60-S2-AC1): one lost with its connection is not sent again, since the
    // listening ended with it.
    private void ListeningDiscarded(Guid examSession, string span, ListenDiscard reason)
    {
        if (_connection.Device is { } device && device != Guid.Empty)
        {
            SendExam(ExamWire.ListenDiscarding(_tenant, device, examSession, span, reason), "ListenDiscarding", "why nothing is heard");
        }
    }

    // The camera stopped itself under a notice that said it was on: told in its turn behind the exam work before it, and only if the
    // camera is still off then (ADR-0093, W35-S21-AC2). The check in its turn is what the tests show; the queue keeps that check and the
    // send from straddling a start that opens the camera again, which no test can arrange without a hook.
    private void CameraStoppedItself(Guid examSession, CameraStopReason reason) => Queue(() =>
    {
        ReportCameraStopped(examSession, reason);
        return Task.CompletedTask;
    });

    // A new connection: a camera's stop that still stands is told again, in its turn, since one sent while the link was down is lost
    // and an ordinary reconnect is sent nothing for an exam the agent still holds (ADR-0093 as built, the senior review of W35's
    // forty-eighth milestone). The relay keeps the time it first recorded.
    private void TellStandingStop()
    {
        if (_exam?.StandingStop is { } stop)
        {
            CameraStoppedItself(stop.Exam, stop.Reason);
        }
    }

    /// <summary>
    /// Tells the relay that <paramref name="examSession"/>'s camera stopped itself, only if it is still that exam's camera and still off:
    /// once a start has opened it again, the exam has ended or another has begun, nothing is told. Internal so a test can give it a late turn.
    /// </summary>
    internal void ReportCameraStopped(Guid examSession, CameraStopReason reason)
    {
        if (_exam is null || _connection.Device is not { } device || device == Guid.Empty || !_exam.CameraOffIn(examSession))
        {
            return;
        }

        SendExam(ExamWire.CameraStopped(_tenant, device, examSession, reason), "CameraStopped", "the camera's stop");
    }

    // A listening span's stop: the microphone closed at once, never behind other exam work, and the span never opened after it.
    private void ListenStopped(JsonElement body) => _exam?.StopListening(Text(body, "spanId"));

    private void SendExam(byte[] message, string schema, string what)
    {
        if (ExamWire.Problem(message, schema) is { } wrong)
        {
            _log($"{what} does not meet the schema ({wrong}), so it was not sent");
            return;
        }

        _ = _connection.SendTextAsync(message).ContinueWith(
            sent =>
            {
                if (sent.IsFaulted || sent.IsCanceled || !sent.Result)
                {
                    _log($"{what} could not be written");
                }
            },
            TaskScheduler.Default);
    }

    // An application the room blocks was closed: said to the server as the Mac says it, for the membership it was closed under only, once
    // for each copy that closed (the policy raises it for nothing else, W50-S6).
    private void ReportClosed(Guid membership, string app)
    {
        // The admission read once: a release between two reads must not leave the report half for one membership and half for none.
        if (_effects.Admitted is not { } admission || admission.Membership != membership)
        {
            return;
        }

        _ = SendOwn(
            (tenant, device, admitted) => ExtensionWire.AppBlocked(tenant, device, admitted, app, _time.GetUtcNow()),
            admission.FullTitle ? "ActivityEventFull" : "ActivityEventReduced",
            "the closed application's report");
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

        // An indicator that could not be shown again stops capture, and live video with it: none runs without the indicator. Each step after the
        // effects is guarded, so whatever one throws the admission is still acknowledged (the independent review, W35-S18-AC6, R2-1).
        if (_effects.Held is not { IsActive: true })
        {
            _ = Guarded(() => _video?.StopAll(), "stopping live video threw", "stopping live video when the indicator could not be shown");
            _ = LetGoOfScreen("the student is not admitted here");
        }
        else if (_effects.Admitted?.Membership != membership)
        {
            // Refused, because another room is held: nothing of that one's is touched.
        }
        else if (scope != CaptureScope.FullDesktop)
        {
            // The room is one that is not captured whole now, whatever it was: what is held is of the whole display.
            _ = LetGoOfScreen(StudyRoomNotRecorded);
        }
        else
        {
            // Nothing held for any other membership outlives an admission to this one; the same one again keeps all of it.
            _ = Guarded(() => { _recording?.Admitted(membership); return true; }, false, "letting go of the screen held for another room");
        }

        // A re-admission after a reconnect finds capture already running: the topology is said again for the connection that now has
        // it. A first admission's start has said it already.
        if (running && outcome.Applied.Contains(MembershipEffects.CaptureStart))
        {
            _ = Guarded(() => { _capture.SayTopology(); return true; }, false, "saying the topology again");
        }

        // Admitted on a connection greeted now: the room's conversation opens (a release closed the last one); what the student wrote while
        // nothing could be sent goes, as they were told it would; and the membership's first application list goes at once, not at the next
        // tick.
        if (_effects.Admitted?.Membership == membership)
        {
            _chat?.Begin();
            _ = Guarded(() => { _chat?.SendKept(); return true; }, false, "sending the lines kept while nothing could be sent");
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

        // The exam's camera and microphone stopped before the release is confirmed (CLAUDE.md section 8), the membership marked first so no
        // exam work behind the release opens anything under it; one that would not stop is said as capture not stopped, as on the Mac.
        _releasing = membership;

        // Only a release of the membership held, or with none held, stops what runs for it: an earlier membership's release sent again late
        // never stops the exam or the live video of the one held now (the senior review of the whole of W35, L4). What a slow driver still
        // holds of the earlier one's own exam is stopped, and until Windows has let it go that release is not confirmed (W57).
        bool forHeld = _effects.Held is not { IsActive: true } held || held.Id == membership;
        // Guarded, so nothing either throws keeps the release's own effects from running or its acknowledgement from going: a throw is taken as
        // not stopped, the release stays owed and is sent again (the independent review, W35-S18-AC6, R2-1).
        string? videoRunning = forHeld ? Guarded(() => _video?.StopAll(), "stopping live video threw", "stopping live video for the release") : null;
        string? recordingRunning = forHeld ? LetGoOfScreen("release") : null;
        bool examStopped = Guarded(() => _exam is not { } exam || (forHeld ? exam.StopForRelease() : exam.StopLeftOver(membership)), false, "stopping the exam for the release");
        EffectOutcome outcome = _effects.ApplyRelease(membership, Effects(body));
        string notStopped = string.Join("; ", new[] { examStopped ? null : "the exam's camera or microphone did not stop, or its notice did not clear", videoRunning, recordingRunning }.OfType<string>());
        if (notStopped.Length > 0)
        {
            outcome = new EffectOutcome([.. outcome.Applied.Where(effect => effect != MembershipEffects.CaptureStop)], [.. outcome.Failed, new FailedEffect(MembershipEffects.CaptureStop, notStopped)]);
        }

        Acknowledge(membership, MembershipAcks.Release, MembershipAcks.ReleaseProblem, "release", outcome);

        // Released, so any exam is over: what the child answered for it is kept no longer (W57-S1-AC4). After the acknowledgement, since a
        // file is nothing a release waits for.
        if (forHeld)
        {
            _exam?.ForgetAnswers();
        }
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
        // Each one applied is written down, so a focus a proctor asked for can be followed from the server's record to the agent's (W35-S22-AC9).
        _log(outcome == ReconfigureOutcome.Applied ? $"a capture configuration was applied: {configuration.Describe()}" : $"a capture configuration was not applied ({outcome})");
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
