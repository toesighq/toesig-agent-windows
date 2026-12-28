using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;
#if TOESIG_DEVELOPMENT
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
#endif

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W50-S7-AC1) @ac(W50-S7-AC2) Nothing of the screen or the camera is sent while the screen is locked, by the agent's own rule
/// (the owner's D156 and D168, ADR-0095 as amended), as the Mac's ScreenLockCaptureTests show for the Mac. The agent reads its own
/// session's lock and which desktop takes the input every time it asks. While that says locked no still is captured or sent, no live video
/// frame is taken, encoded or sent and no exam camera still is taken or sent, whatever Desktop Duplication would give, with a look again
/// after each capture, and the beat says locked. The first thing after the unlock is a fresh picture: a whole one of every display, a
/// keyframe of live video and a camera still past the change detector. The lock is a stand-in everywhere but the two reads of this
/// computer, which lock nothing: no test locks the real screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenLockTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");
    private static readonly TimeSpan _tick = CaptureService.UsualTick;
    private static readonly DisplayInfo[] _one = [new(0, "one", 1920, 1080, true)];

    public static void Run(Harness h)
    {
        Rule(h);
        Reader(h);
        ThisComputer(h);
        Stills(h);
        TakenAsItLocked(h);
        Unreadable(h);
        Pumped(h);
        Sending(h);
        Composed(h);
        Camera(h);
        Beats(h);
        Wiring(h);
    }

    // @ac(W50-S7-AC1) The reader's rule, and the decision it carries: what cannot be read is taken as locked.
    private static void Rule(Harness h)
    {
        h.Section("the screen is unlocked only when Windows says the session is unlocked and the student's own desktop takes the input; anything else, what cannot be read included, is locked (W50-S7-AC1)");

        h.Expect(!WindowsScreenLock.Decide(SessionLockState.Unlocked, InputDesktop.Own), "the session unlocked and the student's own desktop taking the input: unlocked");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Locked, InputDesktop.Own), "the session locked: locked, whatever desktop takes the input");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Unlocked, InputDesktop.Other), "another desktop taking the input (the lock screen, an administrator's prompt, a desktop the agent may not open): locked");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Locked, InputDesktop.Other), "both: locked");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Unknown, InputDesktop.Own), "a session whose lock Windows did not say: locked, so nothing is sent while the agent cannot tell");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Unlocked, InputDesktop.Unnamed), "a desktop whose name could not be read: locked");
        h.Expect(WindowsScreenLock.Decide(SessionLockState.Unknown, InputDesktop.Unnamed) && WindowsScreenLock.Decide(SessionLockState.Unknown, InputDesktop.Other) && WindowsScreenLock.Decide(SessionLockState.Locked, InputDesktop.Unnamed), "and every other pairing: locked");

        h.Section("Windows' description of the session is read only in the form the agent knows: level 1, naming this process's own session (W50-S7-AC1)");

        h.Equal(WindowsScreenLock.Parse(1, 3, 3, 0).State, SessionLockState.Locked, "its flags 0, WTS_SESSIONSTATE_LOCK: locked");
        h.Equal(WindowsScreenLock.Parse(1, 3, 3, 1).State, SessionLockState.Unlocked, "its flags 1, WTS_SESSIONSTATE_UNLOCK: unlocked");
        h.Expect(WindowsScreenLock.Parse(1, 3, 3, -1) is { State: SessionLockState.Unknown, Why: { Length: > 0 } }, "its flags WTS_SESSIONSTATE_UNKNOWN: unknown, with why");
        h.Equal(WindowsScreenLock.Parse(1, 3, 3, 2).State, SessionLockState.Unknown, "and any other value: unknown");
        h.Equal(WindowsScreenLock.Parse(2, 3, 3, 1).State, SessionLockState.Unknown, "a description at another level, which the agent does not read: unknown, its flags never trusted");
        h.Equal(WindowsScreenLock.Parse(1, 4, 3, 1).State, SessionLockState.Unknown, "and one naming another session than this process's, as a description read at the wrong place would: unknown");

        h.Section("the desktop that takes the input: one the agent cannot open is another's, as the lock screen's and an administrator's prompt's are; only Default is the student's own (W50-S7-AC1)");

        h.Equal(WindowsScreenLock.Classify(opened: false, null, tooLong: false), InputDesktop.Other, "a desktop this user cannot open, as Windows refuses the lock screen's and the secure desktop's: another's, so locked");
        h.Equal(WindowsScreenLock.Classify(opened: true, "Default", tooLong: false), InputDesktop.Own, "one named Default: the student's own");
        h.Equal(WindowsScreenLock.Classify(opened: true, "default", tooLong: false), InputDesktop.Own, "in any case, as Windows compares its names");
        h.Equal(WindowsScreenLock.Classify(opened: true, "Winlogon", tooLong: false), InputDesktop.Other, "Winlogon, the lock screen's and the secure desktop's: another's");
        h.Equal(WindowsScreenLock.Classify(opened: true, "Default2", tooLong: false), InputDesktop.Other, "a desktop another program made, under a name like Default's: another's");
        h.Equal(WindowsScreenLock.Classify(opened: true, null, tooLong: true), InputDesktop.Other, "one whose name is too long to read is not Default: another's");
        h.Equal(WindowsScreenLock.Classify(opened: true, null, tooLong: false), InputDesktop.Unnamed, "and one whose name could not be read: unnamed, which the rule takes as locked");
    }

    // @ac(W50-S7-AC1) The reader asks Windows on every use, and says once in the agent's log when it cannot tell.
    private static void Reader(Harness h)
    {
        h.Section("the reader asks Windows each time it is asked and keeps nothing, and the agent's log is told once when it cannot tell and once when it can again (W50-S7-AC1)");

        var session = (State: SessionLockState.Unlocked, Why: (string?)null);
        var desktop = InputDesktop.Own;
        int sessionAsks = 0;
        var said = new List<string>();
        var reader = new WindowsScreenLock(() =>
        {
            sessionAsks++;
            return session;
        }, () => desktop, said.Add);
        h.Expect(!reader.IsLocked && sessionAsks == 1, "unlocked, the session asked");
        session = (SessionLockState.Locked, null);
        h.Expect(reader.IsLocked && sessionAsks == 2, "the session locks: the next ask says locked, nothing kept from the last");
        session = (SessionLockState.Unlocked, null);
        h.Expect(!reader.IsLocked, "and unlocked again at the ask after");
        desktop = InputDesktop.Other;
        int before = sessionAsks;
        h.Expect(reader.IsLocked && sessionAsks == before, "another desktop taking the input: locked, without the session being asked, which costs a call to Windows' session manager");
        desktop = InputDesktop.Own;
        h.Expect(said.Count == 0, "nothing said in the log while every answer could be read");
        session = (SessionLockState.Unknown, "Windows did not describe the session");
        h.Expect(reader.IsLocked && reader.IsLocked && reader.IsLocked, "a session Windows does not describe: locked at every ask");
        h.Expect(said.Count == 1 && said[0].Contains("Windows did not describe the session", StringComparison.Ordinal) && said[0].Contains("taken as locked", StringComparison.Ordinal), $"and said once in the agent's log, with why ({(said.Count > 0 ? said[0] : "nothing")})");
        session = (SessionLockState.Unlocked, null);
        h.Expect(!reader.IsLocked && said.Count == 2 && said[1].Contains("can be read again", StringComparison.Ordinal), "readable again: unlocked, and that said once");
        desktop = InputDesktop.Unnamed;
        h.Expect(reader.IsLocked && said.Count == 3 && said[2].Contains("could not be named", StringComparison.Ordinal), "a desktop that could not be named: locked, and said");
    }

    // @ac(W50-S7-AC1) The two reads of this computer, made without locking anything.
    private static void ThisComputer(Harness h)
    {
        h.Section("this computer's own reads, asked of Windows and locking nothing: Windows describes this process's own session in the form the agent reads, and names the desktop that takes the input (W50-S7-AC1)");

        (SessionLockState state, string? why) = WindowsScreenLock.ReadSession();
        h.Expect(state is SessionLockState.Locked or SessionLockState.Unlocked, $"the session read here says locked or unlocked, which it can only when the description is at level 1 and names this process's session (this computer: {state}{(why is null ? "" : $", {why}")})");
        InputDesktop desktop = WindowsScreenLock.ReadDesktop();
        h.Expect(desktop is InputDesktop.Own or InputDesktop.Other, $"and the desktop that takes the input is named (this computer: {desktop})");
        h.Expect(desktop != InputDesktop.Own || state == SessionLockState.Unlocked, $"with the student's own desktop taking the input, Windows says the session is unlocked: the two readings agree, and the flags are read where Windows puts them, not from a neighbouring field (this computer: {desktop}, {state})");
        var reader = new WindowsScreenLock();
        bool locked = reader.IsLocked;
        h.Equal(locked, WindowsScreenLock.Decide(state, desktop), $"the reader of this computer gives what its rule makes of the two (this computer: {(locked ? "locked" : "unlocked")})");
    }

    // @ac(W50-S7-AC1) @ac(W50-S7-AC2) Stills: nothing captured or sent while locked, whatever the source would give; a fresh whole picture at the unlock.
    private static void Stills(Harness h)
    {
        h.Section("no still is captured or sent while the screen is locked, whatever Windows would give, and the beat says locked (W50-S7-AC1)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var source = new StillSource();
        var sink = new RecordingSink();
        using var service = new CaptureService(source, () => _one, sink, _tenant, () => _device, clock, screenLock: screenLock);
        var held = new HeldMembership(Guid.NewGuid());
        h.Expect(clock.WaitFor(_tick) && service.StartCapture(held, CaptureScope.FullDesktop) && Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 1), "admitted on an unlocked screen: the first picture goes at the first tick");
        h.Expect(Step(clock, TimeSpan.FromSeconds(4)) && sink.Frames.Count == 1 && !service.SaysLocked, "a still screen sends nothing more, and the beat says active");

        screenLock.Locked = true;
        source.Changing = true;
        int captured = source.Captures;
        h.Expect(Step(clock, TimeSpan.FromSeconds(40)) && sink.Frames.Count == 1, "locked for forty seconds, the screen changing at every tick and the thirty-second floor passed: not one picture is sent");
        h.Expect(source.Captures == captured, "and the screen is not even captured, though the source would give a picture at every tick, as Desktop Duplication would if the lock left it working");
        h.Expect(service.SaysLocked && !service.IsInterrupted, "the beat says locked though Windows never interrupted capture: the agent's own reading, not Desktop Duplication's failure");
        h.Expect(service.IsCapturing && service.Gap is null, "and capture is held, not stopped: the student is still in the room");

        // @ac(W50-S7-AC2) A fresh, whole picture at the unlock, the forced keyframe past the floor.
        h.Section("at the unlock a fresh picture goes at once, whole, though the screen is as it was, and a proctor's request after it is honoured too (W50-S7-AC2)");

        source.Changing = false;
        screenLock.Locked = false;
        h.Expect(Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 2), "unlocked: a picture goes at the next tick");
        h.Expect(sink.Frames.Count == 2 && IsKeyframe(sink.Frames.Last()), "whole, a keyframe");
        h.Expect(!service.SaysLocked, "and the beat no longer says locked");
        h.Expect(Step(clock, TimeSpan.FromSeconds(4)) && sink.Frames.Count == 2, "a still screen again sends nothing more");

        // A short lock, unlocked well inside the floor with the screen exactly as it was: only the unlock's own forced keyframe sends now.
        screenLock.Locked = true;
        source.Changing = true;
        h.Expect(Step(clock, TimeSpan.FromSeconds(5)) && sink.Frames.Count == 2, "locked again for five seconds, the screen changing: nothing");
        h.Expect(!service.StillKeyframe(held.Id) && Step(clock) && sink.Frames.Count == 2, "a proctor's request while it is locked gives nothing, and is not counted against the five seconds a proctor's requests are held to");
        source.Changing = false;
        screenLock.Locked = false;
        h.Expect(Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 3) && IsKeyframe(sink.Frames.Last()), "unlocked inside the floor, the screen as it was before the lock, which the change detector would hold back: a fresh keyframe at once");
        h.Expect(service.StillKeyframe(held.Id) && Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 4), "and a proctor's request a second later, as the relay sends after a stretch it held, is honoured: neither the unlock's picture nor the request while it was locked started the five seconds");
    }

    // @ac(W50-S7-AC1) The look again after each capture.
    private static void TakenAsItLocked(Harness h)
    {
        h.Section("a picture taken as the screen locks is not sent, nor anything while it stays locked, and the unlock sends a fresh one in its place (W50-S7-AC1)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var source = new StillSource();
        var sink = new RecordingSink();
        using var service = new CaptureService(source, () => _one, sink, _tenant, () => _device, clock, screenLock: screenLock);
        var held = new HeldMembership(Guid.NewGuid());
        h.Expect(clock.WaitFor(_tick) && service.StartCapture(held, CaptureScope.FullDesktop) && Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 1), "capturing: the first picture");
        source.Changing = true;
        source.LockDuringNextCapture = screenLock;
        h.Expect(Step(clock, TimeSpan.FromSeconds(2)) && screenLock.Locked, "the screen locks in the middle of a capture of a changed screen");
        h.Expect(sink.Frames.Count == 1 && !sink.Frames.Any(frame => frame[^1] == StillSource.LockedLevel), "and the picture taken as it locked is not sent");
        h.Expect(Step(clock, TimeSpan.FromSeconds(4)) && sink.Frames.Count == 1, "nor is anything while it stays locked");
        source.Changing = false;
        screenLock.Locked = false;
        h.Expect(Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 2) && IsKeyframe(sink.Frames.Last()), "unlocked: a fresh keyframe in its place");
    }

    // @ac(W50-S7-AC1) A reader that fails is taken as locked.
    private static void Unreadable(Harness h)
    {
        h.Section("a reader that throws is taken as locked: nothing is captured or sent, and the beat says locked (W50-S7-AC1)");

        var clock = new TestClock();
        var screenLock = new Switch { Throws = true };
        var source = new StillSource { Changing = true };
        var sink = new RecordingSink();
        using var service = new CaptureService(source, () => _one, sink, _tenant, () => _device, clock, screenLock: screenLock);
        h.Expect(clock.WaitFor(_tick) && service.StartCapture(new HeldMembership(Guid.NewGuid()), CaptureScope.FullDesktop) && Step(clock, TimeSpan.FromSeconds(4)), "admitted, four ticks");
        h.Expect(sink.Frames.IsEmpty && source.Captures == 0 && service.SaysLocked, "nothing captured or sent, and the beat says locked");
        screenLock.Throws = false;
        h.Expect(Step(clock) && Eventually.Reaches(() => sink.Frames.Count, 1), "a reader that answers again, unlocked: the picture goes");
    }

    // @ac(W50-S7-AC1) @ac(W50-S7-AC2) Live video's frames, taken from the screen by the pump.
    private static void Pumped(Harness h)
    {
        h.Section("live video takes nothing from the screen and encodes nothing while it is locked, not even its last picture again, and its first frame after the unlock is a fresh keyframe (W50-S7-AC1, AC2)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var screen = new StandInScreen();
        var opened = new List<StandInEncoding>();
        (ILiveVideoEncoding?, string?) Open(int width, int height)
        {
            var encoding = new StandInEncoding();
            opened.Add(encoding);
            return (encoding, null);
        }

        var failures = new List<string>();
        using LiveVideoPump pump = LiveVideoPump.Start(screen, Open, 3840, failures.Add, clock, out string? why, screenLock)!;
        h.Expect(pump is not null && why is null && opened.Count == 1, "started");
        screen.Changing = true;
        pump!.Tick();
        h.Expect(opened[0].Frames.Count == 1, "unlocked: a frame the screen gives is encoded");
        screen.Changing = false;
        clock.Advance(TimeSpan.FromSeconds(1));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 2, "a still screen's last picture again after a second, as before");

        screenLock.Locked = true;
        screen.Changing = true;
        int taken = screen.Takes;
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            pump.Tick();
        }

        h.Expect(opened[0].Frames.Count == 2 && screen.Takes == taken, "locked for five seconds, the screen changing: it is not taken and nothing is encoded, not even its last picture again");

        screen.Changing = false;
        screenLock.Locked = false;
        int restarts = screen.Restarts;
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 3 && screen.Restarts == restarts + 1, "unlocked, the screen as it was: what live video last took is forgotten, so the still screen gives a picture at once");
        h.Expect(opened[0].Frames[^1].Keyframe, "encoded as a keyframe, so the stream starts again from it");

        screen.Changing = true;
        screen.LockDuringNextTake = screenLock;
        pump.Tick();
        h.Expect(screenLock.Locked && opened[0].Frames.Count == 3, "a frame taken as the screen locks is not encoded");
        clock.Advance(TimeSpan.FromSeconds(1));
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 3, "nor anything after it while it stays locked, its last picture included");
        screen.Changing = false;
        screenLock.Locked = false;
        pump.Tick();
        h.Expect(opened[0].Frames.Count == 4 && opened[0].Frames[^1].Keyframe, "unlocked: a fresh keyframe in its place");
        h.Expect(failures.Count == 0 && pump.IsOn, "and none of it is a failure: live video runs on through the lock");
    }

    // @ac(W50-S7-AC1) @ac(W50-S7-AC2) Live video's pictures, as the encoder hands them over.
    private static void Sending(Harness h)
    {
        h.Section("nothing the encoder hands over while the screen is locked is sent, a keyframe included, and no keyframe is asked for meanwhile; after the unlock the stream carries on from the next keyframe (W50-S7-AC1, AC2)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var sent = new List<byte[]>();
        int asked = 0;
        var allowance = new LiveVideoAllowance(clock);
        allowance.Configure(2_000_000);
        var sender = new LiveVideoSender(ProtocolSchema.Embedded.Video, new FrameIdentity(_tenant, _device, new HeldMembership(Guid.NewGuid())), frame =>
        {
            sent.Add(frame);
            return Task.FromResult(true);
        }, clock, allowance, () => asked++, _ => { }, screenLock);
        List<(bool Keyframe, byte[] Bytes)> pictures = Pictures();
        h.Expect(pictures[0].Keyframe && !pictures[1].Keyframe && pictures[5].Keyframe && !pictures[6].Keyframe, "the encoder's pictures, a keyframe and the pictures after it");
        sender.Picture(pictures[0].Bytes, 0);
        sender.Picture(pictures[1].Bytes, 0);
        h.Expect(sent.Count == 2, "unlocked: a keyframe and the picture after it are sent");

        // Each frame sent counts as in flight until the connection has written it, which the sender hears on the thread pool: waited for,
        // so no picture below is dropped for three in flight rather than for the lock.
        h.Expect(Eventually.Reaches(() => sender.InFlight == 0 ? 1 : 0, 1), "and both are written");
        screenLock.Locked = true;
        int askedBefore = asked;
        sender.Picture(pictures[2].Bytes, 0);
        sender.Picture(pictures[5].Bytes, 0);
        h.Expect(sent.Count == 2 && sender.Dropped == 2, "locked: neither picture handed over is sent, a keyframe included");
        h.Expect(asked == askedBefore, "and the encoder is not asked for a keyframe of a lock screen nobody may see");

        screenLock.Locked = false;
        sender.Picture(pictures[3].Bytes, 0);
        h.Expect(sent.Count == 2, "unlocked: a picture that depends on one never sent is not sent");
        sender.Picture(pictures[5].Bytes, 0);
        h.Expect(sent.Count == 3 && IsKeyframe(sent[2]) && Eventually.Reaches(() => sender.InFlight == 0 ? 1 : 0, 1), "the next keyframe is sent");
        sender.Picture(pictures[6].Bytes, 0);
        h.Expect(sent.Count == 4 && !IsKeyframe(sent[3]), "and the stream carries on from it");
    }

    // @ac(W50-S7-AC1) Live video on this computer: the one reader reaches both the frames taken and the pictures sent.
    private static void Composed(Harness h)
    {
        h.Section("live video on this computer gives the reader to its frames and its pictures alike: nothing encoded or sent while locked, a keyframe at the unlock (W50-S7-AC1, AC2)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var screen = new StandInScreen { Changing = true };
        var sink = new RecordingSink();
        StandInEncoding? encoding = null;
        Action<byte[], long>? pictures = null;
        LiveVideoEncoders open = (width, height, fps, ceiling, made, failed) =>
        {
            encoding = new StandInEncoding();
            pictures = made;
            return (encoding, null);
        };
        var video = new ScreenLiveVideo(new MadeUpScreens(screen), open, sink, _tenant, () => _device, clock, null, null, screenLock);
        h.Expect(video.Open(new HeldMembership(Guid.NewGuid()), 3840, 15, 2_000_000, _ => { }) is null && encoding is not null, "started");
        clock.Advance(TimeSpan.Zero);
        h.Expect(encoding!.Frames.Count == 1, "unlocked: its first turn encodes the screen");
        List<(bool Keyframe, byte[] Bytes)> encoded = Pictures();
        pictures!(encoded[0].Bytes, 0);
        h.Expect(sink.Frames.Count == 1, "and the encoder's picture is sent");

        screenLock.Locked = true;
        TimeSpan period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 15);
        for (int i = 0; i < 15; i++)
        {
            clock.Advance(period);
        }

        pictures(encoded[1].Bytes, 0);
        h.Expect(encoding.Frames.Count == 1 && sink.Frames.Count == 1, "locked for a second: no frame is encoded, and a picture the encoder still hands over is not sent");
        screenLock.Locked = false;
        clock.Advance(period);
        h.Expect(encoding.Frames.Count == 2 && encoding.Frames[^1].Keyframe, "unlocked: the next turn encodes a keyframe");
        video.Close();
    }

    // @ac(W50-S7-AC1) @ac(W50-S7-AC2) The exam camera (D168).
    private static void Camera(Harness h)
    {
        h.Section("during an exam no camera still is taken or sent while the screen is locked, and the camera stays open (W50-S7-AC1, D168)");

        var clock = new TestClock();
        var screenLock = new Switch();
        var sink = new RecordingSink();
        var membership = new HeldMembership(Guid.NewGuid());
        var face = new Face();
        NoticeSight sight = NoticeSight.Seen;
        using var camera = new ExamCamera(face, () => sight, () => membership, () => sink, _tenant, () => _device, clock, _ => { }, screenLock);
        var stops = new List<CameraStop>();
        camera.StoppedOnItsOwn += stops.Add;
        h.Expect(camera.Open() is null && clock.AdvanceTo(ExamCamera.FirstTurn) && sink.Frames.Count == 1, "the exam's camera on an unlocked screen: the first still goes");
        clock.Advance(ExamCamera.Turn * 4);
        h.Expect(sink.Frames.Count == 1, "a face that does not move sends nothing more");

        screenLock.Locked = true;
        face.Moving = true;
        int grabs = face.Grabs;
        clock.Advance(ExamCamera.Turn * 40);
        h.Expect(sink.Frames.Count == 1 && face.Grabs == grabs, "locked for forty seconds, the child moving in front of the camera and the thirty-second floor passed: no still is taken or sent");
        h.Expect(camera.IsOn && face.IsOpen && face.Closes == 0 && stops.Count == 0, "and the camera stays open: the child granted it for the exam, and nothing is asked again at the unlock");
        face.Moving = false;
        screenLock.Locked = false;
        clock.Advance(ExamCamera.Turn);
        h.Expect(sink.Frames.Count == 2, "unlocked: a still goes at the next turn");

        // @ac(W50-S7-AC2) The camera's change detector reset at the unlock, as the Mac's.
        h.Section("at the unlock the camera's next still goes at once, though the face has not moved and the change detector would hold it back, the notice having been unseen while it was locked, as at a lock screen (W50-S7-AC2, D168)");

        clock.Advance(ExamCamera.Turn * 3);
        h.Expect(sink.Frames.Count == 2, "a still face, nothing more");
        screenLock.Locked = true;
        sight = NoticeSight.Unseen;
        face.Moving = true;
        clock.Advance(ExamCamera.Turn * 5);
        h.Expect(sink.Frames.Count == 2, "locked for five seconds, the notice unseen as on a lock screen and the child moving: nothing");
        face.Moving = false;
        screenLock.Locked = false;
        sight = NoticeSight.Seen;
        clock.Advance(ExamCamera.Turn);
        h.Expect(sink.Frames.Count == 3, "unlocked well inside the floor, the face as it was before the lock: a fresh still at once");

        h.Section("a still taken as the screen locks is not sent, and the unlock sends a fresh one in its place (W50-S7-AC1, AC2, D168)");

        clock.Advance(ExamCamera.Turn * 3);
        face.Moving = true;
        face.LockDuringNextGrab = screenLock;
        clock.Advance(ExamCamera.Turn * 2);
        h.Expect(screenLock.Locked && sink.Frames.Count == 3, "the screen locks while a still is made, one the change detector would send: it is not sent");
        h.Expect(!sink.Frames.Any(frame => frame.Length == FrameEnvelope.HeaderBytes + Face.LockedSize), "that picture is nowhere in what was sent");
        face.Moving = false;
        screenLock.Locked = false;
        clock.Advance(ExamCamera.Turn);
        h.Expect(sink.Frames.Count == 4 && camera.IsOn && face.Closes == 0, "unlocked: a fresh still, and the camera open throughout");
    }

    // @ac(W50-S7-AC1) The beat, through the session the agent builds and a real connection.
    private static void Beats(Harness h)
    {
        h.Section("the beat says locked while the screen is, through the session and a real connection to a relay inside the test, in a room or not, as the Mac's beat says it (W50-S7-AC1)");
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-screen-lock-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            using var authority = new TestAuthority();
            LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
                ?? throw new InvalidOperationException("the test's configuration is refused");
            var store = new CredentialStore(Path.Combine(folder, "credential"));
            store.Save(where, _device, RandomNumberGenerator.GetBytes(32));
            var clock = new TestClock();
            using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: TestRelay.Acknowledge);
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, clock);
            var screenLock = new Switch();
            using var session = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => _one, sink, where.Tenant, () => connection.Device, TimeProvider.System, TimeSpan.FromHours(1), screenLock), _ => { });
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            h.Expect(Kind(relay.Next()) == "hello" && clock.WaitFor(TimeSpan.FromSeconds(300)), "greeted, the agent's hello sent");
            h.Expect(State(relay.Next()) == "active", "an unlocked screen beats active, the first beat going with the hello (W53-S1-AC1)");
            screenLock.Locked = true;
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(10)) && State(relay.Next()) == "locked", "a locked screen beats locked, with no capture to interrupt");
            screenLock.Locked = false;
            h.Expect(clock.AdvanceTo(TimeSpan.FromSeconds(20)) && State(relay.Next()) == "active", "and active again once it is unlocked");
            stop.Cancel();
            h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "the connection ends when the agent stops");

            // @ac(W53-S1-AC1) A connection made while the screen is locked says so in the beat that goes with its hello, so the relay goes on
            // holding what it would hold for a lock (W47's D172): the first beat ends the relay's hold only when the agent's own reading says
            // the screen is not locked, which is asked of Windows at that moment.
            var lockedClock = new TestClock();
            using var lockedRelay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: TestRelay.Acknowledge);
            var lockedConnection = new RelayConnection(where, store, "0.1.0", null, lockedRelay.Connect, lockedClock);
            var lockedScreen = new Switch { Locked = true };
            using var lockedSession = new AgentSession(lockedConnection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => _one, sink, where.Tenant, () => lockedConnection.Device, TimeProvider.System, TimeSpan.FromHours(1), lockedScreen), _ => { });
            using var lockedStop = new CancellationTokenSource();
            Task<RelayResult> lockedRunning = lockedConnection.RunAsync(lockedStop.Token);
            h.Expect(Kind(lockedRelay.Next()) == "hello" && State(lockedRelay.Next()) == "locked", "a connection made while the screen is locked: its first beat, with the hello, says locked");
            lockedScreen.Locked = false;
            h.Expect(lockedClock.WaitFor(TimeSpan.FromSeconds(10)) && lockedClock.AdvanceTo(TimeSpan.FromSeconds(10)) && State(lockedRelay.Next()) == "active", "and the beat after the unlock says active");
            lockedStop.Cancel();
            h.Expect(lockedRunning.Wait(TimeSpan.FromSeconds(10)), "that connection ends when the agent stops too");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#else
        h.Expect(true, "shown in the development build, which may trust the test's own authority (ADR-0076)");
#endif
    }

    // @ac(W50-S7-AC1) The agent's own wiring: one reader, given to everything that sends the screen or the camera.
    private static void Wiring(Harness h)
    {
        h.Section("the agent makes one reader and gives it to capture, live video and the exam camera, and the beat asks capture, which holds it (W50-S7-AC1)");

        string source = Path.Combine(Repository.Root(), "src");
        string program = File.ReadAllText(Path.Combine(source, "Toesig.Agent", "Program.cs"));
        List<string> makers = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadLines(file).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && line.Contains("new WindowsScreenLock(", StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(source, file).Replace('\\', '/'))];
        h.Expect(makers.SequenceEqual(["Toesig.Agent/Program.cs"]) && Occurrences(program, "new WindowsScreenLock(") == 1, "the reader of this computer is made once, in the agent's program (" + string.Join(", ", makers) + ")");
        h.Expect(Call(program, "new CaptureService(")?.Contains("screenLock", StringComparison.Ordinal) == true, "and given to capture");
        h.Expect(Call(program, "new ScreenLiveVideo(")?.Contains("screenLock", StringComparison.Ordinal) == true, "and to live video");
        h.Expect(Call(program, "WindowsExamMode.SessionCamera(")?.Contains("screenLock", StringComparison.Ordinal) == true, "and to the exam camera");
        h.Expect(!program.Contains("connection.Locked =", StringComparison.Ordinal), "and the program sets nothing else for the beat: the session gives it capture's answer, which holds the reader");
    }

    // The text of a call, from its start to its matching closing parenthesis, or null when it is not there.
    private static string? Call(string source, string start)
    {
        int at = source.IndexOf(start, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        int depth = 0;
        for (int i = at + start.Length - 1; i < source.Length; i++)
        {
            depth += source[i] switch
            {
                '(' => 1,
                ')' => -1,
                _ => 0,
            };
            if (depth == 0)
            {
                return source[at..(i + 1)];
            }
        }

        return null;
    }

    private static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static bool IsKeyframe(byte[] frame) => frame[6] == 1;

    // Ticks the capture service one at a time over <paramref name="by"/> (one tick when not given), each waiting for its timer before the
    // clock moves to it, as CaptureServiceTests step it.
    private static bool Step(TestClock clock, TimeSpan? by = null)
    {
        long ticks = Math.Max(1, (long)((by ?? _tick) / _tick));
        for (long i = 0; i < ticks; i++)
        {
            TimeSpan next = clock.Now + _tick;
            if (!clock.WaitFor(next))
            {
                return false;
            }

            clock.AdvanceTo(next);
        }

        return clock.WaitFor(clock.Now + _tick);
    }

    private static List<(bool Keyframe, byte[] Bytes)> Pictures() =>
        [.. File.ReadAllLines(Path.Combine(Repository.Root(), "tests", "Toesig.Agent.Tests", "Fixtures", "LiveVideo", "encoder-640x360.txt"))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => (line[0] == '1', Convert.FromHexString(line[2..])))];

#if TOESIG_DEVELOPMENT
    private static string? Kind(string? text) => Text(text, "type");

    private static string? State(string? text) => Text(text, "state");

    private static string? Text(string? text, string name)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(text ?? "null");
            return message.RootElement.ValueKind == JsonValueKind.Object && message.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
#endif

    /// <summary>The screen's lock as a test sets it; one that throws, to show a reader that fails is taken as locked.</summary>
    private sealed class Switch : IScreenLock
    {
        private volatile bool _locked;
        private volatile bool _throws;

        public bool Locked
        {
            get => _locked;
            set => _locked = value;
        }

        public bool Throws
        {
            get => _throws;
            set => _throws = value;
        }

        public bool IsLocked => _throws ? throw new InvalidOperationException("the session could not be asked") : _locked;
    }

    /// <summary>
    /// A display that is still, or that changes at every capture, and gives a picture at every capture whatever the lock: as Desktop
    /// Duplication would if a lock left it working. It can lock the screen in the middle of a capture.
    /// </summary>
    private sealed class StillSource : ICaptureSource
    {
        public const byte LockedLevel = 240;

        private int _captures;
        private int _changes;
        private volatile bool _changing;
        private volatile Switch? _lockDuringNextCapture;

        public int Captures => Volatile.Read(ref _captures);

        public bool Changing
        {
            get => _changing;
            set => _changing = value;
        }

        public Switch? LockDuringNextCapture
        {
            get => _lockDuringNextCapture;
            set => _lockDuringNextCapture = value;
        }

        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
        {
            _ = Interlocked.Increment(ref _captures);
            Switch? locker = Interlocked.Exchange(ref _lockDuringNextCapture, null);
            if (locker is not null)
            {
                // The lock lands while Windows answers: the picture is taken, far from the still screen's level, one that would be sent.
                locker.Locked = true;
                return new Surface(LockedLevel);
            }

            return new Surface(_changing ? (byte)(20 + (Interlocked.Increment(ref _changes) * 37 % 200)) : (byte)120);
        }

        public void Discard()
        {
        }

        private sealed class Surface(byte level) : ICaptureSurface
        {
            public bool Unchanged => false;

            public byte[] Greyscale(int width, int height) => Enumerable.Repeat(level, width * height).ToArray();

            public byte[] Jpeg(int maximumWidth, int quality) => [0xFF, 0xD8, 0xFF, 0xD9, level];

            public void Dispose()
            {
            }
        }
    }

    /// <summary>Where frames go, in order: the screen's, live video's and the camera's alike.</summary>
    private sealed class RecordingSink : IFrameSink
    {
        public ConcurrentQueue<byte[]> Frames { get; } = new();

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            Frames.Enqueue(frame);
            return Task.FromResult(true);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }

    /// <summary>
    /// The main display as live video takes it, as Desktop Duplication gives it: a frame when it changed and none when it did not; once live
    /// video's account of it is forgotten, a frame whatever changed. It can lock the screen in the middle of a take.
    /// </summary>
    private sealed class StandInScreen : ILiveVideoScreen
    {
        private bool _fresh = true;

        public bool Changing { get; set; }

        public int Takes { get; private set; }

        public int Restarts { get; private set; }

        public Switch? LockDuringNextTake { get; set; }

        public (int Width, int Height)? SizeFor(int maximumWidth) => (640, 360);

        public Nv12Frame? Take(int maximumWidth)
        {
            Takes++;
            if (LockDuringNextTake is { } locker)
            {
                LockDuringNextTake = null;
                locker.Locked = true;
            }

            bool give = _fresh || Changing;
            _fresh = false;
            return give ? new Nv12Frame(640, 360) : null;
        }

        public void Restart()
        {
            Restarts++;
            _fresh = true;
        }
    }

    private sealed class StandInEncoding : ILiveVideoEncoding
    {
        public List<(Nv12Frame Frame, long Time, bool Keyframe)> Frames { get; } = [];

        public void Encode(Nv12Frame frame, long time, bool keyframe) => Frames.Add((frame, time, keyframe));

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The exam's camera on a child's face. Still, every picture is the same size, so the change detector holds them back; moving, each
    /// differs from the last by more than its threshold, so each would be sent. It can lock the screen while a still is made.
    /// </summary>
    private sealed class Face : ICameraSource
    {
        public const int LockedSize = 9_000;

        private int _grabs;
        private volatile bool _open;
        private volatile bool _moving;
        private volatile Switch? _lockDuringNextGrab;

        public bool IsOpen => _open;

        public int Grabs => Volatile.Read(ref _grabs);

        public int Closes { get; private set; }

        public bool Moving
        {
            get => _moving;
            set => _moving = value;
        }

        public Switch? LockDuringNextGrab
        {
            get => _lockDuringNextGrab;
            set => _lockDuringNextGrab = value;
        }

        public string Name => "a stand-in camera";

        public string? Open()
        {
            _open = true;
            return null;
        }

        public byte[]? Grab(int maxWidth, int quality)
        {
            int count = Interlocked.Increment(ref _grabs);
            if (Interlocked.Exchange(ref _lockDuringNextGrab, null) is { } locker)
            {
                // The still is taken, and the screen locks as it is made: one the detector would send, and must not go.
                locker.Locked = true;
                return Jpeg(LockedSize);
            }

            return Jpeg(_moving ? 4_096 + ((count % 7) + 1) * 600 : 4_096);
        }

        public void Close()
        {
            if (_open)
            {
                Closes++;
            }

            _open = false;
        }

        private static byte[] Jpeg(int size)
        {
            byte[] bytes = new byte[size];
            bytes[0] = 0xFF;
            bytes[1] = 0xD8;
            bytes[2] = 0xFF;
            return bytes;
        }
    }
}
