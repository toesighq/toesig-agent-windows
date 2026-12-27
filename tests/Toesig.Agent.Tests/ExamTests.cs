using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) @ac(W35-S11-AC2) @ac(W35-S11-AC3) @ac(W35-S11-AC4) @ac(W35-S11-AC5) Exam mode's unit half (CLAUDE.md section 8, D117,
/// ADR-0028, as W9 on macOS): the camera and microphone opened only for an exam under the membership held and only as its grant allows; the
/// notice, in D117's words, drawn before the camera opens and redrawn if it will not; Windows' own privacy settings read and their refusal
/// reported as the computer's, never worked around; the microphone opened only for a listening span; an exam's end, a release and a lost
/// connection each stopping what they must first. No camera or microphone is ever opened in these tests: each is a stand-in that records
/// what it was asked to do. The privacy settings are read from keys of the test's own.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExamTests
{
    private static readonly Guid _membership = Guid.Parse("99aabbcc-ddee-4ff0-8112-233445566778");
    private static readonly Guid _session = Guid.Parse("aabbccdd-eeff-4001-8223-344556677889");

    private static readonly Func<Guid, bool> _held = membership => membership == _membership;

    private static readonly string[] _startEffects = [ExamController.CameraIndicatorShow, ExamController.CameraStart];
    private static readonly string[] _endEffects = [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear];

    public static void Run(Harness h)
    {
        Copy(h);
        Starting(h);
        Listening(h);
        Ending(h);
        Privacy(h);
        Wire(h);
    }

    private static void Copy(Harness h)
    {
        h.Section("the exam notice in D117's words, one sentence for what the grant allowed (W35-S11-AC1)");

        h.Expect(StudentExamCopy.Sentence(ExamAllowance.CameraAndMic) == "your camera is on for this exam, and your teacher can listen at any time", "camera and microphone");
        h.Expect(StudentExamCopy.Sentence(ExamAllowance.CameraOnly) == "your camera is on for this exam, and your microphone is off", "the camera only");
        h.Expect(StudentExamCopy.Sentence(ExamAllowance.MicOnly) == "your camera is off for this exam, and your teacher can listen at any time", "the microphone only");
        h.Expect(StudentExamCopy.Sentence(ExamAllowance.Neither) == "this exam is running, and your camera and microphone are off", "neither");
        h.Expect(StudentExamCopy.Notice("Greenside High", ExamAllowance.CameraOnly) == "Greenside High: your camera is on for this exam, and your microphone is off" && StudentExamCopy.Notice(null, ExamAllowance.Neither) == "School branding unavailable - this exam is running, and your camera and microphone are off", "after the school's name, or, when the school's branding is not kept, saying so as the Mac's notice does");
        h.Expect(StudentExamCopy.WithoutCamera(ExamAllowance.CameraAndMic) == ExamAllowance.MicOnly && StudentExamCopy.WithoutCamera(ExamAllowance.CameraOnly) == ExamAllowance.Neither, "and said without the camera when it will not open");
    }

    private static (ExamController Exam, Fakes Fake) Make(PrivacyState camera = PrivacyState.Allowed, PrivacyState mic = PrivacyState.Allowed)
    {
        var fake = new Fakes();
        var exam = new ExamController(fake.Notice, fake.Camera, fake.Mic, fake.Ask, () => (camera, mic), () => "Greenside High");
        return (exam, fake);
    }

    private static void Starting(Harness h)
    {
        h.Section("an exam started under the membership held, the notice drawn before the camera opens, refusal told apart from unavailable (W35-S11-AC1, AC2, AC3)");

        (ExamController exam, Fakes fake) = Make();
        h.Expect(exam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _ => false).GetAwaiter().GetResult() is null && fake.Events.Count == 0, "an exam naming another membership than the one held is not this computer's to answer: nothing is asked, shown or opened");
        h.Expect(exam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _ => false).GetAwaiter().GetResult() is null && fake.Events.Count == 0, "nor one with no membership held");
        h.Expect(exam.StartAsync(new ExamStart(_session, Guid.NewGuid(), _startEffects, false), _held).GetAwaiter().GetResult() is null && fake.Events.Count == 0, "the membership the exam names is compared with the one held, not merely whether one is");

        fake.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        var started = exam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(started is { Grant: { Camera: GrantState.Granted, Mic: GrantState.Granted } } && started.Outcome.Applied.SequenceEqual(_startEffects) && started.Outcome.Failed.Count == 0, "granted, the notice and the camera are applied and said so");
        h.Expect(fake.Events.SequenceEqual(["asked", "notice: Greenside High: your camera is on for this exam, and your teacher can listen at any time", "notice: Greenside High: your camera is on for this exam, and your teacher can listen at any time", "camera open"]), "the student asked first, the notice drawn in D117's words, and only then the camera opened, the notice on the screen as it did");
        h.Expect(!fake.Mic.IsOn, "the microphone is never opened with the exam: only a listening span opens it");

        (ExamController refused, Fakes said) = Make();
        said.Answer = new ExamGrant(GrantState.Refused, GrantState.Refused);
        var no = refused.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(no is { Grant.Camera: GrantState.Refused } && no.Outcome.Failed.SingleOrDefault() is { Effect: ExamController.CameraStart } f && f.Detail.Contains("did not grant", StringComparison.Ordinal) && !said.Camera.IsOn, "a student who says no: the camera stays shut, said as not granted");
        h.Expect(said.Events.Contains("notice: Greenside High: this exam is running, and your camera and microphone are off"), "and the notice says so");

        (ExamController blocked, Fakes windows) = Make(camera: PrivacyState.BlockedForDesktopApps);
        windows.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        var computer = blocked.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(computer is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Granted } } && computer.Grant.Detail is { } why && why.Contains("privacy settings", StringComparison.Ordinal) && !windows.Camera.IsOn, "Windows' settings refusing the camera to desktop apps: reported as the computer's (unavailable), never as the student's, and never worked around, though the student said yes");
        h.Expect(windows.AskedWith == (PrivacyState.BlockedForDesktopApps, PrivacyState.Allowed), "and the question shown to the student knows Windows refuses it");
        (ExamController scanning, Fakes scanned) = Make();
        _ = scanning.StartAsync(new ExamStart(Guid.NewGuid(), _membership, _startEffects, false, ScanRequired: true), _held).GetAwaiter().GetResult();
        h.Expect(scanned.AskedScan && !windows.AskedScan, "and it is told whether the exam scans the room, so the scan is said before it happens (W9-S2-AC3c)");

        (ExamController resumed, Fakes again) = Make();
        var back = resumed.StartAsync(new ExamStart(_session, _membership, _startEffects, true), _held).GetAwaiter().GetResult();
        h.Expect(back is { Grant.Camera: GrantState.Granted } && !again.Events.Contains("asked") && again.Camera.IsOn, "restarted inside an exam the student already answered: not asked again");
        // @ac(W44-S2-AC2) The independent review before the first release to a family (W35-S18-AC6, R4-1): a resume read Windows' own microphone setting as
        // the student's answer, so the notice told the child "your teacher can listen at any time" on an agent with no microphone, and a
        // listening span would have been let in. The relay's word that the student allowed the camera covers the camera alone (ADR-0094),
        // so a resume grants no microphone. Since W57 the student's own answer, kept on this computer, is what grants one (Remembered, below).
        h.Expect(back is { Grant: { Mic: GrantState.Unavailable, Detail: MicrophoneCopy.NoRecord } }, "a resume with no record of the student's own answer grants the microphone nothing, and says that is why");
        h.Expect(again.Events.Contains("notice: Greenside High: your camera is on for this exam, and your microphone is off") && !again.Events.Any(e => e.Contains("can listen", StringComparison.Ordinal)), "and the notice says the microphone is off, never that a teacher can listen");
        h.Expect(!resumed.MayListen(_session) && !again.Mic.IsOn, "and a listening span is refused");

        // @ac(W44-S2-AC1) Both reviews of W44's own diff: what the notice said an exam allowed outlived the exam, so a later exam's question,
        // before any answer, had the notification-area icon say the camera was watched; and a notice still drawn for an exam a new one
        // replaced went on saying the camera was on after it was closed (R4-3).
        (ExamController twice, Fakes second) = Make();
        second.Answer = new ExamGrant(GrantState.Granted, GrantState.Unavailable);
        _ = twice.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(twice.CameraMayBeOn && second.Camera.IsOn, "a first exam's camera on, and the icon told so");
        h.Expect(twice.StopForRelease() && !twice.CameraMayBeOn && !twice.SaysCameraOn, "released: the icon is told the camera is off, and the notice's word goes with it");
        second.Hold = new TaskCompletionSource<ExamGrant?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ExamStarted?> later = twice.StartAsync(new ExamStart(Guid.NewGuid(), _membership, _startEffects, false), _held);
        h.Expect(Eventually.Reaches(() => second.Events.Count(e => e == "asked"), 2) && !twice.CameraMayBeOn, "a later exam's question on the screen, not yet answered: the icon says nothing of a camera");
        second.Hold.SetResult(new ExamGrant(GrantState.Granted, GrantState.Unavailable));
        h.Expect(later.GetAwaiter().GetResult() is not null && twice.CameraMayBeOn && second.Camera.IsOn, "and once the student allows it, the camera is said again");

        (ExamController replaced, Fakes replacing) = Make();
        replacing.Answer = new ExamGrant(GrantState.Granted, GrantState.Unavailable);
        _ = replaced.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        replacing.Hold = new TaskCompletionSource<ExamGrant?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ExamStarted?> replacement = replaced.StartAsync(new ExamStart(Guid.NewGuid(), _membership, _startEffects, false), _held);
        h.Expect(Eventually.Reaches(() => replacing.Events.Count(e => e == "asked"), 2) && !replacing.Camera.IsOn && !replaced.CameraMayBeOn, "a new exam replacing one whose camera was on: the camera closed, and the icon says nothing of a camera while its question is up");
        h.Expect(replacing.Notice.IsShowing && replacing.Events.Last(e => e.StartsWith("notice: ", StringComparison.Ordinal)) == "notice: Greenside High: this exam is running, and your camera and microphone are off", "and the notice still on the screen is drawn again saying the camera is off");
        replacing.Hold.SetResult(new ExamGrant(GrantState.Refused, GrantState.Unavailable));
        _ = replacement.GetAwaiter().GetResult();

        (ExamController broken, Fakes stuck) = Make();
        stuck.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        stuck.Camera.Fails = true;
        var failed = broken.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(failed is not null && failed.Outcome.Failed.Single().Detail.Contains("would not open", StringComparison.Ordinal) && stuck.Events[^1] == "notice: Greenside High: your camera is off for this exam, and your teacher can listen at any time", "a camera that will not open is said so, and the notice redrawn with the camera off");

        (ExamController hidden, Fakes unseen) = Make();
        unseen.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        unseen.Notice.Refuses = true;
        var noNotice = hidden.StartAsync(new ExamStart(_session, _membership, [ExamController.CameraStart], false), _held).GetAwaiter().GetResult();
        h.Expect(noNotice is not null && noNotice.Outcome.Failed.Single().Detail.Contains("not on the screen", StringComparison.Ordinal) && !unseen.Camera.IsOn, "a notice that will not show: the camera is never opened without it");

        (ExamController none, Fakes nobody) = Make();
        nobody.Answer = null;
        var cannot = none.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(cannot is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable } }, "a computer that cannot ask the student reports both unavailable");

        (ExamController unknown, _) = Make();
        var odd = unknown.StartAsync(new ExamStart(_session, _membership, ["SOMETHING_NEW"], true), _held).GetAwaiter().GetResult();
        h.Expect(odd is not null && odd.Outcome.Failed.Single().Detail.Contains("does not know", StringComparison.Ordinal), "an effect this build does not know is reported failed, never acknowledged");

        var builtNone = new NotYetBuilt();
        var today = new ExamController(builtNone, builtNone, builtNone, builtNone, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => null);
        var windowsToday = today.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(windowsToday is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable } } && windowsToday.Outcome.Applied.Count == 0 && windowsToday.Outcome.Failed.Count == 2, "the stand-in for what this Windows build has not built (the camera, the microphone and the question), used as its notice too, says so: every effect failed with its reason, the grant unavailable");
    }

    private static void Listening(Harness h)
    {
        h.Section("the microphone opened only for a listening span, and only as the grant allows (W35-S11-AC4, ADR-0028)");

        (ExamController exam, Fakes fake) = Make();
        h.Expect(exam.Listen(_session, "span-1") is { } none && none.Contains("no exam", StringComparison.Ordinal) && !fake.Mic.IsOn, "no exam running: the microphone stays shut, and that is said");
        fake.Answer = new ExamGrant(GrantState.Granted, GrantState.Refused);
        _ = exam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(exam.Listen(_session, "span-1") is { } refused && refused.Contains("not granted", StringComparison.Ordinal) && !fake.Mic.IsOn, "the microphone not granted: it stays shut");
        h.Expect(exam.Listen(Guid.NewGuid(), "span-1") is not null, "nor for another exam's span");

        (ExamController granted, Fakes ears) = Make();
        ears.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = granted.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(granted.Listen(_session, "span-1") is null && ears.Mic.IsOn, "granted, a listening span opens the microphone");
        granted.StopListening("span-1");
        h.Expect(!ears.Mic.IsOn, "and its stop closes it");
        h.Expect(granted.Listen(_session, "span-2") is null && ears.Mic.IsOn, "a new span opens it again");
        granted.ConnectionLost();
        h.Expect(!ears.Mic.IsOn && ears.Camera.IsOn, "a lost connection closes the microphone; the camera and the exam carry on");
        _ = ears.Notice.Clear();
        h.Expect(granted.Listen(_session, "span-3") is { } unseen && unseen == "the exam notice cannot be seen, so the microphone is not opened" && !ears.Mic.IsOn, "with the exam notice off the screen, the microphone is not opened: a teacher never listens unannounced");
    }

    private static void Ending(Harness h)
    {
        h.Section("an exam's end and a release stop the camera and microphone before they are confirmed (W35-S11-AC5)");

        (ExamController exam, Fakes fake) = Make();
        fake.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = exam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        _ = exam.Listen(_session, "span-1");
        EffectOutcome stale = exam.End(Guid.NewGuid(), _endEffects);
        h.Expect(stale.Applied.SequenceEqual(_endEffects) && fake.Camera.IsOn && fake.Mic.IsOn, "an end for another exam than the one running is acknowledged and changes nothing");
        EffectOutcome ended = exam.End(_session, _endEffects);
        h.Expect(ended.Applied.SequenceEqual(_endEffects) && !fake.Camera.IsOn && !fake.Mic.IsOn && !fake.Notice.IsShowing && exam.Active is null, "the exam's own end stops the microphone and the camera and clears the notice before it is confirmed, and the exam is over");
        h.Expect(exam.End(_session, [ExamController.CameraIndicatorClear]).Applied.Count == 1, "an end sent again is applied again, nothing left to stop");

        (ExamController clearing, Fakes order) = Make();
        order.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = clearing.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        EffectOutcome early = clearing.End(_session, [ExamController.CameraIndicatorClear]);
        h.Expect(early.Failed.Single().Detail.Contains("still on", StringComparison.Ordinal) && order.Notice.IsShowing, "the notice is never cleared while the camera is on");

        (ExamController released, Fakes all) = Make();
        all.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = released.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        _ = released.Listen(_session, "span-1");
        h.Expect(released.StopForRelease() && !all.Camera.IsOn && !all.Mic.IsOn && !all.Notice.IsShowing && released.Active is null, "a release stops the microphone and the camera and clears the notice, all before it is confirmed");
        (ExamController stubborn, Fakes held) = Make();
        held.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = stubborn.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        held.Camera.WillNotClose = true;
        h.Expect(!stubborn.StopForRelease() && held.Notice.IsShowing, "a camera that will not stop is said as not stopped, and its notice stays on the screen");

        // The next room's exam starts while that camera is still on: the last room's release and the last exam's end say so until it is off,
        // and the next exam's own start is told that no camera opened, rather than taking that one for its own.
        Guid nextExam = Guid.NewGuid(), nextRoom = Guid.NewGuid();
        held.Events.Clear();
        _ = stubborn.StartAsync(new ExamStart(nextExam, nextRoom, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
        EffectOutcome leftOn = stubborn.End(_session, _endEffects);
        h.Expect(!stubborn.StopLeftOver(_membership) && leftOn.Failed.Select(f => f.Effect).Order().SequenceEqual([ExamController.CameraIndicatorClear, ExamController.CameraStop]) && !held.Events.Contains("notice cleared") && stubborn.Active == nextExam, "the next room's exam started with the last one's camera still on: neither the last room's release nor the last exam's end is confirmed, and the next exam goes on");
        ExamStarted? own = stubborn.StartAsync(new ExamStart(nextExam, nextRoom, [ExamController.CameraStart], false), _ => true).GetAwaiter().GetResult();
        h.Expect(own!.Outcome.Failed.Single() is { Effect: ExamController.CameraStart, Detail: "the camera would not open (the last exam's has not been let go yet)" } && !held.Events.Contains("camera open") && !stubborn.SaysCameraOn && held.Notice.IsShowing, "a camera the last exam left on is never taken for the next exam's own, and none is opened beside it: said, and the notice says the camera is off");
        held.Camera.WillNotClose = false;
        held.Camera.Close();
        h.Expect(stubborn.End(_session, _endEffects).Failed.Count == 0 && stubborn.StopLeftOver(_membership) && stubborn.Active == nextExam, "once it is off, both are confirmed");
        (ExamController slow, Fakes late) = Make();
        _ = slow.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        late.Camera.WillNotClose = true;
        _ = slow.StartAsync(new ExamStart(nextExam, nextRoom, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
        late.Camera.WillNotClose = false;
        late.Camera.Close();
        _ = slow.StartAsync(new ExamStart(nextExam, nextRoom, [ExamController.CameraStart], false), _ => true).GetAwaiter().GetResult();
        h.Expect(late.Camera.IsOn && slow.StopLeftOver(_membership) && slow.End(_session, _endEffects).Failed.Count == 0 && late.Camera.IsOn, "one let go before the next exam opened its own: the last room's release and exam are confirmed while the next exam's camera is on");


        // The camera's driver busy, so that asking whether it is on waits: a listening that starts meanwhile holds up no stop.
        (ExamController waitsFor, Fakes busy) = Make();
        _ = waitsFor.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        busy.Camera.Busy = new ManualResetEventSlim();
        Task<string?> begins = Task.Run(() => waitsFor.Listen(_session, "span-1"));
        bool began = SpinWait.SpinUntil(() => busy.Mic.IsOn || begins.IsCompleted || busy.Camera.Asked, TimeSpan.FromSeconds(10));
        Task stops = Task.Run(() => waitsFor.StopListening("span-1"));
        bool unheld = stops.Wait(TimeSpan.FromSeconds(10));
        busy.Camera.Busy.Set();
        h.Expect(began && unheld && begins.Wait(TimeSpan.FromSeconds(10)) && begins.Result is null && stops.Wait(TimeSpan.FromSeconds(10)) && !busy.Mic.IsOn, "a camera's driver that does not answer keeps no stop of the microphone waiting");

        (ExamController unanswered, Fakes frozen) = Make();
        frozen.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = unanswered.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        frozen.Notice.Stuck = true;
        EffectOutcome unsure = unanswered.End(_session, _endEffects);
        h.Expect(unsure.Failed.Any(f => f.Effect == ExamController.CameraIndicatorClear && f.Detail.Contains("may still be", StringComparison.Ordinal)) && !unanswered.StopForRelease(), "a notice that cannot say it is off, as when the interface does not answer, is never said to be cleared, by an exam's end or a release, though asking whether it shows says no (the senior review of W35-S11)");

        (ExamController asking, Fakes waiting) = Make();
        waiting.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> pending = asking.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        asking.CancelAsk();
        h.Expect(waiting.Cancelled, "a question still on the screen is taken down at once by an end or a release, never waited on");
        waiting.Hold.SetResult(new ExamGrant(GrantState.Granted, GrantState.Granted));
        ExamStarted? afterCancel = pending.GetAwaiter().GetResult();
        h.Expect(afterCancel is { ReportGrant: true, Grant.Camera: GrantState.Granted } && afterCancel.Outcome.Applied.Count == 0 && !waiting.Camera.IsOn, "and an answer that comes after it opens nothing, though the student said yes; their answer is still reported, as the Mac reports it");

        (ExamController releasing, Fakes during) = Make();
        bool stillHeld = true;
        during.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> asked = releasing.StartAsync(new ExamStart(_session, _membership, _startEffects, false), membership => stillHeld && membership == _membership);
        stillHeld = false;
        during.Hold.SetResult(new ExamGrant(GrantState.Granted, GrantState.Granted));
        ExamStarted? afterRelease = asked.GetAwaiter().GetResult();
        h.Expect(afterRelease is not null && afterRelease.Outcome.Applied.Count == 0 && !during.Camera.IsOn, "a membership released while the student was being asked: the membership asked again after the answer, and nothing opened under it");

        (ExamController endedAsking, Fakes gone) = Make();
        gone.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> takenDown = endedAsking.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        endedAsking.CancelAsk(_session);
        gone.Hold.SetResult(null);
        ExamStarted? nobodyAnswered = takenDown.GetAwaiter().GetResult();
        h.Expect(nobodyAnswered is { ReportGrant: false, Grant.Camera: GrantState.NotRequested } && nobodyAnswered.Outcome.Applied.Count == 0 && !gone.Camera.IsOn, "a question an end takes down, answered by nobody: no grant reported as the student's or the computer's, and nothing opened");

        (ExamController releasedAsking, Fakes let) = Make();
        let.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> releasedDuring = releasedAsking.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        _ = releasedAsking.StopForRelease();
        let.Hold.SetResult(null);
        ExamStarted? releasedResult = releasedDuring.GetAwaiter().GetResult();
        h.Expect(releasedResult is { ReportGrant: false, Grant.Camera: GrantState.NotRequested } && !let.Camera.IsOn, "a question a release takes down, answered by nobody: no grant reported, and nothing opened");

        var jammed = new Fakes { TakeDownThrows = true, Hold = new TaskCompletionSource<ExamGrant?>() };
        var logged = new List<string>();
        var jammedExam = new ExamController(jammed.Notice, jammed.Camera, jammed.Mic, jammed.Ask, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Greenside High", logged.Add);
        Task<ExamStarted?> jamming = jammedExam.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        bool releasedAnyway;
        try
        {
            releasedAnyway = jammedExam.StopForRelease();
        }
        catch (AggregateException)
        {
            releasedAnyway = false;
        }

        jammed.Hold.SetResult(null);
        _ = jamming.GetAwaiter().GetResult();
        h.Expect(releasedAnyway && jammed.Cancelled && !jammed.Camera.IsOn && logged.Exists(line => line.Contains("could not be taken down", StringComparison.Ordinal)), "a question whose taking down throws never keeps a release from stopping everything, and the log says so");

        (ExamController replacing, Fakes over) = Make();
        Guid later = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");
        TaskCompletionSource<ExamGrant?> firstHold = over.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> firstExam = replacing.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        over.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> secondExam = replacing.StartAsync(new ExamStart(later, _membership, _startEffects, false), _held);
        firstHold.SetResult(null);
        ExamStarted? replaced = firstExam.GetAwaiter().GetResult();
        h.Expect(replaced is { ReportGrant: false, Grant.Camera: GrantState.NotRequested }, "an exam whose question another exam's start took down, answered by nobody: nothing reported for the exam replaced");
        over.Hold.SetResult(new ExamGrant(GrantState.Refused, GrantState.Refused));
        h.Expect(secondExam.GetAwaiter().GetResult() is { ReportGrant: true, Grant.Camera: GrantState.Refused }, "and the exam that replaced it is answered as the student answered it");

        // @ac(W52-S15-AC1) The replaced exam's question returning never clears the mark the newer exam's start set, so a release still finds
        // the newer exam's question and takes it down (both used to clear the one mark whoever held it).
        (ExamController stacked, Fakes layered) = Make();
        Guid newer = Guid.Parse("ddeeff00-1122-4334-8556-677889900aab");
        TaskCompletionSource<ExamGrant?> olderHold = layered.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> older = stacked.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        layered.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> newerExam = stacked.StartAsync(new ExamStart(newer, _membership, _startEffects, false), _held);
        olderHold.SetResult(null);
        _ = older.GetAwaiter().GetResult();
        bool takenBefore = layered.Cancelled;
        _ = stacked.StopForRelease();
        h.Expect(!takenBefore && layered.Cancelled, "a release after the replaced exam's question has returned still takes down the question of the exam that replaced it");
        layered.Hold.SetResult(null);
        h.Expect(newerExam.GetAwaiter().GetResult() is { ReportGrant: false } && !layered.Camera.IsOn, "and nothing is opened or reported for it");

        // @ac(W52-S15-AC1) A start that a newer exam's start overtook while it waited its turn asks nothing and opens nothing (the Mac's
        // W52-S14-AC1); the newer one is asked as usual.
        (ExamController queued, Fakes waits) = Make();
        waits.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        queued.NextExamArrived(newer);
        ExamStarted? overtakenStart = queued.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(overtakenStart is { ReportGrant: false } && !waits.Events.Contains("asked") && overtakenStart.Outcome.Applied.Count == 0 && overtakenStart.Outcome.Failed.Count == _startEffects.Length && overtakenStart.Outcome.Failed.All(f => f.Detail == ExamController.Overtaken) && !waits.Camera.IsOn && queued.Active is null, "a start overtaken by a newer exam's while it waited its turn: the child is not asked, nothing opens, every effect failed for that reason and no exam is held");
        ExamStarted? newestStart = queued.StartAsync(new ExamStart(newer, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(newestStart is { ReportGrant: true, Grant.Camera: GrantState.Granted } && waits.Camera.IsOn && queued.Active == newer, "and the newer exam's start is asked, and opens what its grant allows");

        // The next exam's start landing after this start's turn has begun and before its question is drawn (here, as Windows' privacy settings
        // are read, the step between the two): the question is never drawn.
        var between = new Fakes { Answer = new ExamGrant(GrantState.Granted, GrantState.Granted) };
        ExamController? midway = null;
        midway = new ExamController(between.Notice, between.Camera, between.Mic, between.Ask, () =>
        {
            midway?.NextExamArrived(newer);
            return (PrivacyState.Allowed, PrivacyState.Allowed);
        }, () => "Greenside High");
        ExamStarted? beaten = midway.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(beaten is { ReportGrant: false } && !between.Events.Contains("asked") && beaten.Outcome.Applied.Count == 0 && beaten.Outcome.Failed.All(f => f.Detail == ExamController.Overtaken) && !between.Camera.IsOn, "the next exam's start arriving as this one is about to ask: the question is never drawn and nothing opens");

        // The newest exam belongs to the membership released: the next membership's first exam is asked as usual (the security review of
        // W53, finding 4).
        (ExamController handedOn, Fakes nextMember) = Make();
        nextMember.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        handedOn.NextExamArrived(newer);
        _ = handedOn.StopForRelease();
        ExamStarted? nextFirst = handedOn.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(nextFirst is { ReportGrant: true, Grant.Camera: GrantState.Granted } && nextMember.Events.Contains("asked") && nextFirst.Outcome.Failed.Count == 0, "after a release, the next membership's first exam is asked and opened as usual, never taken as overtaken by the released one's");

        (ExamController beforehand, Fakes first) = Make();
        beforehand.CancelAsk(_session);
        ExamStarted? endedFirst = beforehand.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(endedFirst is not null && !first.Events.Contains("asked") && endedFirst.Outcome.Applied.Count == 0 && !first.Camera.IsOn, "an end that comes before its start's question is even shown still counts: the student is never asked, and nothing opens");

        (ExamController twoExams, Fakes two) = Make();
        Guid other = Guid.Parse("bbccddee-ff00-4112-8334-455667788990");
        two.Hold = new TaskCompletionSource<ExamGrant?>();
        Task<ExamStarted?> askingC = twoExams.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held);
        twoExams.CancelAsk(other);
        h.Expect(!two.Cancelled, "an end for another exam never takes down the question on the screen for this one");
        two.Hold.SetResult(new ExamGrant(GrantState.Granted, GrantState.Granted));
        _ = askingC.GetAwaiter().GetResult();
        int askedBefore = two.Events.Count(e => e == "asked");
        ExamStarted? b = twoExams.StartAsync(new ExamStart(other, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(b is not null && two.Events.Count(e => e == "asked") == askedBefore && b.Outcome.Applied.Count == 0, "an end for another exam, arriving while one exam's question is up, still counts for that other exam: its student is never asked");

        (ExamController throwing, Fakes broke) = Make();
        broke.Throws = true;
        ExamStarted? thrown = throwing.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        h.Expect(thrown is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable } } && throwing.Listen(_session, "span-x") is { } stuck && !stuck.Contains("still being asked", StringComparison.Ordinal), "a question that cannot be shown is the computer unable to ask, and never leaves the exam stuck asking");

        (ExamController resuming, Fakes back) = Make();
        ExamStarted? resumedAgain = resuming.StartAsync(new ExamStart(_session, _membership, _startEffects, true), _held).GetAwaiter().GetResult();
        h.Expect(resumedAgain is { ReportGrant: false }, "a resumed exam's grant is not reported again: nobody was asked");

        (ExamController spans, Fakes ears) = Make();
        ears.Answer = new ExamGrant(GrantState.Granted, GrantState.Granted);
        _ = spans.StartAsync(new ExamStart(_session, _membership, _startEffects, false), _held).GetAwaiter().GetResult();
        spans.StopListening("span-9");
        h.Expect(spans.Listen(_session, "span-9") is { } stopped && stopped.Contains("already been stopped", StringComparison.Ordinal) && !ears.Mic.IsOn, "a span whose stop came first never opens the microphone after it");
        _ = spans.Listen(_session, "span-10");
        EffectOutcome cameraOnly = spans.End(_session, [ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        h.Expect(cameraOnly.Failed.Count == 0 && !ears.Mic.IsOn && spans.Active is null && spans.Listen(_session, "span-11") is not null, "an end that stops the camera forgets the exam and closes the microphone with it, though it did not name it");
    }

    private static void Privacy(Harness h)
    {
        h.Section("Windows' own camera and microphone privacy settings read, each refusal its own state (W35-S11-AC3)");

        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using RegistryKey user = Registry.CurrentUser.CreateSubKey(keyName + @"\user");
            using RegistryKey machine = Registry.CurrentUser.CreateSubKey(keyName + @"\machine");
            var settings = new PrivacySettings(user, machine);
            h.Expect(settings.Camera() == PrivacyState.Allowed && settings.Microphone() == PrivacyState.Allowed, "nothing written: allowed, as Windows takes it");
            const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
            using (RegistryKey key = user.CreateSubKey(Store + @"webcam\NonPackaged"))
            {
                key.SetValue("Value", "Deny");
            }

            h.Expect(settings.Camera() == PrivacyState.BlockedForDesktopApps && settings.Microphone() == PrivacyState.Allowed, "desktop apps refused the camera: that switch, read as its own state, the microphone untouched");
            using (RegistryKey key = user.CreateSubKey(Store + "webcam"))
            {
                key.SetValue("Value", "Deny");
            }

            h.Expect(settings.Camera() == PrivacyState.BlockedForApps, "all apps refused it: that state");
            using (RegistryKey key = machine.CreateSubKey(Store + "microphone"))
            {
                key.SetValue("Value", "Deny");
            }

            h.Expect(settings.Microphone() == PrivacyState.BlockedForDevice, "the microphone off for the whole computer: that state");
            using (RegistryKey key = machine.CreateSubKey(@"Software\Policies\Microsoft\Windows\AppPrivacy"))
            {
                key.SetValue("LetAppsAccessCamera", 2, RegistryValueKind.DWord);
            }

            h.Expect(settings.Camera() == PrivacyState.BlockedByPolicy, "and an administrator's policy refusing it: that state, above the rest");
            using (RegistryKey key = machine.CreateSubKey(@"Software\Policies\Microsoft\Windows\AppPrivacy"))
            {
                key.SetValue("LetAppsAccessMicrophone", "2", RegistryValueKind.String);
            }

            h.Expect(settings.Microphone() == PrivacyState.BlockedByPolicy, "read whether it is written as a number or as text");
            h.Expect(PrivacySettings.Explained(PrivacyState.BlockedForDesktopApps, "camera") is { } words && words.Contains("Let desktop apps access your camera", StringComparison.Ordinal) && PrivacySettings.Explained(PrivacyState.Allowed, "camera") is null, "each explained to the family in words that say where to look, never worked around");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
        }
    }

    private static void Wire(Harness h)
    {
        h.Section("what the agent tells the relay about an exam meets the schema copy");

        Guid tenant = Guid.NewGuid(), device = Guid.NewGuid();
        var outcome = new EffectOutcome([ExamController.CameraIndicatorShow], [new FailedEffect(ExamController.CameraStart, "the student did not grant the camera for this session")]);
        h.Expect(ExamWire.Problem(ExamWire.StartAck(tenant, device, _session, outcome), "ExamStartAck") is null, "the start's acknowledgement");
        h.Expect(ExamWire.Problem(ExamWire.EndAck(tenant, device, _session, outcome), "ExamEndAck") is null, "the end's");
        h.Expect(ExamWire.Problem(ExamWire.Grant(tenant, device, _session, new ExamGrant(GrantState.Unavailable, GrantState.Granted, new string('d', 300))), "ExamGrantReport") is null, "the grant, its detail held to the schema's length");
        h.Expect(ExamWire.Problem(ExamWire.ListenFailed(tenant, device, _session, "span-1", "the microphone was not granted for this exam"), "ListenFailed") is null, "and a listening span that could not open");

        // @ac(W35-S21-AC2) The camera's stop on its own, with a reason from the protocol's fixed list (ADR-0093): the agent's reasons are
        // exactly the copy's, in its order, so a reason the protocol adds or drops fails here, and no camera's own words can be one.
        CameraStopReason[] reasons = Enum.GetValues<CameraStopReason>();
        string?[] sent = [.. reasons.Select(reason => Field(ExamWire.CameraStopped(tenant, device, _session, reason), "reason"))];
        string?[] listed = [.. ProtocolSchema.Embedded.Messages["CameraStopped"].Properties!["reason"].Enum!.Select(value => value.GetString())];
        h.Expect(sent.SequenceEqual(listed) && sent.SequenceEqual(["notice_removed", "membership_ended", "camera_failed"]), "the camera's stops are told by the protocol's three reasons, exactly the copy's list: " + string.Join(", ", sent));
        h.Expect(reasons.All(reason => ExamWire.Problem(ExamWire.CameraStopped(tenant, device, _session, reason), "CameraStopped") is null), "and each message meets the copy's CameraStopped");
        byte[] said = ExamWire.CameraStopped(tenant, device, _session, CameraStopReason.CameraFailed);
        h.Expect(Field(said, "type") == "cameraStopped" && Field(said, "examSessionId") == _session.ToString("D") && Field(said, "deviceId") == device.ToString("D") && Field(said, "protocolVersion") == ProtocolVersion.Current, "naming the exam and this computer, at this agent's protocol version");
    }

    // A text property of a message the agent built, or null; this suite's own, so it builds in every configuration.
    private static string? Field(byte[] message, string name)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        return document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private sealed class Fakes
    {
        public List<string> Events { get; } = [];

        public ExamGrant? Answer { get; set; } = new(GrantState.Granted, GrantState.Granted);

        public TaskCompletionSource<ExamGrant?>? Hold { get; set; }

        public bool Throws { get; set; }

        public bool TakeDownThrows { get; set; }

        public bool Cancelled { get; private set; }

        public (PrivacyState, PrivacyState) AskedWith { get; private set; }

        public bool AskedScan { get; private set; }

        public FakeNotice Notice { get; }

        public FakeDevice Camera { get; }

        public FakeMicrophone Mic { get; }

        public FakeAsk Ask { get; }

        public Fakes()
        {
            Notice = new FakeNotice(this);
            Camera = new FakeDevice(this, "camera");
            Mic = new FakeMicrophone(Events);
            Ask = new FakeAsk(this);
        }

        public sealed class FakeNotice(Fakes fakes) : IExamNotice
        {
            public bool IsShowing { get; private set; }

            public bool Refuses { get; set; }

            /// <summary>Cleared but unable to say it is off, as when the interface does not answer: asked whether it shows, it then says no.</summary>
            public bool Stuck { get; set; }

            public string? Show(string line)
            {
                if (Refuses)
                {
                    return "the test's notice refuses";
                }

                fakes.Events.Add("notice: " + line);
                IsShowing = true;
                return null;
            }

            public string? Clear()
            {
                fakes.Events.Add("notice cleared");
                IsShowing = false;
                return Stuck ? "the test's notice may still be on the screen" : null;
            }
        }

        public sealed class FakeDevice(Fakes fakes, string name) : IExamDevice
        {
            private bool _on;

            public bool IsOn
            {
                get
                {
                    if (Busy is { } busy)
                    {
                        Asked = true;
                        busy.Wait();
                    }

                    return _on;
                }

                private set => _on = value;
            }

            /// <summary>Held until it is set: asking whether it is on waits, as the camera's own lock does while its driver is slow.</summary>
            public ManualResetEventSlim? Busy { get; set; }

            /// <summary>Whether anybody has asked while it was busy.</summary>
            public bool Asked { get; private set; }

            public bool Fails { get; set; }

            public bool WillNotClose { get; set; }

            public string? Open()
            {
                if (Fails)
                {
                    return $"the test's {name} fails";
                }

                if (name == "camera" && !fakes.Notice.IsShowing)
                {
                    fakes.Events.Add($"{name} opened with no notice");
                }

                fakes.Events.Add($"{name} open");
                IsOn = true;
                return null;
            }

            public void Close()
            {
                if (!WillNotClose)
                {
                    IsOn = false;
                }
            }
        }

        public sealed class FakeAsk(Fakes fakes) : IExamAsk
        {
            public Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown)
            {
                _ = takenDown.Register(() =>
                {
                    fakes.Cancelled = true;
                    if (fakes.TakeDownThrows)
                    {
                        throw new InvalidOperationException("the test's question will not come down");
                    }
                });
                fakes.Events.Add("asked");
                fakes.AskedWith = (question.Camera, question.Microphone);
                fakes.AskedScan = question.ScanRequired;
                if (fakes.Throws)
                {
                    throw new InvalidOperationException("the test's question cannot be shown");
                }

                return fakes.Hold?.Task ?? Task.FromResult(fakes.Answer);
            }
        }
    }
}
