using System.Buffers.Binary;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
#if TOESIG_DEVELOPMENT
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;
#endif

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S11-AC1) @ac(W35-S11-AC2) @ac(W35-S11-AC5) The exam camera on Windows (ADR-0092, as the Mac's camera service): opened only while the exam notice
/// is on the screen, checked inside the camera as well as by the exam; a picture looked at each second, at most 480 pixels wide, sent when
/// it changed and at most every two seconds, at least every thirty, as a camera frame under the membership held when it opened; stopped on
/// its own when the notice goes, the membership ends or the camera fails, the notice then drawn again saying the camera is off. With a
/// stand-in camera: no test may open the real one, since the boundary holds in tests too.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CameraTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");

    public static void Run(Harness h)
    {
        Detecting(h);
        Opening(h);
        Turning(h);
        Stopping(h);
        Racing(h);
        Rechecked(h);
        Doors(h);
        Controlled(h);
        Guarded(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-camera-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
            string again = Path.Combine(folder, "again");
            _ = Directory.CreateDirectory(again);
            ToldAgain(h, again);
            string held = Path.Combine(folder, "held");
            _ = Directory.CreateDirectory(held);
            HeldInTheHello(h, held);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Detecting(Harness h)
    {
        h.Section("a camera picture sent when it changed, at most every two seconds and at least every thirty, as ADR-0016 states and the Mac's code does not hold (W35-S11-AC1, ADR-0092)");

        var detector = new CameraChangeDetector();
        h.Equal(detector.Decide(1000, 0), (true, (byte)255), "the first picture is always sent");
        h.Expect(detector.Decide(1050, 2500) is (false, _), "one 5% different two and a half seconds later is not: the sensor's noise on a still scene, however long it has been");
        h.Equal(detector.Decide(1100, 3000), (true, (byte)255), "one 10% different once two seconds have passed is sent");
        h.Expect(detector.Decide(1210, 4000) is (false, _), "one 10% different again, but inside the two-second ceiling, is not");
        h.Equal(detector.Decide(1210, 5000), (true, (byte)255), "and the same change two seconds after the last picture sent is sent: a change seen inside the ceiling is sent once it has passed, never lost");
        h.Expect(detector.Decide(1331, 6000) is (false, _) && detector.Decide(1210, 7500) is (false, _), "a change that went back before the ceiling passed is not sent: nothing changed since the last picture sent");
        h.Equal(detector.Decide(1210, 35000), (true, (byte)0), "thirty seconds after the last picture sent, one is sent whatever changed, scored 0 when nothing did");
        var drifting = new CameraChangeDetector();
        _ = drifting.Decide(1000, 0);
        h.Expect(drifting.Decide(1200, 1400) is (false, _) && drifting.Decide(1200, 1990).Send, "a look a little short of two seconds, as a timer that drifts gives, still counts as two seconds on; one a second on does not");
        var scored = new CameraChangeDetector();
        _ = scored.Decide(1000, 0);
        h.Equal(scored.Decide(1030, 1000).Score, (byte)127, "a 3% change scores half: the score orders the proctor's tiles and is never an inference (ADR-0027)");

        var moving = new CameraChangeDetector();
        int sent = 0;
        for (int second = 0; second <= 10; second++)
        {
            sent += moving.Decide((int)(1000 * Math.Pow(1.1, second)), second * 1000L).Send ? 1 : 0;
        }

        h.Equal(sent, 6, "a scene that changes 10% every second sends every other second, six pictures in ten seconds, where the Mac's code would send eleven");
    }

    private static void Opening(Harness h)
    {
        h.Section("the camera opens only from the exam, only while the exam notice is on the screen and only under a membership held (W35-S11-AC1, AC2, W9-S4-AC3)");

        var said = new List<string>();
        var membership = new HeldMembership(Guid.NewGuid());
        var source = new StandInCamera();
        bool showing = false;
        using var refused = new ExamCamera(source, () => showing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Equal(refused.Open(), "refused: the exam notice is not on the student's screen", "with no notice on the screen, the camera refuses to open, checked inside the camera itself");
        h.Expect(source.Opens == 0 && !refused.IsOn, "and the camera was never asked to open");
        using var throwing = new ExamCamera(source, () => throw new InvalidOperationException("the interface is gone"), () => membership, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Expect(throwing.Open() is { } why && why.StartsWith("refused", StringComparison.Ordinal) && source.Opens == 0, "a notice that cannot say whether it shows counts as not showing: the camera fails closed");

        showing = true;
        using var none = new ExamCamera(source, () => NoticeSight.Seen, () => null, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Equal(none.Open(), "no membership is held, so the camera was not opened", "with no membership held, it does not open");
        var ended = new HeldMembership(Guid.NewGuid());
        ended.Release();
        using var released = new ExamCamera(source, () => NoticeSight.Seen, () => ended, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Expect(released.Open() is not null && source.Opens == 0, "nor under one that has been released");

        using var unenrolled = new ExamCamera(source, () => NoticeSight.Seen, () => membership, () => null, _tenant, () => null, TimeProvider.System, said.Add);
        h.Expect(unenrolled.Open() == "this computer is not enrolled, so the camera was not opened" && source.Opens == 0, "nor on a computer not yet enrolled, which has no device to send its pictures as");

        var broken = new StandInCamera { Refuse = "the camera is in use by another program" };
        using var unopened = new ExamCamera(broken, () => NoticeSight.Seen, () => membership, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Expect(unopened.Open() == "the camera is in use by another program" && !unopened.IsOn && broken.Closes == 1, "a camera that will not open says why in its own words, is closed again and is not on");

        using var camera = new ExamCamera(source, () => showing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, TimeProvider.System, said.Add);
        h.Expect(camera.Open() is null && camera.IsOn && source.Opens == 1 && said.Contains("the exam camera opened (a stand-in camera)"), "with the notice on the screen and a membership held, it opens, and says so in the log, naming the camera");
        h.Expect(camera.Open() is null && source.Opens == 1, "opened again, it is already on: the camera is not opened twice");
        camera.Close();
        camera.Close();
        h.Expect(!camera.IsOn && !source.IsOpen && said.Count(line => line == "the exam camera closed") == 1, "closed, it is off, and closing it again is harmless and not said again");
    }

    private static void Turning(Harness h)
    {
        h.Section("each second the newest picture, at most 480 pixels wide at quality 60, sent as a camera frame under the membership held when the camera opened (W35-S11-AC1, ADR-0092)");

        var clock = new TestClock();
        var sink = new Frames();
        var membership = new HeldMembership(Guid.NewGuid());
        var source = new StandInCamera { Next = Jpeg(1000) };
        using var camera = new ExamCamera(source, () => NoticeSight.Seen, () => membership, () => sink, _tenant, () => _device, clock, _ => { });
        _ = camera.Open();
        h.Expect(clock.AdvanceTo(ExamCamera.FirstTurn) && sink.Count == 1, "the first look 0.4 seconds after opening sends the first picture");
        byte[] first = sink.At(0);
        h.Expect(first[73] == 1 && first[7] == 0 && first[6] == 1 && BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(8)) == 1, "as a camera frame (stream kind 1) at display index 0, the first a keyframe, numbered 1");
        h.Expect(new Guid(first.AsSpan(52, 16), bigEndian: true) == membership.Id && new Guid(first.AsSpan(20, 16), bigEndian: true) == _tenant && new Guid(first.AsSpan(36, 16), bigEndian: true) == _device, "under the membership held when it opened, the school's tenant and this computer");
        h.Expect(first.AsSpan(FrameEnvelope.HeaderBytes).SequenceEqual(source.Next) && BinaryPrimitives.ReadInt64BigEndian(first.AsSpan(12)) == clock.GetUtcNow().ToUnixTimeMilliseconds(), "carrying the camera's JPEG as it gave it, stamped when it was taken");
        h.Equal(source.Asked, (ExamCamera.MaxWidth, ExamCamera.Quality), "asked of the camera at 480 pixels wide at most and quality 60, as the Mac's");

        clock.Advance(ExamCamera.Turn);
        h.Equal(sink.Count, 1, "a second later, a picture the same size is not sent");
        source.Next = Jpeg(1200);
        clock.Advance(ExamCamera.Turn);
        byte[] second = sink.At(1);
        h.Expect(sink.Count == 2 && BinaryPrimitives.ReadUInt32BigEndian(second.AsSpan(8)) == 2 && second[6] == 0, "two seconds after the first, one 20% larger is sent, numbered 2 and not a keyframe");
        source.Next = null;
        clock.Advance(ExamCamera.Turn * 3);
        h.Expect(sink.Count == 2, "a camera with no new frame yet sends nothing");
        h.Expect(camera.IsOn, "and stays on");
        camera.Close();
        h.Expect(!clock.Waiting(TimeSpan.FromSeconds(6.4)), "closed, its timer is gone");
        source.Next = Jpeg(2000);
        clock.Advance(ExamCamera.Turn * 5);
        h.Expect(sink.Count == 2 && !source.IsOpen, "and it looks no more and sends nothing");

        var inner = new TestClock();
        var stepped = new SteppedClock(inner);
        var steppedSink = new Frames();
        var steppedSource = new StandInCamera { Next = Jpeg(1000) };
        using var steppedCamera = new ExamCamera(steppedSource, () => NoticeSight.Seen, () => membership, () => steppedSink, _tenant, () => _device, stepped, _ => { });
        _ = steppedCamera.Open();
        _ = inner.AdvanceTo(ExamCamera.FirstTurn);
        stepped.Back = TimeSpan.FromHours(1);
        steppedSource.Next = Jpeg(1500);
        inner.Advance(ExamCamera.Turn * 2);
        h.Expect(steppedSink.Count == 2, "a wall clock set back an hour holds nothing back: the ceiling is measured on the monotonic clock, as live video's is (the security review of the camera)");
    }

    private static void Stopping(Harness h)
    {
        h.Section("the camera stops itself on the first look that finds the notice gone, the membership no longer held or the camera failing, and says why: a reason from the protocol's fixed list, its own words only in the log (W35-S11-AC2, ADR-0092 decision 4, W35-S21-AC2, ADR-0093)");

        foreach ((string what, Action<Situation> make, CameraStopReason reason, string expected) in new (string, Action<Situation>, CameraStopReason, string)[]
        {
            ("the notice was taken off the screen", s => s.Sight = NoticeSight.Gone, CameraStopReason.NoticeRemoved, "the exam notice was taken off the screen"),
            ("the membership was released", s => s.Membership.Release(), CameraStopReason.MembershipEnded, "the membership it opened under is no longer held"),
            ("another membership is held", s => s.Membership = new HeldMembership(Guid.NewGuid()), CameraStopReason.MembershipEnded, "the membership it opened under is no longer held"),
            ("the camera failed", s => s.Source.Throw = new InvalidOperationException("the camera's stream ended"), CameraStopReason.CameraFailed, "the camera failed: the camera's stream ended"),
            ("the camera failed in a way nobody foresaw", s => s.Source.Throw = new ArgumentException("the driver's own words"), CameraStopReason.CameraFailed, "the camera failed (ArgumentException)"),
        })
        {
            var clock = new TestClock();
            var sink = new Frames();
            var said = new List<string>();
            var situation = new Situation();
            using var camera = new ExamCamera(situation.Source, () => situation.Sight, () => situation.Membership, () => sink, _tenant, () => _device, clock, said.Add);
            var stopped = new List<CameraStop>();
            camera.StoppedOnItsOwn += stopped.Add;
            _ = camera.Open();
            _ = clock.AdvanceTo(ExamCamera.FirstTurn);
            make(situation);
            situation.Source.Next = Jpeg(5000);
            clock.Advance(ExamCamera.Turn * 2);
            h.Expect(!camera.IsOn && !situation.Source.IsOpen && stopped.SequenceEqual([new CameraStop(reason, expected)]) && sink.Count == 1 && said.Contains("the exam camera stopped itself: " + expected), $"{what}: the camera stopped and said so, as {reason} and in the log as '{expected}', and two seconds on, when a changed picture would have gone, it sent nothing");
        }

        var pausedClock = new TestClock();
        var pausedSink = new Frames();
        var paused = new Situation();
        using var waiting = new ExamCamera(paused.Source, () => paused.Sight, () => paused.Membership, () => pausedSink, _tenant, () => _device, pausedClock, _ => { });
        var pausedStops = new List<CameraStop>();
        waiting.StoppedOnItsOwn += pausedStops.Add;
        _ = waiting.Open();
        _ = pausedClock.AdvanceTo(ExamCamera.FirstTurn);
        paused.Sight = NoticeSight.Unseen;
        paused.Source.Next = Jpeg(5000);
        pausedClock.Advance(ExamCamera.Turn * 5);
        bool held = pausedSink.Count == 1 && waiting.IsOn && pausedStops.Count == 0 && paused.Source.Grabs == 1;
        paused.Sight = NoticeSight.Seen;
        pausedClock.Advance(ExamCamera.Turn);
        h.Expect(held && pausedSink.Count == 2 && waiting.IsOn, "the notice drawn but not seen (the screen locked, a window over it): no picture is taken or sent and the camera waits, open; seen again, its pictures go again (the senior review of the camera)");

        var noisy = new Situation();
        using var told = new ExamCamera(noisy.Source, () => noisy.Sight, () => noisy.Membership, () => null, _tenant, () => _device, TimeProvider.System, _ => { });
        told.StoppedOnItsOwn += _ => throw new InvalidOperationException("the one told failed");
        _ = told.Open();
        noisy.Sight = NoticeSight.Gone;
        bool escaped = false;
        try
        {
            told.TurnOnce();
        }
        catch (InvalidOperationException)
        {
            escaped = true;
        }

        h.Expect(!escaped && !told.IsOn, "a listener that throws when told never reaches the camera's timer, and the camera is still stopped");
    }

    private static void Racing(Harness h)
    {
        h.Section("a camera closed while it is being looked at sends nothing it took, and is not said to have stopped on its own (W35-S11-AC5)");

        var sink = new Frames();
        var membership = new HeldMembership(Guid.NewGuid());
        using var hold = new ManualResetEventSlim();
        using var grabbing = new ManualResetEventSlim();
        var source = new StandInCamera { Next = Jpeg(1000), Hold = hold, Grabbing = grabbing };
        using var camera = new ExamCamera(source, () => NoticeSight.Seen, () => membership, () => sink, _tenant, () => _device, new TestClock(), _ => { });
        var stopped = new List<CameraStop>();
        camera.StoppedOnItsOwn += stopped.Add;
        _ = camera.Open();
        Task looking = Task.Run(camera.TurnOnce);
        h.Expect(grabbing.Wait(TimeSpan.FromSeconds(5)), "a look has begun reading the camera");
        camera.TurnOnce();
        h.Equal(source.Grabs, 1, "a second look while one reads the camera waits for nothing and reads nothing: one look at a time");
        camera.Close();
        hold.Set();
        h.Expect(looking.Wait(TimeSpan.FromSeconds(5)) && sink.Count == 0 && stopped.Count == 0, "closed meanwhile by the exam's end or a release, the picture it was taking is dropped, and the camera is not said to have stopped on its own");

        using var holdAgain = new ManualResetEventSlim();
        using var grabbingAgain = new ManualResetEventSlim();
        var failing = new StandInCamera { Next = Jpeg(1000), Hold = holdAgain, Grabbing = grabbingAgain };
        using var closing = new ExamCamera(failing, () => NoticeSight.Seen, () => membership, () => sink, _tenant, () => _device, new TestClock(), _ => { });
        var stoppedAgain = new List<CameraStop>();
        closing.StoppedOnItsOwn += stoppedAgain.Add;
        _ = closing.Open();
        Task reading = Task.Run(closing.TurnOnce);
        _ = grabbingAgain.Wait(TimeSpan.FromSeconds(5));
        closing.Close();
        failing.Throw = new ObjectDisposedException("the camera");
        holdAgain.Set();
        h.Expect(reading.Wait(TimeSpan.FromSeconds(5)) && stoppedAgain.Count == 0 && sink.Count == 0, "and one whose read then fails, as a closed camera's does, is not said to have stopped on its own either");

        var stubborn = new StandInCamera { Next = Jpeg(1000), StaysOpen = true };
        using var held = new ExamCamera(stubborn, () => NoticeSight.Seen, () => membership, () => null, _tenant, () => _device, new TestClock(), _ => { });
        _ = held.Open();
        held.Close();
        h.Expect(held.IsOn, "a camera that has not let go when it is closed is said to be on, so a release that could not stop it stays owed rather than looking done (ADR-0015)");
    }

    private static void Rechecked(Harness h)
    {
        h.Section("a picture is handed on only if the notice is still on the screen and the membership still held once the camera has been read, and an opening never meets a close still under way (W35-S11-AC2, AC5, the security review of the camera)");

        foreach ((string what, Action<Situation> make) in new (string, Action<Situation>)[]
        {
            ("the notice left the screen", s => s.Sight = NoticeSight.Gone),
            ("the membership was released", s => s.Membership.Release()),
            ("another membership became the one held, or a release marked this one before ending it", s => s.Membership = new HeldMembership(Guid.NewGuid())),
        })
        {
            var sink = new Frames();
            using var hold = new ManualResetEventSlim();
            using var grabbing = new ManualResetEventSlim();
            var situation = new Situation { Source = new StandInCamera { Next = Jpeg(1000), Hold = hold, Grabbing = grabbing } };
            using var camera = new ExamCamera(situation.Source, () => situation.Sight, () => situation.Membership, () => sink, _tenant, () => _device, new TestClock(), _ => { });
            _ = camera.Open();
            Task looking = Task.Run(camera.TurnOnce);
            _ = grabbing.Wait(TimeSpan.FromSeconds(5));
            make(situation);
            hold.Set();
            h.Expect(looking.Wait(TimeSpan.FromSeconds(5)) && sink.Count == 0, $"{what} while the camera was being read: the picture it took is not handed on");
        }

        using var holdClose = new ManualResetEventSlim();
        using var closing = new ManualResetEventSlim();
        var source = new StandInCamera { Next = Jpeg(1000), CloseHold = holdClose, Closing = closing };
        var member = new HeldMembership(Guid.NewGuid());
        using var reopened = new ExamCamera(source, () => NoticeSight.Seen, () => member, () => null, _tenant, () => _device, new TestClock(), _ => { });
        _ = reopened.Open();
        Task closed = Task.Run(reopened.Close);
        _ = closing.Wait(TimeSpan.FromSeconds(5));
        Task<string?> opening = Task.Run(reopened.Open);
        bool waited = !opening.Wait(TimeSpan.FromMilliseconds(300));
        holdClose.Set();
        bool done = closed.Wait(TimeSpan.FromSeconds(5)) && opening.Wait(TimeSpan.FromSeconds(5));
        h.Expect(waited && done && opening.Result is null && reopened.IsOn && source.IsOpen && source.Opens == 2, "an opening while a close is still shutting the camera waits for it, then opens the camera again: never on with the camera shut under it");
    }

    private static void Doors(Harness h)
    {
        h.Section("the camera has one door: only the exam camera opens a camera source, after its gate, and only the agent's exam mode makes the real camera (W35-S11-AC2, as the Mac's CameraTests, W9-S4-AC3)");

        string source = Path.Combine(Repository.Root(), "src");
        List<(string File, string Line)> lines = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file).Select(line => (File: Path.GetRelativePath(source, file).Replace('\\', '/'), Line: line.Trim())))
            .Where(found => !found.Line.StartsWith("//", StringComparison.Ordinal) && !found.Line.StartsWith("///", StringComparison.Ordinal))];
        List<string> openers = [.. lines.Where(found => found.Line.Contains("_source.Open()", StringComparison.Ordinal)).Select(found => found.File)];
        h.Expect(openers.SequenceEqual(["Toesig.Agent.Core/Exam/ExamCamera.cs"]), "a camera source is opened in one place, the exam camera's own opening, after its gate (" + string.Join(", ", openers) + ")");
        List<string> makers = [.. lines.Where(found => found.Line.Contains("MediaFoundationCamera.ForThisComputer()", StringComparison.Ordinal)).Select(found => found.File)];
        h.Expect(makers.SequenceEqual(["Toesig.Agent/Program.cs"]), "and the real camera is made in one place, the agent's exam mode (" + string.Join(", ", makers) + ")");
        h.Expect(!lines.Exists(found => found.Line.Contains("MediaFoundationCamera.ForFile(", StringComparison.Ordinal) && !found.File.EndsWith("MediaFoundationCamera.cs", StringComparison.Ordinal)), "and no source but the tests reads a file as a camera");
    }

    private static void Controlled(Harness h)
    {
        h.Section("when the camera stops itself, the exam's notice is drawn again saying the camera is off, never left saying it is on, and the relay is to be told once, naming the exam (W35-S11-AC2, ADR-0092 decision 4, W35-S21-AC2, ADR-0093)");

        var notice = new LineNotice();
        var source = new StandInCamera { Next = Jpeg(1000) };
        var membership = new HeldMembership(Guid.NewGuid());
        using var camera = new ExamCamera(source, () => notice.IsShowing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, new TestClock(), _ => { });
        var none = new NotYetBuilt();
        var exam = new ExamController(notice, camera, none, new Granting(), () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        camera.StoppedOnItsOwn += exam.CameraStopped;
        var told = new List<(Guid Exam, CameraStopReason Reason)>();
        exam.CameraStoppedItself += (stopped, reason) => told.Add((stopped, reason));
        Guid session = Guid.NewGuid();
        ExamStarted? started = exam.StartAsync(new ExamStart(session, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        h.Expect(started is { Outcome.Failed.Count: 0 } && camera.IsOn && notice.Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraOnly) && !exam.CameraOffIn(session), "granted, the notice says the camera is on and then the camera opens");
        notice.IsShowing = false;
        camera.TurnOnce();
        h.Expect(!camera.IsOn && notice.IsShowing && notice.Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither), "the notice gone, the camera stops itself, and the notice is drawn again saying the camera is off");
        h.Expect(told.SequenceEqual([(session, CameraStopReason.NoticeRemoved)]) && exam.CameraOffIn(session) && !exam.CameraOffIn(Guid.NewGuid()), "and the exam says so for the relay, once, naming itself and why; its camera is off in that exam and no other");
        h.Expect(exam.StandingStop == (session, CameraStopReason.NoticeRemoved), "and the stop stands, for a new connection to tell again (the senior review of W35's forty-eighth milestone)");
        int drawn = notice.Shows;
        exam.CameraStopped(new CameraStop(CameraStopReason.CameraFailed, "said again"));
        h.Expect(notice.Shows == drawn && told.Count == 1, "told again, the notice already says the camera is off: it is not drawn again, and the relay is not told twice");
        _ = exam.StartAsync(new ExamStart(session, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        bool reopenedOn = camera.IsOn && !exam.CameraOffIn(session);
        exam.CameraStopped(new CameraStop(CameraStopReason.NoticeRemoved, "a stop said late, after the camera opened again"));
        h.Expect(reopenedOn && camera.IsOn && notice.Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraOnly) && told.Count == 1, "a stop said late, once the camera has opened again, never draws the notice saying it is off over a running camera, nor tells the relay it stopped");
        h.Expect(exam.StandingStop is null, "and with the camera open again, no stop stands");
        _ = exam.End(session, [ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        exam.CameraStopped(new CameraStop(CameraStopReason.MembershipEnded, "after the exam"));
        h.Expect(!notice.IsShowing && told.Count == 1 && !exam.CameraOffIn(session), "and with no exam running, a camera stopping draws no notice and tells nothing");

        // An exam whose camera its own end stopped, still allowed it when the end came: a stop said late, as a turn that raced the end
        // would say it, draws nothing after the exam is over.
        Guid later = Guid.NewGuid();
        _ = exam.StartAsync(new ExamStart(later, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        bool reopened = camera.IsOn;
        _ = exam.End(later, [ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        exam.CameraStopped(new CameraStop(CameraStopReason.NoticeRemoved, "said after the exam's end"));
        h.Expect(reopened && !camera.IsOn && !notice.IsShowing && told.Count == 1, "an exam ended with its camera on, then told the camera stopped, draws no notice and tells nothing after it is over");

        // A stop that stood when its exam ended stands no longer: the exam it stopped in is over.
        Guid stoppedThenEnded = Guid.NewGuid();
        _ = exam.StartAsync(new ExamStart(stoppedThenEnded, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        notice.IsShowing = false;
        camera.TurnOnce();
        bool stood = exam.StandingStop == (stoppedThenEnded, CameraStopReason.NoticeRemoved);
        _ = exam.End(stoppedThenEnded, [ExamController.CameraStop, ExamController.CameraIndicatorClear]);
        h.Expect(stood && exam.StandingStop is null, "a stop that stood when its exam ended stands no longer");

        // Another exam whose student refused the camera, started while the last one's camera ran: the last camera is closed by the
        // controller, not stopped on its own, and a stop said late is not this exam's camera stopping.
        Guid refusing = Guid.NewGuid();
        var answering = new Granting();
        var replacedNotice = new LineNotice();
        using var replacedCamera = new ExamCamera(new StandInCamera { Next = Jpeg(1000) }, () => replacedNotice.IsShowing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, new TestClock(), _ => { });
        var replaced = new ExamController(replacedNotice, replacedCamera, none, answering, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        replacedCamera.StoppedOnItsOwn += replaced.CameraStopped;
        var toldReplaced = new List<(Guid Exam, CameraStopReason Reason)>();
        replaced.CameraStoppedItself += (stopped, reason) => toldReplaced.Add((stopped, reason));
        _ = replaced.StartAsync(new ExamStart(Guid.NewGuid(), membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        bool firstOn = replacedCamera.IsOn;
        answering.Camera = GrantState.Refused;
        _ = replaced.StartAsync(new ExamStart(refusing, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        replaced.CameraStopped(new CameraStop(CameraStopReason.CameraFailed, "the last exam's camera, said late"));
        h.Expect(firstOn && !replacedCamera.IsOn && toldReplaced.Count == 0, "a new exam that closed the last one's camera tells nothing, and a stop said late is not told against the new exam, whose notice never said the camera was on");
    }

    private static void Guarded(Harness h)
    {
        h.Section("the camera never opens under a notice saying it is off: drawn from the grant before each opening, never opened by an exam's end, and closed when another exam replaces its own (W35-S11-AC2, the security review of the camera)");

        var membership = new HeldMembership(Guid.NewGuid());
        var none = new NotYetBuilt();
        Guid session = Guid.NewGuid();

        var notice = new LineNotice();
        var flaky = new StandInCamera { Next = Jpeg(1000), Refuse = "the camera is busy for a moment", RefuseOnce = true };
        using var retried = new ExamCamera(flaky, () => notice.IsShowing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, new TestClock(), _ => { });
        var again = new ExamController(notice, retried, none, new Granting(), () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        ExamStarted? twice = again.StartAsync(new ExamStart(session, membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        h.Expect(twice is not null && retried.IsOn && notice.Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraOnly) && again.SaysCameraOn, "a camera that would not open the first time and opens the second is drawn again as on before it opens, never left under a notice saying it is off");

        EffectOutcome ended = again.End(session, [ExamController.CameraStop, ExamController.CameraStart]);
        h.Expect(!retried.IsOn && ended.Failed.SingleOrDefault() is { Effect: ExamController.CameraStart } refused && refused.Detail == "an exam's end never opens the camera", "an exam's end that names the camera's start is refused it: an end never opens the camera");

        var replacedNotice = new LineNotice();
        var source = new StandInCamera { Next = Jpeg(1000) };
        using var camera = new ExamCamera(source, () => replacedNotice.IsShowing ? NoticeSight.Seen : NoticeSight.Gone, () => membership, () => null, _tenant, () => _device, new TestClock(), _ => { });
        var answering = new Granting();
        var replaced = new ExamController(replacedNotice, camera, none, answering, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        _ = replaced.StartAsync(new ExamStart(Guid.NewGuid(), membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        bool first = camera.IsOn;
        answering.Camera = GrantState.Refused;
        _ = replaced.StartAsync(new ExamStart(Guid.NewGuid(), membership.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), id => id == membership.Id).GetAwaiter().GetResult();
        h.Expect(first && !camera.IsOn && replacedNotice.Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither), "a new exam whose student refuses the camera, started while the last exam's camera is on, closes that camera first: it never goes on under the new notice saying it is off");
    }

#if TOESIG_DEVELOPMENT
    private static readonly Guid _member = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("an exam camera over the wire, as the agent builds exam mode: granted, its pictures reach the relay as camera frames under the membership; the notice gone, it stops and the notice says so; a release closes it before it is acknowledged (W35-S11-AC1, AC2, AC5, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        var source = new StandInCamera { Next = Jpeg(1000) };
        AgentSession? session = null;
        var ridge = new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
        (ExamController exam, WindowsExamNotice made, ExamCamera? madeCamera) = WindowsExamMode.Make(
            ui,
            () => ridge,
            () => (PrivacyState.Allowed, PrivacyState.Allowed),
            WindowsExamMode.SessionCamera(source, () => session, connection, TimeProvider.System, _ => { }),
            new Granting());
        using WindowsExamNotice notice = made;
        using ExamCamera camera = madeCamera ?? throw new InvalidOperationException("no camera was made");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
        session = built;
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room");

        Guid first = Guid.NewGuid();
        relay.Send(Begin(first));
        string? grant = LiveVideoTests.Until(relay, "examGrant");
        string? started = LiveVideoTests.Until(relay, "examStartAck");
        h.Expect(grant is not null && LiveVideoTests.Field(grant, "camera") == "GRANTED" && started is not null && !started.Contains("\"failed\":[{", StringComparison.Ordinal) && ExamWire.Problem(Encoding.UTF8.GetBytes(started), "ExamStartAck") is null, "the camera granted, the start acknowledged with nothing failed");
        h.Expect(camera.IsOn && notice.IsShowing && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.CameraOnly), "the notice on the screen saying the camera is on, and the camera open");
        // @ac(W44-S2-AC1) The session's answer to the icon, through a real exam over the test relay.
        h.Expect(built.CameraMayBeOn, "and the session tells the notification-area icon the camera is on, so its menu never says it is off (W35-S18-AC6's review, R7-1)");
        byte[]? frame = Camera(relay);
        h.Expect(frame is not null && new Guid(frame.AsSpan(52, 16), bigEndian: true) == _member && frame.AsSpan(FrameEnvelope.HeaderBytes).SequenceEqual(source.Next), "its picture reaches the relay as a camera frame under the membership");

        _ = notice.Clear();
        h.Expect(Eventually.Reaches(() => camera.IsOn ? 0 : 1, 1, TimeSpan.FromSeconds(5)) && Eventually.Reaches(() => notice.IsShowing && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.Neither) ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "the notice taken off the screen, the camera stops itself within a second, and the notice is drawn again saying the camera is off");
        string? stopped = LiveVideoTests.Until(relay, "cameraStopped");
        h.Expect(stopped is not null && LiveVideoTests.Field(stopped, "examSessionId") == first.ToString("D") && LiveVideoTests.Field(stopped, "reason") == "notice_removed" && ExamWire.Problem(Encoding.UTF8.GetBytes(stopped), "CameraStopped") is null, "and the relay is told: cameraStopped, naming the exam and why from the protocol's list, in a message that meets the schema copy (W35-S21-AC2, ADR-0093)");

        h.Expect(camera.Open() is { } refusedNow && refusedNow.StartsWith("refused", StringComparison.Ordinal) && !camera.IsOn, "and with the notice on the screen but saying the camera is off, the camera itself refuses to open: its gate asks what the notice says, not only that it shows");

        Guid second = Guid.NewGuid();
        relay.Send(Begin(second));
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "another exam: the camera open again");

        // An earlier membership's release, sent again late while this one's exam runs, never stops this exam's camera (the senior review of
        // the whole of W35, L4).
        Guid earlier = Guid.NewGuid();
        relay.Send($$"""{"type":"release","membershipId":"{{earlier:D}}","releasedAt":"2026-12-04T05:09:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        string? staleAck = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(staleAck is not null && LiveVideoTests.Field(staleAck, "membershipId") == earlier.ToString("D") && camera.IsOn && notice.IsShowing, "an earlier membership's release sent again is acknowledged and leaves this exam's camera on and its notice up");

        // Reports whose turn comes only once the camera is open again, as one queued behind a start would: neither is sent.
        built.ReportCameraStopped(second, CameraStopReason.NoticeRemoved);
        built.ReportCameraStopped(first, CameraStopReason.CameraFailed);
        relay.Send($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:10:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        List<string>? heard = HeardUntil(relay, "releaseAck");
        string? released = heard?[^1];
        bool offAtRelease = !camera.IsOn && !source.IsOpen;
        h.Expect(released is not null && offAtRelease && !released.Contains("\"failed\":[{", StringComparison.Ordinal), "a release closes the camera before it is acknowledged, with nothing failed");
        h.Expect(!built.CameraMayBeOn, "and the icon is then told the camera is off");
        h.Expect(heard is not null && !heard.Exists(text => LiveVideoTests.Field(text, "type") == "cameraStopped"), "and nothing told the relay the camera stopped on its own: not a report whose turn came once the camera was open again, for its exam or the last, and not the release's closing of it (W35-S21-AC2)");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && ui.Faults == 0, "and the connection ends when the agent stops, nothing on the interface thread having failed");
    }

    private static void ToldAgain(Harness h, string folder)
    {
        h.Section("a camera's stop that still stands is told again on the next connection, since one sent while the link was down is lost (W35-S21-AC2, ADR-0093 as built, the senior review of W35's forty-eighth milestone, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);

        // The relay ends the first connection as soon as it has heard the first stop, as a link that dropped would have ended it.
        int stops = 0;
        using var relay = new TestRelay(
            authority,
            TestRelay.Greeting("10", "300"),
            answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null,
            closeAfter: text => LiveVideoTests.Field(text, "type") == "cameraStopped" && Interlocked.Increment(ref stops) == 1);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        var source = new StandInCamera { Next = Jpeg(1000) };
        AgentSession? session = null;
        var ridge = new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
        (ExamController exam, WindowsExamNotice made, ExamCamera? madeCamera) = WindowsExamMode.Make(
            ui,
            () => ridge,
            () => (PrivacyState.Allowed, PrivacyState.Allowed),
            WindowsExamMode.SessionCamera(source, () => session, connection, TimeProvider.System, _ => { }),
            new Granting());
        using WindowsExamNotice notice = made;
        using ExamCamera camera = madeCamera ?? throw new InvalidOperationException("no camera was made");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
        session = built;
        using var stop = new CancellationTokenSource();
        Task running = new RelayLink(connection, null, new Backoff(random: () => 0.0)).RunAsync(stop.Token);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room");

        Guid examSession = Guid.NewGuid();
        relay.Send(Begin(examSession));
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "the camera open for the exam");

        _ = notice.Clear();
        string? first = LiveVideoTests.Until(relay, "cameraStopped");
        h.Expect(first is not null && LiveVideoTests.Field(first, "reason") == "notice_removed", "the notice taken away: the stop is told, and the relay ends that connection");
        string? again = LiveVideoTests.Until(relay, "cameraStopped");
        h.Expect(again is not null && relay.Connections >= 2 && LiveVideoTests.Field(again, "examSessionId") == examSession.ToString("D") && LiveVideoTests.Field(again, "reason") == "notice_removed" && !camera.IsOn, "the next connection tells it again: the same exam and reason, with the camera still off");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && ui.Faults == 0, "and the link ends when the agent stops, nothing on the interface thread having failed");
    }

    // @ac(W35-S23-AC4) The hello names the exam the agent holds, and none once its end is applied or a release has stopped it.
    private static void HeldInTheHello(Harness h, string folder)
    {
        h.Section("the hello names the exam the agent holds, as the Mac's does, and none once its end is applied or a release has stopped it: a reconnect in the middle of an exam is not sent the whole exam again, and an exam the server no longer has can be stood down (W35-S23-AC4, W21-S2-AC4, W9-S3-AC2, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);

        // The relay ends the connection once the exam's start is acknowledged, once its end is and once the second exam's start is, as
        // a dropped link would have ended each.
        int closes = 0;
        using var relay = new TestRelay(
            authority,
            TestRelay.Greeting("10", "300"),
            answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null,
            closeAfter: text => LiveVideoTests.Field(text, "type") is "examStartAck" or "examEndAck" && Interlocked.Increment(ref closes) <= 3);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        var source = new StandInCamera { Next = Jpeg(1000) };
        AgentSession? session = null;
        var ridge = new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
        (ExamController exam, WindowsExamNotice made, ExamCamera? madeCamera) = WindowsExamMode.Make(
            ui,
            () => ridge,
            () => (PrivacyState.Allowed, PrivacyState.Allowed),
            WindowsExamMode.SessionCamera(source, () => session, connection, TimeProvider.System, _ => { }),
            new Granting());
        using WindowsExamNotice notice = made;
        using ExamCamera camera = madeCamera ?? throw new InvalidOperationException("no camera was made");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: exam);
        session = built;
        using var stop = new CancellationTokenSource();
        Task running = new RelayLink(connection, null, new Backoff(random: () => 0.0)).RunAsync(stop.Token);
        string? hello = LiveVideoTests.Until(relay, "hello");
        h.Expect(hello is not null && LiveVideoTests.Field(hello, "activeExamSessionId") is null, "before any exam, the hello names none");
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room");

        Guid examSession = Guid.NewGuid();
        relay.Send(Begin(examSession));
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "the camera open for the exam, and the relay ends that connection");
        string? again = LiveVideoTests.Until(relay, "hello");
        h.Expect(again is not null && LiveVideoTests.Field(again, "activeExamSessionId") == examSession.ToString("D") && camera.IsOn, "the next connection's hello names the exam, whose camera carried on across the lost link");
        h.Expect(again is not null && AgentHello.Problem(Encoding.UTF8.GetBytes(again)) is null, "in a hello that meets the schema copy");

        relay.Send($$"""{"type":"examEnd","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","endedAt":"2026-12-04T05:30:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["MIC_STOP","CAMERA_STOP","CAMERA_INDICATOR_CLEAR"]}""");
        h.Expect(LiveVideoTests.Until(relay, "examEndAck") is not null && !camera.IsOn, "the exam's end applied, the camera off, and the relay ends that connection");
        string? ended = LiveVideoTests.Until(relay, "hello");
        h.Expect(ended is not null && LiveVideoTests.Field(ended, "activeExamSessionId") is null && LiveVideoTests.Field(ended, "activeMembershipId") == _member.ToString("D"), "the next hello names no exam, and still the membership");

        Guid secondExam = Guid.NewGuid();
        relay.Send(Begin(secondExam));
        h.Expect(LiveVideoTests.Until(relay, "examStartAck") is not null && Eventually.Reaches(() => camera.IsOn ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "another exam's camera open, and the relay ends that connection");
        string? second = LiveVideoTests.Until(relay, "hello");
        h.Expect(second is not null && LiveVideoTests.Field(second, "activeExamSessionId") == secondExam.ToString("D"), "the next hello names the new exam");
        relay.Send($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:40:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        h.Expect(LiveVideoTests.Until(relay, "releaseAck") is not null && !camera.IsOn, "a release stops it");
        h.Expect(Eventually.Reaches(() => built.HeldExam is null ? 1 : 0, 1, TimeSpan.FromSeconds(5)), "and the exam the hello would name is none: a release that stopped the camera ends the exam's claim as well");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && ui.Faults == 0, "and the link ends when the agent stops, nothing on the interface thread having failed");
    }

    // Every message the relay hears up to and including the first of the kind given; null if it never comes.
    private static List<string>? HeardUntil(TestRelay relay, string kind)
    {
        var heard = new List<string>();
        for (int i = 0; i < 30; i++)
        {
            if (relay.Next() is not { } text)
            {
                return null;
            }

            heard.Add(text);
            if (LiveVideoTests.Field(text, "type") == kind)
            {
                return heard;
            }
        }

        return null;
    }

    // The next camera frame the relay has, skipping the stills.
    private static byte[]? Camera(TestRelay relay)
    {
        for (int i = 0; i < 20; i++)
        {
            if (relay.NextFrame() is not { } frame)
            {
                return null;
            }

            if (frame.Length > FrameEnvelope.HeaderBytes && frame[73] == 1)
            {
                return frame;
            }
        }

        return null;
    }

    private static string Begin(Guid examSession) =>
        $$"""{"type":"examStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""";
#endif

    // A JPEG's first bytes, then filler to the size asked: the camera's encoded size is all the change detector reads.
    private static byte[] Jpeg(int size)
    {
        byte[] bytes = new byte[size];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        return bytes;
    }

    private sealed class Situation
    {
        public StandInCamera Source { get; init; } = new() { Next = Jpeg(1000) };

        public NoticeSight Sight { get; set; } = NoticeSight.Seen;

        public HeldMembership Membership { get; set; } = new(Guid.NewGuid());
    }

    // The test clock with a wall clock that can be set back, as Windows Time or a student can: timers and the monotonic clock go on as before.
    private sealed class SteppedClock(TestClock inner) : TimeProvider
    {
        public TimeSpan Back { get; set; }

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow() - Back;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => inner.CreateTimer(callback, state, dueTime, period);
    }

    // What the camera hands the connection, in order.
    private sealed class Frames : IFrameSink
    {
        private readonly Lock _gate = new();
        private readonly List<byte[]> _frames = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _frames.Count;
                }
            }
        }

        public byte[] At(int index)
        {
            lock (_gate)
            {
                return _frames[index];
            }
        }

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            lock (_gate)
            {
                _frames.Add(frame);
            }

            return Task.FromResult(true);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }

    // The notice, as the exam's controller sees it: what it last said, and whether it shows.
    private sealed class LineNotice : IExamNotice
    {
        public bool IsShowing { get; set; }

        public string? Line { get; private set; }

        public int Shows { get; private set; }

        public string? Show(string line)
        {
            Line = line;
            IsShowing = true;
            Shows++;
            return null;
        }

        public string? Clear()
        {
            IsShowing = false;
            return null;
        }
    }

    // The student's answer, as the question would give it: the camera granted unless the test says otherwise; the microphone, not built,
    // unavailable.
    private sealed class Granting : IExamAsk
    {
        public string? WhyNoCamera() => null;

        public GrantState Camera { get; set; } = GrantState.Granted;

        public Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown) => Task.FromResult<ExamGrant?>(new ExamGrant(Camera, GrantState.Unavailable));
    }

    // A camera a test drives: what it gives next, whether it refuses or fails and a hold to keep a look reading it.
    private sealed class StandInCamera : ICameraSource
    {
        private readonly Lock _gate = new();
        private int _grabs;

        public bool IsOpen { get; private set; }

        public int Opens { get; private set; }

        public int Closes { get; private set; }

        public int Grabs => Volatile.Read(ref _grabs);

        public string? Refuse { get; set; }

        public bool RefuseOnce { get; init; }

        public string Name => "a stand-in camera";

        public bool StaysOpen { get; init; }

        public ManualResetEventSlim? CloseHold { get; init; }

        public ManualResetEventSlim? Closing { get; init; }

        public byte[]? Next { get; set; }

        public Exception? Throw { get; set; }

        public ManualResetEventSlim? Hold { get; init; }

        public ManualResetEventSlim? Grabbing { get; init; }

        public (int Width, int Quality) Asked { get; private set; }

        public string? Open()
        {
            lock (_gate)
            {
                if (Refuse is { } refusal)
                {
                    if (RefuseOnce)
                    {
                        Refuse = null;
                    }

                    return refusal;
                }

                Opens++;
                IsOpen = true;
                return null;
            }
        }

        public byte[]? Grab(int maxWidth, int quality)
        {
            _ = Interlocked.Increment(ref _grabs);
            Asked = (maxWidth, quality);
            Grabbing?.Set();
            _ = Hold?.Wait(TimeSpan.FromSeconds(10));
            return Throw is { } failure ? throw failure : Next;
        }

        public void Close()
        {
            Closing?.Set();
            _ = CloseHold?.Wait(TimeSpan.FromSeconds(10));
            lock (_gate)
            {
                Closes++;
                IsOpen = StaysOpen && IsOpen;
            }
        }
    }
}
