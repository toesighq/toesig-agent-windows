using Toesig.Agent.Core.Membership;

namespace Toesig.Agent.Core.Exam;

/// <summary>The exam notice on the student's screen, which is also the camera's and the microphone's indicator (W35-S11-AC2, as the Mac's).</summary>
public interface IExamNotice
{
    bool IsShowing { get; }

    /// <summary>Draws <paramref name="line"/>: null when it is on the screen, else why not.</summary>
    string? Show(string line);

    /// <summary>Takes it off the screen: null when it is off, else why it may still be on (an interface that did not answer, say).</summary>
    string? Clear();
}

/// <summary>The exam's camera, as its controller drives it. Closing is safe from any thread and when it is already closed.</summary>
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

    /// <summary>
    /// Why this computer has no camera, or null where it lists one, asking the student nothing and opening none: a no the server already holds
    /// is never said of a camera that is not there, and a list that cannot be read is said as that (W49-S14). May wait for a driver; nothing
    /// is thrown.
    /// </summary>
    string? WhyNoCamera();
}

/// <summary>An exam the relay started, as it named it.</summary>
public sealed record ExamStart(Guid ExamSession, Guid Membership, IReadOnlyList<string> Effects, bool GrantAlreadyGiven, bool ScanRequired = false, bool GrantRefused = false);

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
/// question on the student's screen. What may stop a listening waits for nothing at all (W57-S3-AC2): the spans, the exams over and the
/// connection are under a small lock of their own, held only for as long as it takes to write them down and to ask the microphone to stop,
/// and an opening begins only under it, so whatever ends a listening either comes first and is seen, or finds the opening and stops it.
/// What a child answered is kept for that exam alone, before it is reported (W57-S1-AC4): after a restart it is followed, whatever the
/// server says, and with no record of it the child is asked again: neither device opens on the server's word (D322).
/// </summary>
public sealed class ExamController(IExamNotice notice, IExamDevice camera, IExamMicrophone microphone, IExamAsk ask, Func<(PrivacyState Camera, PrivacyState Microphone)> privacy, Func<string?> school, Action<string>? log = null, ExamAnswers? answers = null)
{
    public const string CameraIndicatorShow = "CAMERA_INDICATOR_SHOW";
    public const string CameraStart = "CAMERA_START";
    public const string CameraStop = "CAMERA_STOP";
    public const string MicStop = "MIC_STOP";
    public const string CameraIndicatorClear = "CAMERA_INDICATOR_CLEAR";

    private static readonly string[] _known = [CameraIndicatorShow, CameraStart, CameraStop, MicStop, CameraIndicatorClear];

    private readonly Lock _gate = new();

    // What ends a listening, under a lock of its own, taken alone or inside the gate and never the other way round, and never held while
    // anything is waited for: the spans stopped, the exams whose end has arrived, the newest exam whose start has, which connection this is,
    // and the listening under way.
    private readonly Lock _listeningGate = new();
    private readonly HashSet<string> _stoppedSpans = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _over = [];
    private Guid? _newestToHear;
    private long _connection;
    private (Guid Exam, string Span, IMicrophoneOpening Opening, ListenReport Report)? _listening;
    private ExamStart? _active;
    private ExamGrant? _grant;
    // The grant that stands for a no the server holds, so that it is never reported back to it. Under the gate.
    private ExamGrant? _heldByServer;
    // What the notice says the exam allows, read by the camera's own gate without the controller's lock (ADR-0092 decision 4).
    private volatile ExamAllowance _allowance = ExamAllowance.Neither;
    // Whether an exam is held (_active is not null), kept beside every change of it for readers that may not take the lock.
    private volatile bool _examHeld;

    // Whether the microphone the student allowed has gone from the computer since, as the last look at Windows' list found it: until one is
    // back, nothing on the screen says that a teacher can listen, and none is opened (W60-S5-AC5, O33). Under the gate.
    private bool _microphoneGone;
    private Guid? _asking;

    // The exams another exam's start replaced while Windows still held a device of theirs, by membership and exam: until it has let go,
    // neither that membership's release nor that exam's end is confirmed (both third reviews of W57). Under the gate.
    private readonly HashSet<(Guid Membership, Guid Exam)> _cameraLeftBy = [];
    private readonly HashSet<(Guid Membership, Guid Exam)> _microphoneLeftBy = [];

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
        // First, and waiting for nothing: a teacher who listens in the last exam does not go on into the next one's question.
        lock (_listeningGate)
        {
            _newestToHear = examSession;
            if (_listening is { } listening && listening.Exam != examSession)
            {
                Silence();
            }
        }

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

    /// <summary>
    /// The end of <paramref name="examSession"/> has arrived (W57-S3-AC2): its microphone is asked to stop now, on the relay's receive path,
    /// and never opened for it again, and its question is taken down; the end itself is applied in its turn, behind whatever the exam's work
    /// is doing, an opening of that microphone included. Safe from any thread.
    /// </summary>
    public void EndArrived(Guid examSession)
    {
        lock (_listeningGate)
        {
            if (_over.Count >= 64)
            {
                _over.Clear();
            }

            _ = _over.Add(examSession);
            if (_listening?.Exam == examSession)
            {
                Silence();
            }
        }

        CancelAsk(examSession);
    }

    // The microphone asked to stop and its listening forgotten, waiting for nothing. Called holding the listening's gate.
    private void Silence()
    {
        _listening = null;
        microphone.AskToStop();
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
    /// Whether a teacher may listen: an exam is held and its notice says so. The microphone opens, and stays open, only while it does
    /// (W57-S3-AC1), and the notification-area icon says no less (W57-S4-AC2). Read without a lock, as the camera's is.
    /// </summary>
    public bool SaysMayListen => _examHeld && StudentExamCopy.HasMicrophone(_allowance);

    /// <summary>Whether an exam is held, whatever it opened: for the icon's menu, which says that one is running (W60-S5-AC5, O26). Read without a lock.</summary>
    public bool ExamIsRunning => _examHeld;

    /// <summary>Whether the microphone is open now, or not yet let go: for the icon's menu alone, read without a lock.</summary>
    public bool MicrophoneIsOpen => microphone.IsOn;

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

        // A no that the server holds is final (W49-S14): it stands over whatever this computer has kept or holds, so nothing below it is asked
        // or followed. Why there is no camera, if there is none, is looked at here, before the lock, since listing one may wait for a driver;
        // one that is on is there, and none is listed.
        string? noCamera = start.GrantRefused && !camera.IsOn ? ask.WhyNoCamera() : null;

        // What this child answered for this exam on this computer, before the agent started again; read before the lock, being a file.
        ExamAnswer? kept = answers?.Read(start.ExamSession);
        bool askNow, sameExam;
        ExamGrant? grant, serversNo = null;
        lock (_gate)
        {
            // Overtaken while it waited its turn (W52-S15-AC1): a newer exam's start has arrived, so this one asks the child nothing and
            // opens nothing, and leaves the exam running, which the newer start then replaces.
            if (!Newest(start.ExamSession))
            {
                return Nothing(start, Overtaken);
            }

            sameExam = _active?.ExamSession == start.ExamSession && _grant is not null;
            if (!sameExam && _active is not null && (camera.IsOn || microphone.IsOn))
            {
                // A new exam replaces the last, whose end never came: what the last opened is closed first, so nothing it opened goes on
                // under the new exam's notice (the security review of the camera).
                CloseMicrophone();
                camera.Close();
                LeftOn(_active);
            }

            _active = start;
            _examHeld = true;

            // Another exam's question looks for a microphone of its own, so what the last look found is not this exam's.
            _microphoneGone = sameExam && _microphoneGone;

            // Never the last exam's under this one's name: a start that ends before its own grant would leave it to be found there.
            ExamGrant? before = sameExam ? _grant : null;
            _grant = grant = before;

            if (start.GrantRefused)
            {
                // The child's no was to the camera only where they were asked about one: not where this computer has none now, nor had none
                // then, by what it holds or kept of this exam.
                serversNo = RefusedBefore(noCamera ?? (
                    before is { Camera: GrantState.Unavailable } ? before.CameraDetail ?? CameraCopy.NoneThen
                    : kept is { Camera: GrantState.Unavailable } ? CameraCopy.NoneThen
                    : null));

                // Whatever this exam had opened is closed: the server's no says that neither device may be on for it.
                if (camera.IsOn || microphone.IsOn)
                {
                    CloseMicrophone();
                    camera.Close();
                }

                _grant = grant = _heldByServer = serversNo;
            }

            // A new exam says nothing of a camera or of listening until its own grant: what the last exam allowed is not this one's, so the
            // icon and both devices' gates read them as off, and a notice still drawn for the exam this one replaces is drawn again saying
            // so (both reviews of W44's own diff; R4-3; since W57 for an exam that allowed a microphone alone as well).
            if (!sameExam && _allowance != ExamAllowance.Neither)
            {
                _allowance = ExamAllowance.Neither;
                if (notice.IsShowing)
                {
                    _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
                }
            }

            // With no record of this child's own answer the child is asked, whatever the server says was answered: neither device opens on
            // the server's word alone (W60-S3-AC1, D322; the microphone since D297).
            askNow = grant is null && kept is null;
            if (askNow)
            {
                _asking = start.ExamSession;
            }
        }

        // Kept as the child's own answer is, so that a no stays a no whatever is said later, and no earlier yes stays on the disk. A camera
        // the child was asked about is kept as one they were asked about, though it cannot be listed as the no arrives.
        if (serversNo is not null)
        {
            GrantState sees = kept is { Camera: GrantState.Granted or GrantState.Refused } ? GrantState.Refused : Said(serversNo.Camera);
            answers?.Keep(new ExamAnswer(start.ExamSession, sees, Said(serversNo.Mic)));
        }

        // The grant of an exam the agent started again in is told again unless the server says it has it, since the first report may have been
        // lost with the connection; and told whatever the server says where the child was asked again or had said no.
        bool resumed = grant is null && start.GrantAlreadyGiven && kept is not null && kept.Camera != GrantState.Refused;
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
                    grant = ExamGrant.Neither(GrantState.Unavailable, "this computer could not ask the student");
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
                (grant, answered) = (Followed(kept!), !resumed);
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
                // effect failed. It is not kept: whatever ended the exam may have forgotten the answer before the child's was written.
                if (askNow || serversNo is not null)
                {
                    answers?.Forget(start.ExamSession);
                }

                if (_active?.ExamSession == start.ExamSession && !camera.IsOn && !microphone.IsOn)
                {
                    _active = null;
                    _examHeld = false;
                    _allowance = ExamAllowance.Neither;
                    _grant = null;
                }

                return new ExamStarted(
                    answered ? grant : ExamGrant.Neither(GrantState.NotRequested, overtaken ? Overtaken : "the exam ended before the student answered"),
                    answered,
                    new EffectOutcome([], [.. start.Effects.Select(effect => new FailedEffect(effect, overtaken ? Overtaken : "the exam ended, or its membership was released, before the student answered"))]));
            }

            _grant = grant;
            _allowance = Allowance(grant);

            // A notice already up, and not named by this start, is drawn again saying that both are off.
            if (serversNo is not null && notice.IsShowing)
            {
                _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
            }

            EffectOutcome outcome = UnderItsNotice(start, grant, stillHeld, sameExam);
            if (!sameExam)
            {
                log?.Invoke($"an exam started: the camera is {(camera.IsOn ? "on" : "off")}, and a teacher {(StudentExamCopy.HasMicrophone(_allowance) ? "can" : "cannot")} listen{(serversNo is null ? "" : ", since the student had already said no")}");
            }

            // No answer is told for a no the server holds already, then or at a later start of the same exam while this agent runs.
            return new ExamStarted(grant, !resumed && !ReferenceEquals(grant, _heldByServer), outcome);
        }
    }

    // The start's effects, with the exam's notice on the screen before any other of them whether or not the start names it. A server names
    // only what it is still owed, so to an agent that starts again in the middle of an exam on a computer with no camera it names the
    // camera's start alone (W57's first look through the development stack): an exam went on with nothing on the screen saying so, and
    // nobody could be heard under a notice that was not there. Only what the start names is reported. Called holding the gate.
    private EffectOutcome UnderItsNotice(ExamStart start, ExamGrant grant, Func<Guid, bool> stillHeld, bool sameExam)
    {
        bool Held() => stillHeld(start.Membership);
        if (start.Effects.Contains(CameraIndicatorShow) || (sameExam && notice.IsShowing))
        {
            return Apply(start.Effects, grant, Held, ending: false);
        }

        EffectOutcome outcome = Apply([CameraIndicatorShow, .. start.Effects], grant, Held, ending: false);
        if (outcome.Failed.FirstOrDefault(failed => failed.Effect == CameraIndicatorShow) is { } unseen)
        {
            log?.Invoke($"the exam's notice, which its start did not name, could not be shown: {unseen.Detail}");
        }

        return new EffectOutcome([.. outcome.Applied.Where(effect => effect != CameraIndicatorShow)], [.. outcome.Failed.Where(failed => failed.Effect != CameraIndicatorShow)]);
    }

    // The grant of an exam whose student the server says has already said no. It is not sent back to the server that holds it. Where there is no camera, or was none to ask
    // about, the no was never a no to a camera (the Mac's review of W49-S14), and why there is none is kept with it.
    private static ExamGrant RefusedBefore(string? noCamera) =>
        noCamera is null ? new(GrantState.Refused, GrantState.Refused) : new(GrantState.Unavailable, GrantState.Refused, noCamera);

    // What a driver has not let go in time as another exam's start replaces this one: kept against the exam replaced, so nothing says it stopped
    // until it has. One replaced while a driver still holds an earlier exam's device is kept too, though it opened none, which only waits
    // longer. Called holding the gate, once both devices have been asked to close.
    private void LeftOn(ExamStart last)
    {
        if (camera.IsOn)
        {
            _ = _cameraLeftBy.Add((last.Membership, last.ExamSession));
        }

        if (microphone.IsOn)
        {
            _ = _microphoneLeftBy.Add((last.Membership, last.ExamSession));
        }
    }

    // A device Windows has let go is nobody's any more. Called holding the gate and never the listening's own, since asking the camera waits
    // for whatever its driver is doing.
    private void LetGo()
    {
        if (!camera.IsOn)
        {
            _cameraLeftBy.Clear();
        }

        if (!microphone.IsOn)
        {
            _microphoneLeftBy.Clear();
        }
    }

    /// <summary>
    /// The exam's end: what it names is stopped before it is confirmed. An end for another exam than the one running changes nothing, and is
    /// acknowledged unless a driver still holds a device of that exam's. Its microphone is closed first, named or not, since nobody may listen in an exam that is over; the exam is forgotten
    /// once Windows has let both devices go, so an end sent again finds what is still on (W57-S3-AC2).
    /// </summary>
    public EffectOutcome End(Guid examSession, IReadOnlyList<string> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);

        // The exam is over, so what the child answered for it is kept no longer.
        answers?.Forget(examSession);
        lock (_gate)
        {
            if (_active?.ExamSession != examSession)
            {
                LetGo();
                bool cameraLeft = _cameraLeftBy.Any(left => left.Exam == examSession), microphoneLeft = _microphoneLeftBy.Any(left => left.Exam == examSession);
                string? Problem(string effect) => effect switch
                {
                    CameraStop when cameraLeft => NotStopped,
                    MicStop when microphoneLeft => NotStopped,
                    CameraIndicatorClear when cameraLeft || microphoneLeft => "a device of this exam's is still on",
                    _ => _known.Contains(effect) ? null : Unknown(effect),
                };
                return new EffectOutcome([.. effects.Where(effect => Problem(effect) is null)], [.. effects.Where(effect => Problem(effect) is not null).Select(effect => new FailedEffect(effect, Problem(effect)!))]);
            }

            CloseMicrophone();
            EffectOutcome outcome = Apply(effects, _grant ?? new ExamGrant(GrantState.NotRequested, GrantState.NotRequested), () => true, ending: true);
            if (!camera.IsOn && !microphone.IsOn)
            {
                Over("the exam ended");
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

    /// <summary>
    /// The connection this computer is on, counted: read as a listening span arrives and given to <see cref="Listen"/> with it, so a span
    /// asked on a connection that has gone since opens nothing, whatever connection there is by then.
    /// </summary>
    public long Connection
    {
        get
        {
            lock (_listeningGate)
            {
                return _connection;
            }
        }
    }

    /// <summary>
    /// A listening span starts: the microphone opened only if it may be, and never for a span already stopped. Null once it is open, else why
    /// not. Its opening is begun under this controller's locks and waited for outside them, five seconds at the most, so nothing that stops
    /// it waits for a driver (W57-S3-AC2). <paramref name="membership"/> is the one the span was asked under: an exam is listened in under its
    /// own membership and no other.
    /// </summary>
    public string? Listen(Guid examSession, string span, long? connection = null, Guid? membership = null)
    {
        ArgumentNullException.ThrowIfNull(span);

        // Asked before the lock is taken, since both may ask the interface: why the microphone itself would refuse, and whether the notice
        // shows at all. The microphone's own door asks again, with nothing between its answer and the device.
        string? refused = microphone.Refuses() ?? (notice.IsShowing ? null : MicrophoneCopy.NoticeUnseen);
        IMicrophoneOpening opening;
        lock (_gate)
        {
            if (_active?.ExamSession != examSession)
            {
                return "no exam is running under that session";
            }

            if (membership is { } named && named != _active.Membership)
            {
                return "the exam running is another membership's";
            }

            if (_asking is not null)
            {
                return "the student is still being asked";
            }

            if (_grant?.Mic != GrantState.Granted)
            {
                return "the microphone was not granted for this exam";
            }

            // The notice says that the microphone is off until one is seen again, so none is opened under it.
            if (_microphoneGone)
            {
                return MicrophoneCopy.Gone;
            }

            lock (_listeningGate)
            {
                if (_stoppedSpans.Contains(span))
                {
                    return MicrophoneCopy.Stopped;
                }

                if (_over.Contains(examSession) || (_newestToHear is { } newest && newest != examSession))
                {
                    return "the exam is over";
                }

                if (connection is { } asked && asked != _connection)
                {
                    return "the connection the span was asked on has gone";
                }

                // The microphone never opens without the notice on the screen saying a teacher can listen (the security review of W35-S11).
                if (refused is not null)
                {
                    return refused;
                }

                opening = microphone.Begin();
                _listening = (examSession, span, opening, new ListenReport());
            }
        }

        string? why = opening.Wait();
        if (why is null)
        {
            // One opens only once Windows has let go of every one before it, so none is left on of an exam before this one.
            lock (_gate)
            {
                _ = _microphoneLeftBy.RemoveWhere(left => left.Exam != examSession);
            }
        }
        else
        {
            lock (_listeningGate)
            {
                if (ReferenceEquals(_listening?.Opening, opening))
                {
                    _listening = null;
                }
            }
        }

        return why;
    }

    /// <summary>
    /// Raised, holding nothing, when an open microphone stopped by itself while a teacher listened: the exam, the span and why, for the relay
    /// to be told once (W57-S3-AC4). Nothing stands to be told again on the next connection: a span dies with its own.
    /// </summary>
    public event Action<Guid, string, string>? ListeningFailed;

    /// <summary>
    /// The microphone stopped by itself: the listening it was opened for is over, and said. Nothing if that listening was ended meanwhile. The
    /// notice stays as it is, since the teacher may press Listen again and it may work.
    /// </summary>
    public void MicrophoneStopped(IMicrophoneOpening opening, string why)
    {
        Guid exam;
        string span;
        lock (_listeningGate)
        {
            if (_listening is not { } listening || !ReferenceEquals(listening.Opening, opening))
            {
                return;
            }

            (exam, span, _, _) = listening;
            _listening = null;
        }

        ListeningFailed?.Invoke(exam, span, why);
    }

    /// <summary>
    /// Raised, holding nothing, when the teacher who listens is to be told why nothing is heard, or that it is over: the exam, the span and
    /// which (W60-S2-AC1, ADR-0116).
    /// </summary>
    public event Action<Guid, string, ListenDiscard>? ListeningDiscarded;

    /// <summary>
    /// The microphone has taken what was heard and either sent it or thrown it away, for <paramref name="reason"/>. Nothing if the listening it
    /// was opened for was ended meanwhile; else said when it is due, under the span that is listened to now.
    /// </summary>
    public void MicrophoneHeard(IMicrophoneOpening opening, ListenDiscard reason, TimeSpan at)
    {
        Guid exam;
        string span;
        lock (_listeningGate)
        {
            if (_listening is not { } listening || !ReferenceEquals(listening.Opening, opening) || !listening.Report.Says(reason, at))
            {
                return;
            }

            (exam, span, _, _) = listening;
        }

        ListeningDiscarded?.Invoke(exam, span, reason);
    }

    /// <summary>
    /// A listening span stops, whatever its reason: the microphone asked to stop at once, and the span never opened again. Waits for nothing,
    /// so it is safe on the relay's receive path whatever a driver is doing.
    /// </summary>
    public void StopListening(string? span)
    {
        lock (_listeningGate)
        {
            if (span is not null)
            {
                if (_stoppedSpans.Count >= 256)
                {
                    _stoppedSpans.Clear();
                }

                _ = _stoppedSpans.Add(span);
            }

            Silence();
        }
    }

    /// <summary>
    /// A lost connection: the microphone stops at once (a disconnected agent has no one listening), also one still opening, and no span asked
    /// on that connection opens it again; the camera and the exam carry on, as on the Mac.
    /// </summary>
    public void ConnectionLost()
    {
        lock (_listeningGate)
        {
            _connection++;
            Silence();
        }
    }

    /// <summary>A release (CLAUDE.md section 8): the question taken down, the microphone and the camera stopped and the notice cleared, at once. True when all of it went.</summary>
    public bool StopForRelease()
    {
        // The microphone first, asked before anything here waits for a lock, the interface or a driver; and once more inside the gate, since
        // an opening may have begun in between.
        lock (_listeningGate)
        {
            Silence();
        }

        CancelAsk();
        lock (_gate)
        {
            // The newest exam was the released membership's: the next membership's exams are its own (the security review of W53, finding 4).
            // Cleared whether or not the release then stops everything: a start already queued for the released membership is held off by
            // its own check that the membership is still held, and nothing is asked or opened for it.
            _newest = null;
            lock (_listeningGate)
            {
                _newestToHear = null;
            }

            return Stopped();
        }
    }

    /// <summary>
    /// A release sent again for a membership this computer has already left for another. While that membership's own exam is still the one
    /// here, as a driver that did not let go in time leaves it, it is stopped, its question and its notice are taken down and the child's
    /// answer to it is forgotten. Once another exam has taken its place its devices have been asked to close already, and this says whether
    /// Windows has let them go (both third reviews of W57). True when nothing of it is on, also when there was nothing. The exam of the
    /// membership held now is never touched.
    /// </summary>
    public bool StopLeftOver(Guid membership)
    {
        Guid? over;
        lock (_gate)
        {
            over = _active is { } active && active.Membership == membership ? active.ExamSession : null;
        }

        if (over is { } exam)
        {
            CancelAsk(exam);
            answers?.Forget(exam);
        }

        lock (_gate)
        {
            bool stopped = _active is not { } left || left.Membership != membership || Stopped();
            LetGo();
            return stopped && !_cameraLeftBy.Concat(_microphoneLeftBy).Any(left => left.Membership == membership);
        }
    }

    // Both devices stopped and the notice cleared, under the gate; the exam forgotten once all of it went. True when it did.
    private bool Stopped()
    {
        CloseMicrophone();
        camera.Close();
        string? notCleared = camera.IsOn || microphone.IsOn ? "a device is still on" : notice.Clear();
        bool stopped = !camera.IsOn && !microphone.IsOn && notCleared is null && !notice.IsShowing;
        if (stopped)
        {
            Over("the exam ended with the student's release, or as the agent stopped");
        }

        return stopped;
    }

    // The exam held is over and nothing of it is on: forgotten, and said once (W60-S5-AC4). Called holding the gate.
    private void Over(string said)
    {
        if (_active is not null)
        {
            log?.Invoke(said);
        }

        _active = null;
        _examHeld = false;
        _allowance = ExamAllowance.Neither;
        _grant = null;
    }

    // What the notice may say a grant allows: never that a teacher can listen while the computer's microphone is gone. Called holding the gate.
    private ExamAllowance Allowance(ExamGrant grant) =>
        _microphoneGone ? StudentExamCopy.WithoutMicrophone(StudentExamCopy.Allowance(grant)) : StudentExamCopy.Allowance(grant);

    /// <summary>
    /// Whether it matters if this computer has a microphone now: an exam whose student allowed one is held, and it is not open. What looks at
    /// Windows' list asks this first, so nothing is looked at outside such an exam.
    /// </summary>
    public bool MicrophoneMatters
    {
        get
        {
            lock (_gate)
            {
                return _active is not null && _asking is null && _grant?.Mic == GrantState.Granted && !microphone.IsOn;
            }
        }
    }

    /// <summary>
    /// Whether Windows lists a microphone, as just looked (W60-S5-AC5, O33): with none, the notice is drawn again saying that the microphone is
    /// off, the icon says no more and nobody can listen; with one back, the notice says again what the student allowed, before anything can be
    /// opened. A notice that could not be drawn again leaves both as they were, for the next look. Nothing is opened here.
    /// </summary>
    public void MicrophoneListed(bool any)
    {
        lock (_gate)
        {
            if (_active is null || _asking is not null || _grant?.Mic != GrantState.Granted || microphone.IsOn || _microphoneGone == !any)
            {
                return;
            }

            ExamAllowance before = _allowance;
            _allowance = any ? StudentExamCopy.WithMicrophone(before) : StudentExamCopy.WithoutMicrophone(before);
            if (notice.IsShowing && notice.Show(StudentExamCopy.Notice(school(), _allowance)) is { } notShown)
            {
                _allowance = before;
                log?.Invoke($"the exam's notice could not be drawn again as the microphone {(any ? "came back" : "went")}: {notShown}");
                return;
            }

            _microphoneGone = !any;
            log?.Invoke(any ? "a microphone is there again, and the exam's notice says that a teacher can listen" : "this computer has no microphone now, and the exam's notice says that it is off");
        }
    }

    // A start that asks and opens nothing, every effect failed for the reason given, and no grant reported as anyone's answer.
    private static ExamStarted Nothing(ExamStart start, string why) =>
        new(ExamGrant.Neither(GrantState.NotRequested, why), false, new EffectOutcome([], [.. start.Effects.Select(effect => new FailedEffect(effect, why))]));

    /// <summary>
    /// The student was released, or consent withdrawn: what they answered is kept no longer, for any exam. Never as the agent only stops,
    /// since the record is there for an agent that starts again in the middle of an exam.
    /// </summary>
    public void ForgetAnswers() => answers?.Forget();

    // Restarted inside an exam this child answered on this computer: their answer followed and nobody asked. A device there was none of when
    // they were asked stays shut, whatever has been plugged in since, because they were never asked about it.
    private ExamGrant Followed(ExamAnswer kept)
    {
        (PrivacyState cameraPrivacy, PrivacyState micPrivacy) = privacy();
        return Allowed(
            new ExamGrant(
                kept.Camera,
                kept.Microphone,
                kept.Camera == GrantState.Unavailable ? CameraCopy.NoneThen : null,
                kept.Microphone == GrantState.Unavailable ? MicrophoneCopy.NoneThen : null),
            cameraPrivacy,
            micPrivacy);
    }

    // What Windows refuses stays refused by the computer, whatever the student said, and is reported as the computer's, with its own reason. A
    // device that is unavailable for another reason keeps that one: there being none is said before a setting about it.
    private static ExamGrant Allowed(ExamGrant answer, PrivacyState cameraPrivacy, PrivacyState micPrivacy)
    {
        ExamGrant grant = answer;
        if (cameraPrivacy != PrivacyState.Allowed && (grant.Camera == GrantState.Granted || grant.Camera == GrantState.Refused))
        {
            grant = grant with { Camera = GrantState.Unavailable, CameraDetail = CameraCopy.Refused };
        }

        if (micPrivacy != PrivacyState.Allowed && (grant.Mic == GrantState.Granted || grant.Mic == GrantState.Refused))
        {
            grant = grant with { Mic = GrantState.Unavailable, MicDetail = MicrophoneCopy.Refused };
        }

        return grant;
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
                return (ExamGrant.Neither(GrantState.NotRequested, "the exam ended before the student answered"), false);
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
                    return (ExamGrant.Neither(GrantState.NotRequested, "the exam ended before the student answered"), false);
                }
            }

            return (ExamGrant.Neither(GrantState.Unavailable, "this computer could not ask the student"), true);
        }

        // The child's own answer, kept for this exam before anybody is told it, and only where they were asked something: a computer with
        // nothing to ask about has no answer to keep.
        if (answer.Camera is GrantState.Granted or GrantState.Refused || answer.Mic is GrantState.Granted or GrantState.Refused)
        {
            answers?.Keep(new ExamAnswer(start.ExamSession, Said(answer.Camera), Said(answer.Mic)));
            log?.Invoke($"the exam's question was answered: the camera {InWords(answer.Camera)}, the microphone {InWords(answer.Mic)}");
        }

        return (Allowed(answer, cameraPrivacy, micPrivacy), true);
    }

    private static string InWords(GrantState state) => state switch
    {
        GrantState.Granted => "allowed",
        GrantState.Refused => "refused",
        _ => "not asked about",
    };

    // An answer as it is kept: yes, no, or nothing to ask about.
    private static GrantState Said(GrantState state) => state is GrantState.Granted or GrantState.Refused ? state : GrantState.Unavailable;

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
                    MicStop => MicrophoneStopped(),
                    CameraIndicatorClear => camera.IsOn ? "the camera is still on, so its notice stays" : microphone.IsOn ? "the microphone is still on, so its notice stays" : Cleared(),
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
            return grant.Camera == GrantState.Refused ? "the student did not grant the camera for this session" : $"the camera was not available on this computer ({grant.CameraDetail ?? "not granted"})";
        }

        // One that a driver still holds for the last exam is not this exam's, and is never opened beside it: which of the two Windows has let
        // go could not be told afterwards.
        LetGo();
        if (_cameraLeftBy.Count > 0)
        {
            return NotOpened(grant, "the last exam's has not been let go yet");
        }

        if (camera.IsOn)
        {
            return null;
        }

        // The notice says the camera is on before it is, and the camera never opens without it on the screen: drawn from the grant again,
        // never from an allowance a failed or stopped camera left saying it is off (the security review of the camera).
        _allowance = Allowance(grant);
        string? notShown = notice.Show(StudentExamCopy.Notice(school(), _allowance));
        if (notShown is not null || !notice.IsShowing)
        {
            return $"the exam notice is not on the screen ({notShown ?? "not seen"}), so the camera was not opened";
        }

        return camera.Open() is { } notStarted ? NotOpened(grant, notStarted) : null;
    }

    // The camera that did not open, and the notice saying that it is off.
    private string NotOpened(ExamGrant grant, string why)
    {
        _allowance = StudentExamCopy.WithoutCamera(Allowance(grant));
        _ = notice.Show(StudentExamCopy.Notice(school(), _allowance));
        return $"the camera would not open ({why})";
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
        return device.IsOn ? NotStopped : null;
    }

    // The listening over, and Windows given a moment to let the microphone go. Called holding the gate, under which alone an opening begins.
    private void CloseMicrophone()
    {
        lock (_listeningGate)
        {
            Silence();
        }

        microphone.Close();
    }

    private string? MicrophoneStopped()
    {
        CloseMicrophone();
        return microphone.IsOn ? NotStopped : null;
    }

    private const string NotStopped = "it did not stop";

    // Cleared, or why not: a clear that could not say it worked is never taken as one that did.
    private string? Cleared() => notice.Clear() ?? (notice.IsShowing ? "the notice did not clear" : null);

    private static string Unknown(string effect) => $"this agent build does not know {(effect.Length > 40 ? effect[..40] : effect)}";
}
