using Toesig.Agent.Core.Membership;

namespace Toesig.Agent.Core.Exam;

/// <summary>The exam notice on the student's screen, which is also the camera's indicator (W35-S11-AC2, as the Mac's).</summary>
public interface IExamNotice
{
    bool IsShowing { get; }

    /// <summary>Draws <paramref name="line"/>: null when it is on the screen, else why not.</summary>
    string? Show(string line);

    /// <summary>Takes it off the screen: null when it is off, else why it may still be on (an interface that did not answer, say).</summary>
    string? Clear();
}

/// <summary>A device the exam may open, the camera or the microphone. Closing is safe from any thread and when it is already closed.</summary>
public interface IExamDevice
{
    bool IsOn { get; }

    /// <summary>Opens it: null when it is on, else why not.</summary>
    string? Open();

    void Close();
}

/// <summary>What the question asking the student is told: Windows' own camera and microphone settings, and whether the exam scans the room.</summary>
public sealed record ExamQuestion(PrivacyState Camera, PrivacyState Microphone, bool ScanRequired);

/// <summary>Asks the student what they allow for this exam.</summary>
public interface IExamAsk
{
    /// <summary>
    /// The student's answer; null when there is no way to ask on this computer, or the question was taken down unanswered. <paramref name="takenDown"/>
    /// is this question's own, cancelled by the exam's end or a release: the question is then taken off the screen, or never drawn if it is not
    /// on it yet. Nothing is answered.
    /// </summary>
    Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown);
}

/// <summary>An exam the relay started, as it named it.</summary>
public sealed record ExamStart(Guid ExamSession, Guid Membership, IReadOnlyList<string> Effects, bool GrantAlreadyGiven, bool ScanRequired = false);

/// <summary>What starting an exam came to: the grant, whether it is to be reported (never for a resumed exam), and the effects' outcome.</summary>
public sealed record ExamStarted(ExamGrant Grant, bool ReportGrant, EffectOutcome Outcome);

/// <summary>
/// Exam mode on Windows (W35-S11, CLAUDE.md section 8, as the macOS agent's ExamController). The camera and the microphone are opened only
/// for an exam the relay started under the membership this computer holds, asked again after the student answers, and only as its grant
/// allows: Windows' own privacy settings read first and a refusal there reported as the computer's, never worked around. The notice saying
/// what the grant allowed is drawn before the camera opens, and the camera never opens without it; it is redrawn with the camera off if
/// the camera will not open. The microphone opens only for a listening span, never with the exam, and never for a span already stopped. An
/// exam's end stops what it names before it is confirmed; a release stops everything at once, whatever else is happening; a lost connection
/// stops the microphone. Nothing is recorded on the computer. Its state is guarded, so a release or a stop is never kept waiting by a
/// question on the student's screen.
/// </summary>
public sealed class ExamController(IExamNotice notice, IExamDevice camera, IExamDevice microphone, IExamAsk ask, Func<(PrivacyState Camera, PrivacyState Microphone)> privacy, Func<string?> school, Action<string>? log = null)
{
    public const string CameraIndicatorShow = "CAMERA_INDICATOR_SHOW";
    public const string CameraStart = "CAMERA_START";
    public const string CameraStop = "CAMERA_STOP";
    public const string MicStop = "MIC_STOP";
    public const string CameraIndicatorClear = "CAMERA_INDICATOR_CLEAR";

    private static readonly string[] _known = [CameraIndicatorShow, CameraStart, CameraStop, MicStop, CameraIndicatorClear];

    private readonly Lock _gate = new();
    private readonly HashSet<string> _stoppedSpans = new(StringComparer.Ordinal);
    private ExamStart? _active;
    private ExamGrant? _grant;
    // What the notice says the exam allows, read by the camera's own gate without the controller's lock (ADR-0092 decision 4).
    private volatile ExamAllowance _allowance = ExamAllowance.Neither;
    // Whether an exam is held (_active is not null), kept beside every change of it for readers that may not take the lock.
    private volatile bool _examHeld;
    private Guid? _asking;

    // The last stop of the camera's own told for the relay; read through StandingStop, which holds it to the exam running and a camera
    // still off, so it is never cleared by hand.
    private (Guid Exam, CameraStopReason Reason)? _toldStop;

    // The question on the screen's own take-down, for the exam being asked about: cancelled by that exam's end or a release, so a take-down
    // never reaches another exam's question, and one that comes before the question is drawn keeps it from being drawn (the reviews).
    private Action? _askTakeDown;
    private readonly HashSet<Guid> _cancelled = [];

    // The newest exam whose start has arrived for the membership held (W52-S15-AC1): a start for any other has been overtaken, and asks and
    // opens nothing at its turn. Null until a start has arrived.
    private Guid? _newest;

    /// <summary>The exam running, if any.</summary>
    public Guid? Active
    {
        get
        {
            lock (_gate)
            {
                return _active?.ExamSession;
            }
        }
    }

    /// <summary>
    /// Takes down the question for <paramref name="examSession"/> (any exam's when null), unanswered; it counts even if the question is not
    /// on the screen yet, so a release or an end that comes first is never overtaken by it. Safe from any thread.
    /// </summary>
    public void CancelAsk(Guid? examSession = null)
    {
        Action? takeDown;
        lock (_gate)
        {
            // Every exam an end or a release names is kept as cancelled, so a question shown for it later is never shown, and a mark for one
            // exam never overwrites another's.
            if (_cancelled.Count >= 64)
            {
                _cancelled.Clear();
            }

            foreach (Guid session in new[] { examSession ?? _asking ?? _active?.ExamSession }.OfType<Guid>())
            {
                _ = _cancelled.Add(session);
            }

            takeDown = _asking is { } asking && (examSession is null || examSession == asking) ? _askTakeDown : null;
        }

        // Outside the lock, since taking a question down waits for the interface; and never thrown into an exam's end or a release, so
        // nothing a question does can keep a release from stopping the camera (the security review).
        try
        {
            takeDown?.Invoke();
        }
        catch (ObjectDisposedException)
        {
            // Answered in the meantime: there is nothing left to take down.
        }
#pragma warning disable CA1031 // Whatever taking the question down threw is said, never thrown into a release: the exam is already held ended, so nothing the question answers counts.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            log?.Invoke($"the exam's question could not be taken down ({problem.GetType().Name})");
        }
    }

    /// <summary>
    /// Another exam's start has arrived for the membership held (W52-S15-AC1, as the Mac's <c>nextExamArrived</c>, W52-S14-AC1): one exam
    /// runs at a time, so the last is over whether or not its end has come, and a question still open for it comes down now, on the relay's
    /// receive path, as for that exam's own end. The start itself waits its turn behind the question, which is why it cannot be left to take
    /// it down, and any start older than this one asks nothing and opens nothing at its turn. Safe from any thread.
    /// </summary>
    public void NextExamArrived(Guid examSession)
    {
        Guid? earlier;
        lock (_gate)
        {
            _newest = examSession;
            earlier = _asking is { } asking && asking != examSession ? asking : null;
        }

        if (earlier is { } over)
        {
            CancelAsk(over);
        }
    }

    // Whether no other exam's start has arrived since this one's. Called holding the gate.
    private bool Newest(Guid examSession) => _newest is null || _newest == examSession;

    /// <summary>What an exam's start says when a newer exam's start overtook it (W52-S15-AC1), in the Mac's words.</summary>
    public const string Overtaken = "another exam started before this one could, so nothing of this one was started";

    /// <summary>Whether the notice says the camera is on: the camera opens, and stays open, only while it does (ADR-0092 decision 4).</summary>
    public bool SaysCameraOn => StudentExamCopy.HasCamera(_allowance);

    /// <summary>
    /// Whether the camera may be on: an exam is held and its notice says the camera is on, which bounds it, since the camera opens and stays
    /// open only while the notice says so (ADR-0092 decision 4). What the notification-area icon says, so it never says less than the notice
    /// (the independent review, W35-S18-AC6, R7-1); read without a lock, since the interface thread asks and a camera's open can hold the
    /// exam's lock for as long as its driver takes.
    /// </summary>
    public bool CameraMayBeOn => _examHeld && SaysCameraOn;

    /// <summary>
    /// Starts the exam the relay named: nothing unless <paramref name="stillHeld"/> says its membership is held, asked before the student is
    /// asked and again after they answer; then the grant decided and each effect applied in order. Null when it is not this computer's to
    /// answer (another membership, or none held).
    /// </summary>
    public async Task<ExamStarted?> StartAsync(ExamStart start, Func<Guid, bool> stillHeld)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(stillHeld);
        if (!stillHeld(start.Membership))
        {
            return null;
        }

        bool askNow;
        ExamGrant? grant;
        lock (_gate)
        {
            // Overtaken while it waited its turn (W52-S15-AC1): a newer exam's start has arrived, so this one asks the child nothing and
            // opens nothing, and leaves the exam running, which the newer start then replaces.
            if (!Newest(start.ExamSession))
            {
                return Nothing(start, Overtaken);
            }

            bool sameExam = _active?.ExamSession == start.ExamSession && _grant is not null;
            if (!sameExam && _active is not null && (camera.IsOn || microphone.IsOn))
            {
                // A new exam replaces the last, whose end never came: what the last opened is closed first, so nothing it opened goes on
                // under the new exam's notice (the security review of the camera).
                microphone.Close();
                camera.Close();
            }

            _active = start;
            _examHeld = true;
            grant = sameExam ? _grant : null;

            // A new exam says nothing of a camera until its own grant: what the last exam allowed is not this one's, so the icon and the
            // camera's gate read the camera as off, and a notice still drawn for the exam this one replaces is drawn again saying so (both
            // reviews of W44's own diff; R4-3).
            if (!sameExam && StudentExamCopy.HasCamera(_allowance))
            {
                _allowance = ExamAllowance.Neither;
                if (notice.IsShowing)
                {
                    _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
                }
            }
            askNow = grant is null && !start.GrantAlreadyGiven;
            if (askNow)
            {
                _asking = start.ExamSession;
            }
        }

        bool resumed = grant is null && start.GrantAlreadyGiven;
        bool answered = false;
        if (grant is null)
        {
            if (askNow)
            {
                try
                {
                    (grant, answered) = await Ask(start).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A question that could not be shown is the computer unable to ask, never a question left open for ever.
                catch (Exception)
#pragma warning restore CA1031
                {
                    grant = new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, "this computer could not ask the student");
                }
                finally
                {
                    lock (_gate)
                    {
                        // Its own mark only: another exam's start may be asking by now, and a release has to find that question to take it down.
                        if (_asking == start.ExamSession)
                        {
                            _asking = null;
                        }
                    }
                }
            }
            else
            {
                grant = Resumed();
            }
        }

        lock (_gate)
        {
            if (_asking == start.ExamSession)
            {
                _asking = null;
            }

            bool overtaken = !Newest(start.ExamSession);
            bool ended = _cancelled.Remove(start.ExamSession) || _active?.ExamSession != start.ExamSession || overtaken;
            if (ended || !stillHeld(start.Membership))
            {
                // Ended, released, cancelled or overtaken by the next exam's start while the student was being asked: nothing is opened for it.
                // The student's answer, if they gave one, is still reported, as the Mac reports it: the proctor needs it even when every
                // effect failed.
                if (_active?.ExamSession == start.ExamSession && !camera.IsOn)
                {
                    _active = null;
                    _examHeld = false;
                    _allowance = ExamAllowance.Neither;
                    _grant = null;
                }

                return new ExamStarted(
                    answered ? grant : new ExamGrant(GrantState.NotRequested, GrantState.NotRequested, overtaken ? Overtaken : "the exam ended before the student answered"),
                    answered,
                    new EffectOutcome([], [.. start.Effects.Select(effect => new FailedEffect(effect, overtaken ? Overtaken : "the exam ended, or its membership was released, before the student answered"))]));
            }

            _grant = grant;
            _allowance = StudentExamCopy.Allowance(grant);
            return new ExamStarted(grant, !resumed, Apply(start.Effects, grant, () => stillHeld(start.Membership), ending: false));
        }
    }

    /// <summary>
    /// The exam's end: what it names is stopped before it is confirmed. An end for another exam than the one running is acknowledged and
    /// changes nothing. The exam is forgotten once its camera is off, and its microphone closed with it.
    /// </summary>
    public EffectOutcome End(Guid examSession, IReadOnlyList<string> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        lock (_gate)
        {
            if (_active?.ExamSession != examSession)
            {
                return new EffectOutcome([.. effects.Where(_known.Contains)], [.. effects.Where(effect => !_known.Contains(effect)).Select(effect => new FailedEffect(effect, Unknown(effect)))]);
            }

            EffectOutcome outcome = Apply(effects, _grant ?? new ExamGrant(GrantState.NotRequested, GrantState.NotRequested), () => true, ending: true);
            if (!camera.IsOn)
            {
                microphone.Close();
                _active = null;
                _examHeld = false;
                _allowance = ExamAllowance.Neither;
                _grant = null;
            }

            return outcome;
        }
    }

    /// <summary>Whether a listening span may open the microphone: an exam running, the student not still being asked, and the microphone granted.</summary>
    public bool MayListen(Guid examSession)
    {
        lock (_gate)
        {
            return _active?.ExamSession == examSession && _asking is null && _grant?.Mic == GrantState.Granted;
        }
    }

    /// <summary>A listening span starts: the microphone opened only if it may be, and never for a span already stopped. Null when it is on, else why not.</summary>
    public string? Listen(Guid examSession, string span)
    {
        lock (_gate)
        {
            if (_stoppedSpans.Contains(span))
            {
                return "the listening span had already been stopped";
            }

            if (!(_active?.ExamSession == examSession && _asking is null && _grant?.Mic == GrantState.Granted))
            {
                return _active?.ExamSession != examSession ? "no exam is running under that session"
                    : _grant?.Mic == GrantState.Granted ? "the student is still being asked"
                    : "the microphone was not granted for this exam";
            }

            // The microphone never opens without the notice on the screen saying a teacher can listen (the security review of W35-S11).
            if (!microphone.IsOn && !notice.IsShowing)
            {
                return "the exam notice is not on the screen, so the microphone is not opened";
            }

            return microphone.IsOn ? null : microphone.Open();
        }
    }

    /// <summary>A listening span stops, whatever its reason: the microphone closed at once, and the span never opened again. Safe from any thread.</summary>
    public void StopListening(string? span)
    {
        lock (_gate)
        {
            if (span is not null)
            {
                if (_stoppedSpans.Count >= 256)
                {
                    _stoppedSpans.Clear();
                }

                _ = _stoppedSpans.Add(span);
            }

            microphone.Close();
        }
    }

    /// <summary>A lost connection: the microphone stops at once (a disconnected agent has no one listening); the camera and the exam carry on, as on the Mac.</summary>
    public void ConnectionLost() => microphone.Close();

    /// <summary>A release (CLAUDE.md section 8): the question taken down, the microphone and the camera stopped and the notice cleared, at once. True when all of it went.</summary>
    public bool StopForRelease()
    {
        CancelAsk();
        lock (_gate)
        {
            // The newest exam was the released membership's: the next membership's exams are its own (the security review of W53, finding 4).
            // Cleared whether or not the release then stops everything: a start already queued for the released membership is held off by
            // its own check that the membership is still held, and nothing is asked or opened for it.
            _newest = null;
            microphone.Close();
            camera.Close();
            string? notCleared = camera.IsOn || microphone.IsOn ? "a device is still on" : notice.Clear();
            bool stopped = !camera.IsOn && !microphone.IsOn && notCleared is null && !notice.IsShowing;
            if (stopped)
            {
                _active = null;
                _examHeld = false;
                _allowance = ExamAllowance.Neither;
                _grant = null;
            }

            return stopped;
        }
    }

    // A start that asks and opens nothing, every effect failed for the reason given, and no grant reported as anyone's answer.
    private static ExamStarted Nothing(ExamStart start, string why) =>
        new(new ExamGrant(GrantState.NotRequested, GrantState.NotRequested, why), false, new EffectOutcome([], [.. start.Effects.Select(effect => new FailedEffect(effect, why))]));

    // Restarted inside an exam the student already answered: not asked again, Windows' settings still have their say. The camera alone: the
    // relay's word that the student allowed it covers the camera (ADR-0094), and nothing on this computer asked about a microphone, which this
    // agent does not have, so a resume grants none, for the reason the question gives. Until 2026-12-15 Windows' own microphone setting was
    // read as the student's answer, so the notice told the child a teacher could listen (the independent review, W35-S18-AC6, R4-1).
    private ExamGrant Resumed()
    {
        (PrivacyState cameraPrivacy, _) = privacy();
        return new ExamGrant(
            cameraPrivacy == PrivacyState.Allowed ? GrantState.Granted : GrantState.Unavailable,
            GrantState.Unavailable,
            Blocked(cameraPrivacy, PrivacyState.Allowed) ?? ExamQuestionCopy.MicrophoneNotBuilt);
    }

    // The student asked, unless the exam was cancelled before the question could be shown; true when they answered.
    private async Task<(ExamGrant Grant, bool Answered)> Ask(ExamStart start)
    {
        (PrivacyState cameraPrivacy, PrivacyState micPrivacy) = privacy();
        CancellationTokenSource takeDown;
        lock (_gate)
        {
            // The next exam's start marks this one cancelled too, since this one is the exam being asked about by then (NextExamArrived).
            if (_cancelled.Contains(start.ExamSession))
            {
                return (new ExamGrant(GrantState.NotRequested, GrantState.NotRequested, "the exam ended before the student answered"), false);
            }

            // Made under the same lock as the check above, so an end, a release or the next exam's start either came first and is seen there,
            // or finds this.
            takeDown = new CancellationTokenSource();
            _askTakeDown = takeDown.Cancel;
        }

        ExamGrant? answer;
        try
        {
            // Carried on away from whichever thread answered (a window's own, say), so this controller's lock is never taken on it.
            answer = await ask.AskAsync(new ExamQuestion(cameraPrivacy, micPrivacy, start.ScanRequired), takeDown.Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            lock (_gate)
            {
                if (_askTakeDown is { } current && ReferenceEquals(current.Target, takeDown))
                {
                    _askTakeDown = null;
                }
            }

            takeDown.Dispose();
        }

        if (answer is null)
        {
            // Taken down by the exam's end, a release or the next exam's start (which marks it cancelled) is nobody's answer; otherwise the
            // computer could not ask. StartAsync says which it was.
            lock (_gate)
            {
                if (_cancelled.Contains(start.ExamSession) || _active?.ExamSession != start.ExamSession)
                {
                    return (new ExamGrant(GrantState.NotRequested, GrantState.NotRequested, "the exam ended before the student answered"), false);
                }
            }

            return (new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, "this computer could not ask the student"), true);
        }

        // What Windows refuses stays refused by the computer, whatever the student said, and is reported as the computer's.
        return (new ExamGrant(
            cameraPrivacy == PrivacyState.Allowed ? answer.Camera : GrantState.Unavailable,
            micPrivacy == PrivacyState.Allowed ? answer.Mic : GrantState.Unavailable,
            Blocked(cameraPrivacy, micPrivacy) ?? answer.Detail), true);
    }

    private static string? Blocked(PrivacyState cameraPrivacy, PrivacyState micPrivacy)
    {
        var refused = new List<string>();
        if (cameraPrivacy != PrivacyState.Allowed)
        {
            refused.Add($"the camera ({cameraPrivacy})");
        }

        if (micPrivacy != PrivacyState.Allowed)
        {
            refused.Add($"the microphone ({micPrivacy})");
        }

        return refused.Count == 0 ? null : $"Windows' privacy settings refuse {string.Join(" and ", refused)} to this agent";
    }

    // Called holding the gate.
    private EffectOutcome Apply(IReadOnlyList<string> effects, ExamGrant grant, Func<bool> stillHeld, bool ending)
    {
        var applied = new List<string>();
        var failed = new List<FailedEffect>();
        foreach (string effect in effects)
        {
            string? problem;
            try
            {
                problem = effect switch
                {
                    CameraIndicatorShow => notice.Show(StudentExamCopy.Notice(school(), _allowance)),
                    CameraStart => ending ? "an exam's end never opens the camera" : stillHeld() ? StartCamera(grant) : "the membership was released, so the camera was not opened",
                    CameraStop => Stopped(camera),
                    MicStop => Stopped(microphone),
                    CameraIndicatorClear => camera.IsOn ? "the camera is still on, so its notice stays" : Cleared(),
                    _ => Unknown(effect),
                };
            }
#pragma warning disable CA1031 // A device that fails in a way nobody foresaw is that effect failed, by its kind, and the acknowledgement still goes.
            catch (Exception error)
#pragma warning restore CA1031
            {
                problem = $"{effect} failed: {error.GetType().Name}";
            }

            if (problem is null)
            {
                applied.Add(effect);
            }
            else
            {
                failed.Add(new FailedEffect(effect, problem.Length > 200 ? problem[..200] : problem));
            }
        }

        return new EffectOutcome(applied, failed);
    }

    private string? StartCamera(ExamGrant grant)
    {
        if (grant.Camera != GrantState.Granted)
        {
            return grant.Camera == GrantState.Refused ? "the student did not grant the camera for this session" : $"the camera was not available on this computer ({grant.Detail ?? "not granted"})";
        }

        if (camera.IsOn)
        {
            return null;
        }

        // The notice says the camera is on before it is, and the camera never opens without it on the screen: drawn from the grant again,
        // never from an allowance a failed or stopped camera left saying it is off (the security review of the camera).
        _allowance = StudentExamCopy.Allowance(grant);
        string? notShown = notice.Show(StudentExamCopy.Notice(school(), _allowance));
        if (notShown is not null || !notice.IsShowing)
        {
            return $"the exam notice is not on the screen ({notShown ?? "not seen"}), so the camera was not opened";
        }

        if (camera.Open() is { } notStarted)
        {
            _allowance = StudentExamCopy.WithoutCamera(_allowance);
            _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
            return $"the camera would not open ({notStarted})";
        }

        return null;
    }

    /// <summary>
    /// Raised, holding nothing, when the camera stopped itself under a notice that said it was on: the exam running and the reason, for the
    /// relay to be told (ADR-0093, W35-S21-AC2). The one told sends it in its turn, and only if <see cref="CameraOffIn"/> still says so.
    /// </summary>
    public event Action<Guid, CameraStopReason>? CameraStoppedItself;

    /// <summary>
    /// Whether <paramref name="examSession"/> is the exam running and the camera is off now: asked again before a stop is told, so a stop
    /// whose turn comes once a start has opened the camera again, the exam has ended or another has begun is never told (ADR-0093).
    /// </summary>
    public bool CameraOffIn(Guid examSession)
    {
        lock (_gate)
        {
            return _active?.ExamSession == examSession && !camera.IsOn;
        }
    }

    /// <summary>
    /// The camera's stop on its own that still stands, the exam and why, or none: the last one told, while that exam is still the one
    /// running and the camera still off. What a new connection tells the relay again, since a stop sent while the link was down is lost
    /// and an ordinary reconnect is sent nothing for an exam the agent still holds (ADR-0093 as built).
    /// </summary>
    public (Guid Exam, CameraStopReason Reason)? StandingStop
    {
        get
        {
            lock (_gate)
            {
                return _toldStop is { } stop && _active?.ExamSession == stop.Exam && !camera.IsOn ? stop : null;
            }
        }
    }

    /// <summary>
    /// The camera stopped itself (ADR-0092 decision 4: the notice left the screen, the membership ended or the camera failed): while an
    /// exam is running, the notice is drawn again saying the camera is off, so it never says the camera is on when it is not, and the relay
    /// is to be told why (ADR-0093). Only when the notice said the camera was on: a stop said again, or late, draws and tells nothing.
    /// </summary>
    public void CameraStopped(CameraStop stop)
    {
        ArgumentNullException.ThrowIfNull(stop);
        Guid exam;
        lock (_gate)
        {
            if (_active is null || camera.IsOn || !StudentExamCopy.HasCamera(_allowance))
            {
                return;
            }

            exam = _active.ExamSession;
            _toldStop = (exam, stop.Reason);
            _allowance = StudentExamCopy.WithoutCamera(_allowance);
            _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
        }

        // Outside the lock: the one told queues a message, and nothing it does may hold the exam's state. What it throws, the camera's
        // own catch keeps from its timer.
        CameraStoppedItself?.Invoke(exam, stop.Reason);
    }

    private static string? Stopped(IExamDevice device)
    {
        device.Close();
        return device.IsOn ? "it did not stop" : null;
    }

    // Cleared, or why not: a clear that could not say it worked is never taken as one that did.
    private string? Cleared() => notice.Clear() ?? (notice.IsShowing ? "the notice did not clear" : null);

    private static string Unknown(string effect) => $"this agent build does not know {(effect.Length > 40 ? effect[..40] : effect)}";
}
