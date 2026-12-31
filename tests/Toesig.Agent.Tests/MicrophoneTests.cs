using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Exam.Windows;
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
/// @ac(W57-S3-AC1) @ac(W57-S3-AC2) @ac(W57-S3-AC3) @ac(W57-S3-AC4) @ac(W35-S11-AC4) @ac(W35-S11-AC5) @ac(W60-S2-AC1) The exam's microphone on Windows: open
/// only while a teacher listens, behind a door of its own asked before the device is touched and again before a sample is kept; closed at
/// once by whatever ends the listening, also while it is still opening, and never said to be closed before Windows has let go; nothing heard
/// behind a lock or out of the notice's sight sent then or later; and a failure said once, in a fixed sentence. With a stand-in that refuses
/// what Windows refuses: no test opens a real microphone, since the boundary holds in tests too.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MicrophoneTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");

    public static void Run(Harness h)
    {
        Opening(h);
        Hearing(h);
        OutOfSight(h);
        Stopping(h);
        StillOpening(h);
        EveryOpening(h);
        Drained(h);
        SlowLine(h);
        Encoders(h);
        Errors(h);
        Doors(h);
        Controlled(h);
        ToldWhy(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-microphone-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Opening(Harness h)
    {
        h.Section("the microphone's own door: nothing opens unless every condition holds, asked before the device is touched and again once it has answered (W57-S3-AC1, D292)");

        foreach ((string what, Action<Situation> make, string why) in new (string, Action<Situation>, string)[]
        {
            ("the screen is locked", s => s.Lock.Locked = true, "the screen is locked, so the microphone is not opened"),
            ("the lock cannot be read", s => s.Lock.Throws = true, "the screen is locked, so the microphone is not opened"),
            ("the notice is drawn and cannot be seen", s => s.Sight = NoticeSight.Unseen, "the exam notice cannot be seen, so the microphone is not opened"),
            ("the notice is gone, or does not say a teacher can listen", s => s.Sight = NoticeSight.Gone, "the exam notice cannot be seen, so the microphone is not opened"),
            ("the notice cannot be asked", s => s.SightThrows = true, "the exam notice cannot be seen, so the microphone is not opened"),
            ("no membership is held", s => s.Membership = null, "this computer holds no membership for it, so the microphone is not open"),
            ("the membership has been released", s => s.Membership!.Release(), "this computer holds no membership for it, so the microphone is not open"),
            ("the computer is not enrolled", s => s.Device = null, "this computer is not enrolled, so the microphone was not opened"),
            ("Windows' switch for desktop apps is off", s => s.Privacy = PrivacyState.BlockedForDesktopApps, "Windows' privacy settings refuse the microphone to this agent"),
            ("an administrator's policy refuses it", s => s.Privacy = PrivacyState.BlockedByPolicy, "Windows' privacy settings refuse the microphone to this agent"),
        })
        {
            var before = new Situation();
            make(before);
            using ExamMicrophone shut = before.Make();
            string? refused = shut.Refuses();
            string? opened = shut.Begin().Wait();
            h.Expect(refused == why && opened == why && before.Source.Opens == 0 && Off(shut), $"{what}: it says so, and the device is never touched: {opened}");

            // The same, come about while the driver was taking its time.
            var during = new Situation { Source = new StandInMicrophones { HoldOpen = new ManualResetEventSlim() } };
            using ExamMicrophone late = during.Make();
            IMicrophoneOpening opening = late.Begin();
            bool held = during.Source.Opening.Wait(TimeSpan.FromSeconds(5));
            make(during);
            during.Source.HoldOpen.Set();
            string? afterwards = opening.Wait();
            h.Expect(held && afterwards == why && Off(late) && during.Source.Open == 0 && during.Sink.Count == 0 && during.Source.Misuse.Count == 0, $"{what} while the device was opening: let go again, nothing kept or sent: {afterwards}");
        }

        var swapped = new Situation { Source = new StandInMicrophones { HoldOpen = new ManualResetEventSlim() } };
        using ExamMicrophone moved = swapped.Make();
        IMicrophoneOpening between = moved.Begin();
        _ = swapped.Source.Opening.Wait(TimeSpan.FromSeconds(5));
        swapped.Membership = new HeldMembership(Guid.NewGuid());
        swapped.Source.HoldOpen.Set();
        h.Expect(between.Wait() == MicrophoneCopy.NotHeld && Off(moved) && swapped.Sink.Count == 0, "another membership held by the time the device answered: let go, never opened under the new one");

        var all = new Situation();
        using ExamMicrophone microphone = all.Make();
        h.Expect(!microphone.IsOn && microphone.Refuses() is null && !microphone.IsOn && all.Source.Opens == 0, "with every condition met it would open, and asking opens nothing");
        IMicrophoneOpening first = microphone.Begin();
        h.Expect(microphone.IsOn, "asked for, it counts as on at once, before the driver has answered");
        h.Expect(first.Wait() is null && microphone.IsOn && all.Source.Open == 1, "and it opens");
        h.Expect(ReferenceEquals(microphone.Begin(), first) && all.Source.Opens == 1, "asked for again while it is open, it is the same opening: the device is not opened twice");
        microphone.Close();
        h.Expect(!microphone.IsOn && all.Source.Open == 0 && all.Source.Misuse.Count == 0, "closed, Windows has let it go");
        microphone.Close();
        // Said once it has been let go, so a moment after the close returns.
        _ = Eventually.Reaches(() => all.Said.Count(line => line == "the exam microphone closed"), 1);
        h.Expect(!microphone.IsOn && all.Said.Count(line => line == "the exam microphone closed") == 1, "closing it again is harmless and not said again");
        IMicrophoneOpening second = microphone.Begin();
        h.Expect(second.Wait() is null && !ReferenceEquals(second, first) && all.Source.Opens == 2, "and it opens again");
    }

    private static void Hearing(Harness h)
    {
        h.Section("what is heard goes as sound under the membership it opened under, four chunks a second and nothing else (W57-S3-AC1, W57-S2-AC1)");

        var situation = new Situation();
        using ExamMicrophone microphone = situation.Make();
        _ = microphone.Begin().Wait();
        h.Equal(situation.Sink.Count, 0, "opened, nothing has gone yet");
        situation.Source.Sound = 7;
        situation.Next(microphone);
        h.Equal(situation.Sink.Count, 1, "a quarter of a second later, one chunk goes");
        byte[] frame = situation.Sink.At(0);
        h.Expect(frame[73] == 2 && frame[7] == 0 && frame[6] == 1 && frame[72] == 0, "as sound: its own stream, display 0, whole in itself, no change score");
        h.Expect(new Guid(frame.AsSpan(52, 16), bigEndian: true) == situation.Membership!.Id && new Guid(frame.AsSpan(20, 16), bigEndian: true) == _tenant && new Guid(frame.AsSpan(36, 16), bigEndian: true) == _device, "under the membership, the school's tenant and this computer");
        h.Expect(BinaryPrimitives.ReadInt64BigEndian(frame.AsSpan(12)) == situation.Clock.GetUtcNow().ToUnixTimeMilliseconds(), "stamped with the time it was heard");
        h.Expect(SoundFrames.Count(frame.AsSpan(76), out _) == 11 && Heard(frame).SequenceEqual([(byte)7]), "whole frames of what was heard, eleven in a quarter of a second");
        situation.Next(microphone, 3);
        h.Expect(situation.Sink.Count == 4 && Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadUInt32BigEndian(situation.Sink.At(i).AsSpan(8))).SequenceEqual([1u, 2u, 3u, 4u]), "numbered in order");
        situation.Source.Sound = 0;
        situation.Next(microphone, 30);
        h.Expect(microphone.IsOn && situation.Sink.Count == 34, "a silent room gives sound too, seven seconds of it here, and is never taken for a microphone that failed");
        microphone.Close();
        int sent = situation.Sink.Count;
        Thread.Sleep(50);
        h.Expect(situation.Sink.Count == sent && situation.Source.Misuse.Count == 0, "closed, nothing more goes");

        // The teacher's stop arriving while a quarter of a second is being read: that sound is in hand, and is still not sent.
        var between = new Situation();
        using ExamMicrophone stopping = between.Make();
        _ = stopping.Begin().Wait();
        between.Next(stopping);
        between.Source.WhileRead = stopping.AskToStop;
        between.Next(stopping);
        h.Expect(Off(stopping) && between.Sink.Count == 1 && between.Source.Misuse.Count == 0, "asked to stop while the sound is being read: what was read is not sent");
        _ = Eventually.Reaches(() => situation.Said.Count, 2);
        h.Expect(situation.Said.SequenceEqual(["the exam microphone opened", "the exam microphone closed"]), "and the log says that it opened and that it closed, and names no device");
    }

    private static void OutOfSight(Harness h)
    {
        h.Section("nothing heard while the screen is locked or the notice is out of sight is sent, then or later, and the room is heard again by itself afterwards (W57-S3-AC3, W46-S3, D168)");

        foreach ((string what, Action<Situation, bool> hide) in new (string, Action<Situation, bool>)[]
        {
            ("the screen locked", (s, on) => s.Lock.Locked = on),
            ("the notice out of sight", (s, on) => s.Sight = on ? NoticeSight.Unseen : NoticeSight.Seen),
        })
        {
            var situation = new Situation();
            using ExamMicrophone microphone = situation.Make();
            _ = microphone.Begin().Wait();
            situation.Source.Sound = 1;
            situation.Next(microphone, 2);
            hide(situation, true);
            situation.Source.Sound = 2;
            situation.Next(microphone, 8);
            bool quiet = situation.Sink.Count == 2 && microphone.IsOn && situation.Source.Open == 1;
            hide(situation, false);
            situation.Source.Sound = 3;
            situation.Next(microphone);
            bool stillQuiet = situation.Sink.Count == 2;
            situation.Source.Sound = 4;
            situation.Next(microphone, 2);
            byte[][] sent = [.. Enumerable.Range(0, situation.Sink.Count).Select(situation.Sink.At)];
            h.Expect(quiet, $"{what} for two seconds: nothing goes, and the microphone stays open, as the child allowed it for the exam");
            h.Expect(stillQuiet, "in sight again, the first quarter of a second is thrown away too, since part of it was heard before that look");
            h.Expect(sent.Length == 4 && sent.SelectMany(Heard).Distinct().Order().SequenceEqual([(byte)1, (byte)4]), "and from the next on the teacher hears the room again, with nobody pressing anything and nothing heard meanwhile coming out");
        }

        // What waits on a slow line when the screen locks is thrown away with the rest: it would otherwise come out behind the lock.
        var slow = new Situation();
        slow.Sink.Hold = true;
        using ExamMicrophone waiting = slow.Make();
        _ = waiting.Begin().Wait();
        slow.Source.Sound = 1;
        slow.Next(waiting, ExamMicrophone.MostSending);
        slow.Source.Sound = 5;
        slow.Next(waiting, 3);
        slow.Lock.Locked = true;
        slow.Next(waiting);
        slow.Lock.Locked = false;
        slow.Sink.LetGo();
        slow.Source.Sound = 6;
        slow.Next(waiting, 3);
        h.Expect(Enumerable.Range(0, slow.Sink.Count).SelectMany(i => Heard(slow.Sink.At(i))).Distinct().Order().SequenceEqual([(byte)1, (byte)6]), "sound still waiting on a slow line when the screen locks is never sent");
    }

    private static void Stopping(Harness h)
    {
        h.Section("it stops by itself, lets the device go and says why, once (W57-S3-AC4, D292)");

        foreach ((string what, Action<Situation> make, int turns, string why) in new (string, Action<Situation>, int, string)[]
        {
            ("the notice was taken away, or no longer says a teacher can listen", s => s.Sight = NoticeSight.Gone, 1, "the exam notice was taken off the screen, so the microphone was closed"),
            ("the notice cannot be asked", s => s.SightThrows = true, 1, "the exam notice was taken off the screen, so the microphone was closed"),
            ("the membership was released", s => s.Membership!.Release(), 1, "this computer holds no membership for it, so the microphone is not open"),
            ("another membership is held", s => s.Membership = new HeldMembership(Guid.NewGuid()), 1, "this computer holds no membership for it, so the microphone is not open"),
            ("Windows' own switch was turned off", s => s.Privacy = PrivacyState.BlockedForApps, 3, "Windows' privacy settings refuse the microphone to this agent"),
            ("it was unplugged", s => s.Source.ReadFails = unchecked((int)0x88890004), 1, "the microphone was unplugged or switched off in Windows"),
            ("it gives nothing at all for five seconds", s => s.Source.Samples = 0, 20, "the microphone stopped giving sound"),
            ("a driver failed as nobody foresaw", s => s.Source.ReadThrows = new ArgumentException("a driver's own words, with Somebody's headset in them"), 1, "the microphone failed (ArgumentException)"),
        })
        {
            var situation = new Situation();
            using ExamMicrophone microphone = situation.Make();
            var told = new Told<(IMicrophoneOpening Opening, string Why)>();
            bool letGoFirst = false;
            microphone.StoppedOnItsOwn += (opening, reason) =>
            {
                letGoFirst = !microphone.IsOn && situation.Source.Open == 0 && situation.Made.TrueForAll(encoder => encoder.Disposed);
                told.Add((opening, reason));
            };
            IMicrophoneOpening opened = microphone.Begin();
            _ = opened.Wait();
            situation.Next(microphone);
            make(situation);
            int took = 0;
            while (microphone.IsOn && took < 40)
            {
                situation.Next(microphone);
                took++;
            }

            bool toldOnce = Eventually.Reaches(() => told.Count, 1);
            h.Expect(took == turns && toldOnce && told.Count == 1 && told[0].Why == why && ReferenceEquals(told[0].Opening, opened) && letGoFirst, $"{what}: stopped after {took} quarters of a second, let go first and then said: {(told.Count == 0 ? "nothing" : told[0].Why)}");
            h.Expect(situation.Sink.Count == (turns == 3 ? 3 : 1) && situation.Source.Misuse.Count == 0 && situation.Said.Contains("the exam microphone stopped itself: " + why), "nothing of it was sent after that, and the log says why, in the same words");
            h.Expect(!situation.Said.Exists(line => line.Contains("Somebody", StringComparison.Ordinal)), "and never a driver's own words, which can name a person's headset");
        }

        var again = new Situation();
        using ExamMicrophone replugged = again.Make();
        _ = replugged.Begin().Wait();
        again.Source.ReadFails = unchecked((int)0x88890004);
        again.Next(replugged);
        again.Source.ReadFails = null;
        h.Expect(Off(replugged) && replugged.Begin().Wait() is null && again.Source.Open == 1, "once it is back, listening works again");

        // A driver that fails as it is being stopped has not stopped by itself: the teacher who stopped it is not told that it failed.
        var both = new Situation();
        using ExamMicrophone stopped = both.Make();
        var untold = new Told<string>();
        stopped.StoppedOnItsOwn += (_, reason) => untold.Add(reason);
        _ = stopped.Begin().Wait();
        both.Source.WhileRead = () =>
        {
            stopped.AskToStop();
            throw new MicrophoneFailedException(MicrophoneCopy.For(unchecked((int)0x88890004)));
        };
        both.Next(stopped);

        // Waited for in the log, which has its word before anybody is told: off alone comes earlier than either.
        h.Expect(Off(stopped) && Eventually.Reaches(() => both.Said.Contains("the exam microphone closed") ? 1 : 0, 1) && untold.Count == 0 && both.Sink.Count == 0 && !both.Said.Exists(line => line.StartsWith("the exam microphone stopped itself", StringComparison.Ordinal)), "a driver that fails while it is being stopped: stopped, and never said to have stopped by itself");

        // One that gives nothing for four seconds and then a packet has not failed: the five seconds begin again.
        var pausing = new Situation();
        using ExamMicrophone paused = pausing.Make();
        _ = paused.Begin().Wait();
        pausing.Source.Samples = 0;
        pausing.Next(paused, 16);
        pausing.Source.Samples = 480;
        pausing.Next(paused);
        pausing.Source.Samples = 0;
        pausing.Next(paused, 16);
        h.Expect(paused.IsOn, "one that gives nothing for four seconds, then something, then nothing for four more has not failed");

        var noisy = new Situation();
        using ExamMicrophone telling = noisy.Make();
        telling.StoppedOnItsOwn += (_, _) => throw new InvalidOperationException("the one told failed");
        _ = telling.Begin().Wait();
        noisy.Sight = NoticeSight.Gone;
        noisy.Next(telling);
        h.Expect(Off(telling) && Eventually.Reaches(() => noisy.Said.Count(line => line.StartsWith("telling the exam that the microphone stopped failed", StringComparison.Ordinal)), 1), "a listener that throws when told never ends the agent, and the microphone is still let go");
    }

    private static void StillOpening(Harness h)
    {
        h.Section("a stop while the device is still opening waits for nothing, and a driver that answers after it, or never, opens nothing (W57-S3-AC2)");

        var situation = new Situation { Source = new StandInMicrophones { HoldOpen = new ManualResetEventSlim() } };
        using ExamMicrophone microphone = situation.Make(patience: TimeSpan.FromSeconds(30));
        IMicrophoneOpening opening = microphone.Begin();
        _ = situation.Source.Opening.Wait(TimeSpan.FromSeconds(5));
        Task<string?> waiting = Task.Run(opening.Wait);
        var clock = Stopwatch.StartNew();
        microphone.AskToStop();
        bool atOnce = clock.Elapsed < TimeSpan.FromSeconds(1);
        h.Expect(atOnce && waiting.Wait(TimeSpan.FromSeconds(5)) && waiting.Result == "the listening span had already been stopped", "asked to stop while the driver takes its time: nobody waits for it, and whoever waited for the opening is told at once");
        h.Expect(microphone.IsOn, "it still counts as on, since Windows has not let go");
        situation.Source.HoldOpen.Set();
        h.Expect(Off(microphone) && situation.Source.Open == 0 && situation.Sink.Count == 0 && situation.Source.Misuse.Count == 0, "the driver answers afterwards: let go at once, and nothing was sent");

        var never = new Situation { Source = new StandInMicrophones { HoldOpen = new ManualResetEventSlim() } };
        using ExamMicrophone stuck = never.Make(patience: TimeSpan.FromMilliseconds(200), letGo: TimeSpan.FromMilliseconds(200));
        var stops = new Told<string>();
        stuck.StoppedOnItsOwn += (_, why) => stops.Add(why);
        h.Expect(stuck.Begin().Wait() == "the microphone did not open in time", "a driver that never answers: the opening is given up on, and said");
        clock.Restart();
        stuck.Close();
        h.Expect(stuck.IsOn && clock.Elapsed < TimeSpan.FromSeconds(2) && never.Said.Contains("the exam microphone has not been let go yet, so it still counts as on"), "a close waits a little, never for ever, and it still counts as on, so an exam's end and a release stay owed");
        h.Expect(stuck.Begin().Wait() == "the microphone did not open in time" && never.Source.Opens == 1, "another press while that driver holds it: said the same way, and the device is not asked twice");
        never.Source.HoldOpen.Set();
        h.Expect(Off(stuck) && never.Source.Open == 0 && never.Sink.Count == 0 && stops.Count == 0 && never.Source.Misuse.Count == 0, "the driver answers in the end: let go, nothing sent, and never said to have stopped by itself");
        h.Expect(stuck.Begin().Wait() is null && never.Source.Open == 1, "and the next press opens it");

        var tight = new Situation();
        using ExamMicrophone next = tight.Make();
        _ = next.Begin().Wait();
        tight.Source.HoldClose = new ManualResetEventSlim();
        next.AskToStop();
        IMicrophoneOpening after = next.Begin();
        Task<string?> answered = Task.Run(after.Wait);
        bool held = !answered.Wait(TimeSpan.FromMilliseconds(200)) && tight.Source.Opens == 1;
        tight.Source.HoldClose.Set();
        h.Expect(held && answered.Wait(TimeSpan.FromSeconds(5)) && answered.Result is null && tight.Source.Opens == 2 && tight.Source.Misuse.Count == 0, "stopped and started again at once: the new opening waits until Windows has let the last one go, and never beside it");
    }

    // A stop reaches every opening: the one a driver has not let go of, and the one that waits for it. And one that stopped by itself is over
    // from that moment, though a slow driver keeps it: a teacher who presses Listen meanwhile is given an opening of their own.
    private static void EveryOpening(Harness h)
    {
        var failing = new Situation();
        using ExamMicrophone slow = failing.Make();
        var stopped = new Told<IMicrophoneOpening>();
        slow.StoppedOnItsOwn += (which, _) => stopped.Add(which);
        IMicrophoneOpening unplugged = slow.Begin();
        _ = unplugged.Wait();
        failing.Source.HoldClose = new ManualResetEventSlim();
        failing.Source.ReadFails = unchecked((int)0x88890004);
        Task turn = Task.Run(() => failing.Next(slow));
        bool closing = failing.Source.Closing.Wait(TimeSpan.FromSeconds(5));
        failing.Source.ReadFails = null;
        IMicrophoneOpening pressed = slow.Begin();
        Task<string?> heard = Task.Run(pressed.Wait);
        bool waits = !ReferenceEquals(pressed, unplugged) && !heard.Wait(TimeSpan.FromMilliseconds(200)) && failing.Source.Opens == 1;
        failing.Source.HoldClose.Set();
        string? answered = heard.Wait(TimeSpan.FromSeconds(5)) ? heard.Result : "no answer";
        bool first = Eventually.Reaches(() => stopped.Count, 1) && ReferenceEquals(stopped[0], unplugged);
        h.Expect(closing && waits && answered is null && failing.Source.Opens == 2 && slow.IsOn && first && failing.Source.Misuse.Count == 0, $"unplugged, and Listen pressed again while the driver still lets go: a new opening, which waits its turn, and only the first is said to have stopped (letting go {closing}, waited {waits}, then {answered ?? "opened"}, opened {failing.Source.Opens} times, on {slow.IsOn}, the first said {first}, {failing.Source.Misuse.Count} misuses; {string.Join(" / ", failing.Said)})");
        _ = turn.Wait(TimeSpan.FromSeconds(10));

        var situation = new Situation();
        using ExamMicrophone microphone = situation.Make(letGo: TimeSpan.FromMilliseconds(200));
        _ = microphone.Begin().Wait();
        situation.Source.HoldClose = new ManualResetEventSlim();
        microphone.AskToStop();
        Task<string?> second = Task.Run(microphone.Begin().Wait);
        microphone.AskToStop();
        bool told = second.Wait(TimeSpan.FromSeconds(5)) && second.Result == "the listening span had already been stopped";
        situation.Source.HoldClose.Set();
        h.Expect(told && Off(microphone) && situation.Source.Opens == 1 && situation.Sink.Count == 0 && situation.Source.Misuse.Count == 0, "stopped, started and stopped again while a driver lets go: the second never opens, though the stop came while it was still waiting its turn");
    }

    // Windows' own packets, as the real microphone takes them, from a stand-in for its interface: a table of functions, two of them used.
    private static unsafe void Drained(Harness h)
    {
        h.Section("Windows' packets: every one given back before the next is taken, silence where Windows marks it, and never more than a second at a time however many there are (W57-S3-AC2)");

        void** table = stackalloc void*[6];
        table[3] = (delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)&Packets.Take;
        table[4] = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)&Packets.GiveBack;
        void*** made = stackalloc void**[1];
        *made = table;
        var capture = (IntPtr)made;
        short[] silence = [];
        var heard = new List<short>();

        Packets.Set(waiting: 3);
        int taken = WasapiMicrophone.Drain(capture, ref silence, samples => heard.AddRange(samples));
        h.Expect(taken == 3 && heard.Count == 3 * Packets.Frames && heard.TrueForAll(sample => sample == Packets.Loud) && Packets.Given == 3 && Packets.Wrong == 0, "three packets waiting: three taken, whole, each given back before the next");
        h.Expect(WasapiMicrophone.Drain(capture, ref silence, _ => heard.Clear()) == 0 && heard.Count > 0, "none waiting: nothing is taken and nothing is heard");

        heard.Clear();
        Packets.Set(waiting: 1, flags: 2);
        h.Expect(WasapiMicrophone.Drain(capture, ref silence, samples => heard.AddRange(samples)) == 1 && heard.Count == Packets.Frames && heard.TrueForAll(sample => sample == 0), "one that Windows marks silent is silence, whatever its memory holds");

        heard.Clear();
        Packets.Set(waiting: int.MaxValue);
        taken = WasapiMicrophone.Drain(capture, ref silence, samples => heard.AddRange(samples));
        h.Expect(taken == SoundFrames.SampleRate / Packets.Frames && heard.Count == SoundFrames.SampleRate && Packets.Given == taken, "a driver that always has another: a second of it, and back to where a stop is seen");

        Packets.Set(waiting: 1);
        bool threw = false;
        try
        {
            _ = WasapiMicrophone.Drain(capture, ref silence, _ => throw new InvalidOperationException("planted"));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        h.Expect(threw && Packets.Given == 1, "a packet is given back though whoever took it failed");
        foreach ((string what, int take, int back) in new (string, int, int)[] { ("taken", unchecked((int)0x88890004), 0), ("given back", 0, unchecked((int)0x88890004)) })
        {
            Packets.Set(waiting: 1, take: take, back: back);
            string? said = null;
            try
            {
                _ = WasapiMicrophone.Drain(capture, ref silence, _ => { });
            }
            catch (MicrophoneFailedException failure)
            {
                said = failure.Message;
            }

            h.Expect(said == "the microphone was unplugged or switched off in Windows", $"unplugged as a packet is {what}: said as that");
        }
    }

    // What the stand-in's interface has to give, and what was done with it.
    private static unsafe class Packets
    {
        public const int Frames = 480;

        public const short Loud = 1_234;

        private static readonly short[] _memory = [.. Enumerable.Repeat(Loud, Frames)];
        private static readonly GCHandle _pinned = GCHandle.Alloc(_memory, GCHandleType.Pinned);
        private static int _waiting, _take, _back;
        private static uint _flags;
        private static bool _out;

        public static int Given { get; private set; }

        /// <summary>One taken before the last was given back, or given back as another length than it was.</summary>
        public static int Wrong { get; private set; }

        public static void Set(int waiting, uint flags = 0, int take = 0, int back = 0) => (_waiting, _flags, _take, _back, _out, Given, Wrong) = (waiting, flags, take, back, false, 0, 0);

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        public static int Take(IntPtr self, byte** data, uint* frames, uint* flags, ulong* position, ulong* at)
        {
            Wrong += _out ? 1 : 0;
            if (_take < 0)
            {
                return _take;
            }

            if (_waiting == 0)
            {
                *frames = 0;
                return 0x08890001;
            }

            _waiting--;
            _out = true;
            *data = (byte*)_pinned.AddrOfPinnedObject();
            *frames = Frames;
            *flags = _flags;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        public static int GiveBack(IntPtr self, uint frames)
        {
            Wrong += _out && frames == Frames ? 0 : 1;
            _out = false;
            Given++;
            return _back;
        }
    }

    private static void SlowLine(Harness h)
    {
        h.Section("on a slow line at most four chunks are being written, and what waits is bounded, whole and the newest (W57-S2-AC1, W42-S4)");

        var situation = new Situation();
        situation.Sink.Hold = true;
        using ExamMicrophone microphone = situation.Make();
        _ = microphone.Begin().Wait();
        for (int i = 1; i <= 60; i++)
        {
            situation.Source.Sound = (short)i;
            situation.Next(microphone);
        }

        h.Equal(situation.Sink.Count, ExamMicrophone.MostSending, "fifteen seconds with nothing getting through: four chunks were handed to the connection and no more");
        situation.Sink.LetGo();
        situation.Source.Sound = 61;
        situation.Next(microphone);
        byte[] waited = situation.Sink.At(ExamMicrophone.MostSending);
        byte[] heard = [.. Heard(waited)];
        int frames = SoundFrames.Count(waited.AsSpan(76), out string? problem);
        h.Expect(problem is null && frames > 0 && waited.Length - 76 <= SoundBacklog.MostBytes && waited.Length - 76 > SoundBacklog.MostBytes - 600, $"once the line is free, what waited goes as one chunk of whole frames, four seconds of it at the most ({waited.Length - 76} bytes)");
        h.Expect(heard.Contains((byte)61) && !heard.Contains((byte)20) && heard.Order().SequenceEqual(heard), "the newest, in order, the oldest thrown away");
        situation.Next(microphone);
        h.Expect(situation.Sink.Count == ExamMicrophone.MostSending + 2, "and it goes on as before");

        var failing = new Situation();
        failing.Sink.Refuses = true;
        using ExamMicrophone unheard = failing.Make();
        _ = unheard.Begin().Wait();
        failing.Next(unheard, 10);
        h.Expect(unheard.IsOn && failing.Said.Count(line => line == "some of the exam's sound could not be sent") == 1, "chunks that cannot be sent are dropped, and that is said once and not at every one");
    }

    private static void Encoders(Harness h)
    {
        h.Section("an opening has an encoder of its own; one that is missing or makes what does not read is said, and nothing is sent (W57-S2-AC1)");

        var none = new Situation { NoEncoder = "this Windows has no AAC encoder" };
        using ExamMicrophone silent = none.Make();
        h.Expect(silent.Begin().Wait() == "this Windows cannot make the sound (it has no AAC encoder)" && none.Source.Opens == 0 && Off(silent), "with no encoder the microphone is not opened, and the reason is the computer's");

        var junk = new Situation();
        using ExamMicrophone wrong = junk.Make();
        var told = new Told<string>();
        wrong.StoppedOnItsOwn += (_, why) => told.Add(why);
        _ = wrong.Begin().Wait();
        junk.Next(wrong);
        junk.Made[0].Junk = SoundEncodingTests.Frame(200, channels: 2);
        junk.Next(wrong);
        h.Expect(Off(wrong) && Eventually.Reaches(() => told.Count, 1) && told[0] == "this Windows made sound that cannot be read" && junk.Sink.Count == 1, "frames that do not read as the relay reads them are never sent: the listening is said to have failed");
        _ = wrong.Begin().Wait();
        h.Expect(junk.Made.Count == 2 && !ReferenceEquals(junk.Made[0], junk.Made[1]), "and the next opening has a new encoder");
    }

    private static void Errors(Harness h)
    {
        h.Section("each of Windows' answers is said in a fixed sentence, whether it comes as the device opens or later (W57-S3-AC4, D296)");

        foreach ((uint result, string why) in new (uint, string)[]
        {
            (0x80070490, "this computer has no microphone now"),
            (0x80070005, "Windows' privacy settings refuse the microphone to this agent"),
            (0x8889000A, "another program is using the microphone and will not share it"),
            (0x8889000E, "another program is using the microphone and will not share it"),
            (0x88890010, "Windows' sound service is not running"),
            (0x88890004, "the microphone was unplugged or switched off in Windows"),
            (0x88890026, "the microphone was unplugged or switched off in Windows"),
            (0x88890008, "the microphone failed (0x88890008)"),
        })
        {
            var situation = new Situation();
            situation.Source.OpenFails = unchecked((int)result);
            using ExamMicrophone microphone = situation.Make();
            var told = new Told<string>();
            microphone.StoppedOnItsOwn += (_, reason) => told.Add(reason);
            string? said = microphone.Begin().Wait();
            byte[] message = ExamWire.ListenFailed(_tenant, _device, Guid.NewGuid(), "span-1", said ?? "");
            h.Expect(said == why && Off(microphone) && situation.Source.Misuse.Count == 0 && told.Count == 0, $"0x{result:X8} as it opens: {said}");
            h.Expect(ExamWire.Problem(message, "ListenFailed") is null, "in a message that meets the schema copy");
        }

        string[] all = [.. typeof(MicrophoneCopy).GetFields().Select(field => (string)field.GetRawConstantValue()!), MicrophoneCopy.For(0), MicrophoneCopy.Failed("InvalidOperationException"), MicrophoneCopy.NotListed("0x80070005")];
        h.Expect(all.Length > 15 && all.All(sentence => sentence.Length is > 0 and <= 200 && sentence.All(char.IsAscii)), $"every sentence there is ({all.Length}) fits the protocol's 200 characters");
    }

    private static void Doors(Harness h)
    {
        h.Section("the microphone has one door: only the exam microphone opens a source, after its gate, and only the agent's exam mode makes the real one (W57-S3-AC1, W9-S4-AC3)");

        string source = Path.Combine(Repository.Root(), "src");
        List<(string File, string Line)> lines = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file).Select(line => (File: Path.GetRelativePath(source, file).Replace('\\', '/'), Line: line.Trim())))
            .Where(found => !found.Line.StartsWith("//", StringComparison.Ordinal))];
        string[] Files(string text) => [.. lines.Where(found => found.Line.Contains(text, StringComparison.Ordinal)).Select(found => found.File).Distinct()];
        h.Expect(Files("new WasapiMicrophone(").SequenceEqual(["Toesig.Agent.Core/Exam/Windows/ThisComputersMicrophone.cs"]), "the real microphone is made in one place (" + string.Join(", ", Files("new WasapiMicrophone(")) + ")");
        h.Expect(Files("ThisComputersMicrophone.Make").SequenceEqual(["Toesig.Agent/Program.cs"]), "and given in one place, the agent's exam mode (" + string.Join(", ", Files("ThisComputersMicrophone.Make")) + ")");
        h.Expect(Files("new ExamMicrophone(").SequenceEqual(["Toesig.Agent.Surfaces/WindowsExamMode.cs"]), "to the exam microphone, made in one place (" + string.Join(", ", Files("new ExamMicrophone(")) + ")");
        h.Expect(Files("microphone._source()").SequenceEqual(["Toesig.Agent.Core/Exam/ExamMicrophone.cs"]) && Files("_source()").Length == 1, "whose own opening is the one place a source is made and opened, after its door");
        h.Expect(Files("microphone.Begin()").SequenceEqual(["Toesig.Agent.Core/Exam/ExamController.cs"]), "and which only the exam's controller asks to open, for a listening span (" + string.Join(", ", Files("microphone.Begin()")) + ")");
    }

    private static void Controlled(Harness h)
    {
        h.Section("the controller and the microphone together: whatever ends a listening closes it at once, while it is open and while it is still opening, and an end and a release are confirmed only once Windows has let go (W57-S3-AC2, CLAUDE.md section 7)");

        Guid other = Guid.NewGuid();
        foreach ((string what, Action<ExamController, Guid> end) in new (string, Action<ExamController, Guid>)[]
        {
            ("the teacher's stop", (exam, _) => exam.StopListening("span-1")),
            ("a stop that names another span", (exam, _) => exam.StopListening("span-9")),
            ("the exam's end arriving", (exam, session) => exam.EndArrived(session)),
            ("another exam's start arriving", (exam, _) => exam.NextExamArrived(other)),
            ("a lost connection", (exam, _) => exam.ConnectionLost()),
        })
        {
            foreach (bool opening in new[] { false, true })
            {
                using var exam = new Exam(opening);
                Task<string?> listening = Task.Run(() => exam.Controller.Listen(exam.Session, "span-1", exam.Controller.Connection));
                bool began = opening ? exam.Situation.Source.Opening.Wait(TimeSpan.FromSeconds(5)) : listening.Wait(TimeSpan.FromSeconds(5)) && listening.Result is null && exam.Situation.Source.Open == 1;
                var clock = Stopwatch.StartNew();
                end(exam.Controller, exam.Session);
                bool atOnce = clock.Elapsed < TimeSpan.FromSeconds(1);
                exam.Situation.Source.HoldOpen?.Set();
                bool answered = listening.Wait(TimeSpan.FromSeconds(5)) && (!opening || listening.Result == MicrophoneCopy.Stopped);
                h.Expect(began && atOnce && answered && Off(exam.Microphone) && exam.Situation.Source.Open == 0 && exam.Situation.Sink.Count == 0 && exam.Failures.Count == 0 && exam.Situation.Source.Misuse.Count == 0, $"{what}, {(opening ? "while the device is still opening" : "while it is open")}: closed at once, with nothing said to have failed by itself");
            }
        }

        foreach (bool opening in new[] { false, true })
        {
            using var exam = new Exam(opening);
            Task<string?> listening = Task.Run(() => exam.Controller.Listen(exam.Session, "span-1"));
            _ = opening ? exam.Situation.Source.Opening.Wait(TimeSpan.FromSeconds(5)) : listening.Wait(TimeSpan.FromSeconds(5));
            if (!opening)
            {
                exam.Situation.Source.HoldClose = new ManualResetEventSlim();
            }

            // A driver that has not answered, or does not let go.
            string how = opening ? "a driver that has not answered yet" : "a driver that does not let go";
            EffectOutcome early = exam.Controller.End(exam.Session, [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear]);
            h.Expect(early.Failed.Select(failed => failed.Effect).SequenceEqual([ExamController.MicStop, ExamController.CameraIndicatorClear]) && exam.Notice.IsShowing && exam.Controller.Active == exam.Session, $"{how}: the exam's end says the microphone did not stop, its notice stays on the screen and the exam is not forgotten");
            h.Expect(!exam.Controller.StopForRelease() && exam.Notice.IsShowing && exam.Controller.Active == exam.Session, "a release says it did not stop everything, so it stays owed, with the notice still up");
            exam.Situation.Source.HoldOpen?.Set();
            exam.Situation.Source.HoldClose?.Set();
            h.Expect(Off(exam.Microphone) && exam.Controller.StopForRelease() && !exam.Notice.IsShowing && exam.Controller.Active is null, "once Windows has let go, the release sent again is confirmed");
            h.Expect(exam.Situation.Sink.Count == 0 && exam.Situation.Source.Misuse.Count == 0, "and nothing was sent meanwhile");
        }

        using (var exam = new Exam(opening: false))
        {
            // The next exam's start ends before its own answer, while a driver still holds the last one's microphone; then it is sent again.
            _ = exam.Controller.Listen(exam.Session, "span-1");
            exam.Situation.Source.HoldClose = new ManualResetEventSlim();
            var again = new ExamStart(Guid.NewGuid(), exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false);
            bool held = true;
            exam.WhileAsked = () => held = false;
            _ = exam.Controller.StartAsync(again, _ => held).GetAwaiter().GetResult();
            exam.Situation.Source.HoldClose.Set();
            exam.WhileAsked = null;
            exam.Answer = new ExamGrant(GrantState.Unavailable, GrantState.Refused);
            bool off = Off(exam.Microphone);
            _ = exam.Controller.StartAsync(again, _ => true).GetAwaiter().GetResult();
            h.Expect(off && exam.Asked == 3 && !exam.Controller.SaysMayListen && exam.Controller.Listen(again.ExamSession, "span-2") == "the microphone was not granted for this exam", "an exam whose start ended before the child had answered, sent again: the child is asked, and the last exam's yes is never taken for this one's");
            h.Expect(exam.Controller.Listen(again.ExamSession, "span-3", null, Guid.NewGuid()) == "the exam running is another membership's", "and a listening asked under another membership than the exam's own is refused, whatever the exam allows");
        }

        using (var exam = new Exam(opening: false))
        {
            // The next room's exam starts while a driver still holds the microphone the last one's opened: the last exam's end and its room's
            // release, sent again, say so until Windows has let go, and the next exam is not touched by either.
            Guid left = exam.Situation.Membership!.Id, next = Guid.NewGuid(), nextRoom = Guid.NewGuid();
            string[] stops = [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear];
            _ = exam.Controller.Listen(exam.Session, "span-1");
            exam.Situation.Source.HoldClose = new ManualResetEventSlim();
            _ = exam.Controller.StopForRelease();
            _ = exam.Controller.StartAsync(new ExamStart(next, nextRoom, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
            EffectOutcome stuck = exam.Controller.End(exam.Session, stops);
            h.Expect(exam.Microphone.IsOn && !exam.Controller.StopLeftOver(left) && stuck.Failed.Select(failed => failed.Effect).SequenceEqual([ExamController.MicStop, ExamController.CameraIndicatorClear]) && stuck.Applied.SequenceEqual([ExamController.CameraStop]), "the next room's exam started while a driver still holds the last one's microphone: neither the last exam's end nor its room's release is confirmed");
            h.Expect(exam.Controller.StopLeftOver(Guid.NewGuid()) && exam.Controller.End(Guid.NewGuid(), stops).Failed.Count == 0, "a release of a room, or an end of an exam, that left nothing on is");

            // A teacher presses Listen in the next exam while the driver still holds: that listening opens as soon as it lets go, so there is
            // never a moment at which nothing is open, and what the last exam left on has gone all the same.
            ManualResetEventSlim holding = exam.Situation.Source.HoldClose;
            Task<string?> pressed = Task.Run(() => exam.Controller.Listen(next, "span-2"));
            bool waited = Eventually.Reaches(() => exam.Microphone.Openings, 2) && !pressed.Wait(TimeSpan.FromMilliseconds(200)) && !exam.Controller.StopLeftOver(left);
            exam.Situation.Source.HoldClose = null;
            holding.Set();
            bool heard = pressed.Wait(TimeSpan.FromSeconds(10)) && pressed.Result is null && exam.Microphone.IsOn;
            h.Expect(waited && heard && exam.Controller.StopLeftOver(left) && exam.Controller.End(exam.Session, stops).Failed.Count == 0, "once Windows has let go both are, though a teacher who was waiting for that listens in the next exam from the same moment");
            h.Expect(exam.Microphone.IsOn && exam.Controller.Active == next && exam.Notice.IsShowing && exam.Situation.Source.Misuse.Count == 0, "and that listening, that exam and its notice go on");
        }

        using (var exam = new Exam(opening: false))
        {
            // An exam's start that nothing announced, as one is when it arrives before its admission has been applied: the last exam's
            // microphone is let go before the child is asked about this one, and once released the next room's exam is heard as its own.
            exam.Controller.NextExamArrived(exam.Session);
            _ = exam.Controller.Listen(exam.Session, "span-1");
            Guid unannounced = Guid.NewGuid();
            bool? onWhileAsked = null;
            exam.WhileAsked = () => onWhileAsked = exam.Microphone.IsOn;
            _ = exam.Controller.StopForRelease();
            _ = exam.Controller.StartAsync(new ExamStart(unannounced, exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
            h.Expect(exam.Controller.Listen(unannounced, "span-2") is null && exam.Microphone.IsOn, "after a release, an exam of the next room can be listened in, though the last room's was the newest to arrive");
            _ = exam.Controller.StartAsync(new ExamStart(Guid.NewGuid(), exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
            h.Expect(onWhileAsked is false && Off(exam.Microphone), "and an exam that starts while a teacher listens in the last one closes that microphone before the child is asked anything");
        }

        using (var exam = new Exam(opening: false))
        {
            // Something else of the exam's is under way and does not end, here its notice being drawn again: a release waits for that, and the
            // microphone does not wait with it.
            _ = exam.Controller.Listen(exam.Session, "span-1");
            exam.Notice.HoldShow = new ManualResetEventSlim();
            Task drawing = Task.Run(() => exam.Controller.StartAsync(new ExamStart(exam.Session, exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult());
            bool begun = exam.Notice.Showing.Wait(TimeSpan.FromSeconds(5));
            Task<bool> release = Task.Run(exam.Controller.StopForRelease);
            bool closed = Off(exam.Microphone) && !release.IsCompleted;
            exam.Notice.HoldShow.Set();
            h.Expect(begun && closed && drawing.Wait(TimeSpan.FromSeconds(5)) && release.Wait(TimeSpan.FromSeconds(5)) && release.Result && !exam.Notice.IsShowing, "a release that has to wait for something else of the exam's closes the microphone first, and not when its turn comes");
        }

        using (var exam = new Exam(opening: false))
        {
            h.Expect(exam.Controller.SaysMayListen && !exam.Controller.MicrophoneIsOpen, "the exam's notice says a teacher can listen, and nobody does");
            string before = exam.Notice.Text!;
            _ = exam.Controller.Listen(exam.Session, "span-1");
            h.Expect(exam.Controller.MicrophoneIsOpen && exam.Notice.Text == before, "a teacher listens: the icon's menu can say the microphone is on, and the notice does not change (ADR-0028)");

            // The same start sent again, as every reconnect sends it on a computer with no camera (traps 6 and 14).
            _ = exam.Controller.StartAsync(new ExamStart(exam.Session, exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow, ExamController.CameraStart], false), _ => true).GetAwaiter().GetResult();
            exam.Situation.Next(exam.Microphone, 3);
            h.Expect(exam.Microphone.IsOn && exam.Situation.Sink.Count == 3 && exam.Asked == 1 && exam.Notice.Text == before, "the same exam's start again: nobody is asked again, the notice is drawn again saying the same, and the teacher goes on hearing");
            exam.Situation.Source.ReadFails = unchecked((int)0x88890004);
            exam.Situation.Next(exam.Microphone);
            h.Expect(Eventually.Reaches(() => exam.Failures.Count, 1) && exam.Failures.SequenceEqual([(exam.Session, "span-1", "the microphone was unplugged or switched off in Windows")]) && exam.Notice.Text == before, "unplugged: said once, naming the exam and its span, and the notice stays, since the teacher may press Listen again");
            exam.Situation.Source.ReadFails = null;
            h.Expect(exam.Controller.Listen(exam.Session, "span-2") is null && exam.Microphone.IsOn, "and once it is back the next span opens it");

            // An opening that stopped by itself, its word arriving only after the teacher pressed Listen again.
            exam.Controller.MicrophoneStopped(new Earlier(), "the microphone stopped giving sound");
            h.Expect(exam.Failures.Count == 1 && exam.Microphone.IsOn, "an earlier opening's late word that it stopped is not taken for the listening that is open now");
            exam.Situation.Source.ReadFails = unchecked((int)0x88890004);
            exam.Situation.Next(exam.Microphone);
            h.Expect(Eventually.Reaches(() => exam.Failures.Count, 2) && exam.Failures[1].Span == "span-2", "and that listening's own stop is still told, naming its own span");
            exam.Situation.Source.ReadFails = null;
            h.Expect(exam.Controller.Listen(exam.Session, "span-2b") is null, "heard again");
            exam.Controller.ConnectionLost();
            h.Expect(exam.Controller.Listen(exam.Session, "span-3", exam.Controller.Connection - 1) == "the connection the span was asked on has gone" && Off(exam.Microphone), "a span asked on a connection that has gone since opens nothing, though another is there by its turn");
            h.Expect(exam.Controller.Listen(exam.Session, "span-4", exam.Controller.Connection) is null, "and one asked on this connection does");
            exam.Controller.EndArrived(exam.Session);
            h.Expect(exam.Controller.Listen(exam.Session, "span-5") == "the exam is over" && Off(exam.Microphone), "once the exam's end has arrived, a span behind it in the queue opens nothing");
        }

        using (var exam = new Exam(opening: false))
        {
            _ = exam.Controller.Listen(exam.Session, "span-1");
            Guid next = Guid.NewGuid();
            exam.Controller.NextExamArrived(next);
            h.Expect(exam.Controller.Listen(exam.Session, "span-2") == "the exam is over" && Off(exam.Microphone), "once another exam's start has arrived, a span of the last one opens nothing");
            exam.Answer = new ExamGrant(GrantState.Unavailable, GrantState.Refused);
            string? whileAsked = null;
            exam.WhileAsked = () =>
            {
                exam.SaidWhileAsked = (exam.Controller.SaysMayListen, exam.Notice.Text!);
                whileAsked = exam.Controller.Listen(next, "span-early") ?? "opened";
            };
            _ = exam.Controller.StartAsync(new ExamStart(next, exam.Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
            h.Expect(exam.SaidWhileAsked is (false, "Greenside High: this exam is running, and your camera and microphone are off"), "and while the child is asked about the next, nothing says that a teacher can listen: what the last exam allowed is not this one's (trap 4)");
            h.Expect(whileAsked == "the student is still being asked" && exam.Situation.Source.Opens == 1, $"a teacher's Listen while the child is still being asked opens nothing, on the last exam's yes or any other ({whileAsked})");
            h.Expect(exam.Controller.Listen(next, "span-3") == "the microphone was not granted for this exam" && !exam.Controller.SaysMayListen, "refused there, it stays shut");
        }
    }

    private static void ToldWhy(Harness h)
    {
        h.Section("a teacher who hears silence is told why: the reason at the first sound thrown away, again every five seconds, a change no sooner than two seconds after the last thing said, and that it is over, once (W60-S2-AC1, ADR-0116)");

        const ListenDiscard Locked = ListenDiscard.ScreenLocked, Covered = ListenDiscard.NoticeOutOfSight, Over = ListenDiscard.None;

        // Each step so many quarters of a second long, and what has been said by its end: at which quarter, counted from the opening, and what.
        foreach ((string what, (bool Lock, bool Cover, int Quarters)[] steps, (int, ListenDiscard)[] expected) in new (string, (bool, bool, int)[], (int, ListenDiscard)[])[]
        {
            ("nothing thrown away for ten seconds: nothing is said", [(false, false, 40)], []),
            ("the screen locked for eleven seconds: said at once, again at five and at ten, and over once it is heard again, a quarter of a second after it is in sight", [(false, false, 2), (true, false, 44), (false, false, 30)], [(3, Locked), (23, Locked), (43, Locked), (51, Over)]),
            ("the notice covered for three seconds", [(false, false, 1), (false, true, 12), (false, false, 30)], [(2, Covered), (15, Over)]),
            ("both at once: the lock, since a notice behind it is out of sight because of it", [(false, false, 1), (true, true, 4)], [(2, Locked)]),
            ("a lock that comes over a covered notice: the change is said, two seconds after the last thing said", [(false, true, 2), (true, true, 10)], [(1, Covered), (9, Locked)]),
            ("a window that flickers over it four times in two seconds: said once, and that it is over once", [(false, true, 1), (false, false, 1), (false, true, 1), (false, false, 1), (false, true, 1), (false, false, 1), (false, true, 1), (false, false, 30)], [(1, Covered), (9, Over)]),
            ("covered again within two seconds of being over: said when the two seconds are up", [(false, true, 9), (false, false, 2), (false, true, 10)], [(1, Covered), (11, Over), (19, Covered)]),
        })
        {
            using var exam = new Exam(opening: false);
            string? refused = exam.Controller.Listen(exam.Session, "span-1");
            var said = new List<(int, ListenDiscard)>();
            int quarter = 0;
            foreach ((bool locked, bool covered, int quarters) in steps)
            {
                exam.Situation.Lock.Locked = locked;
                exam.Covered = covered;
                for (int i = 0; i < quarters; i++)
                {
                    int before = exam.Discards.Count;
                    exam.Situation.Next(exam.Microphone);
                    quarter++;
                    said.AddRange(exam.Discards.Skip(before).Select(told => (quarter, told.Reason)));
                }
            }

            h.Expect(refused is null && said.SequenceEqual(expected) && exam.Discards.All(told => told.Exam == exam.Session && told.Span == "span-1") && exam.Microphone.IsOn, $"{what} ({string.Join(", ", said)})");
        }

        using (var exam = new Exam(opening: false))
        {
            // Another span, asked while the first one's microphone is still open and heard nothing of: it begins with nothing said.
            _ = exam.Controller.Listen(exam.Session, "span-1");
            exam.Covered = true;
            exam.Situation.Next(exam.Microphone, 2);
            exam.Covered = false;
            string? second = exam.Controller.Listen(exam.Session, "span-2");
            exam.Covered = true;
            exam.Situation.Next(exam.Microphone);
            h.Expect(second is null && exam.Discards.SequenceEqual([(exam.Session, "span-1", Covered), (exam.Session, "span-2", Covered)]), "a new listening begins with nothing said, so one whose sound is thrown away says so at once, under its own span");
            exam.Controller.MicrophoneHeard(new Earlier(), Locked, TimeSpan.FromHours(1));
            h.Equal(exam.Discards.Count, 2, "what an opening before this one still says of its own sound is not said of this one");
            exam.Controller.StopListening("span-2");
            exam.Covered = false;
            _ = Off(exam.Microphone);
            h.Equal(exam.Discards.Count, 2, "and once it has closed nothing more is said, not even that it is over");
        }

        using (var exam = new Exam(opening: false))
        {
            exam.Situation.Lock.Throws = true;
            string? shut = exam.Controller.Listen(exam.Session, "span-1");
            h.Expect(shut == MicrophoneCopy.Locked && exam.Discards.Count == 0, "one that begins behind a lock does not open, and its refusal says why, so nothing is said to be thrown away");
        }

        Guid session = Guid.NewGuid();
        string span = Guid.NewGuid().ToString("D");
        foreach ((ListenDiscard reason, string word) in new[] { (Locked, "screen_locked"), (Covered, "notice_out_of_sight"), (Over, "none") })
        {
            byte[] message = ExamWire.ListenDiscarding(_tenant, _device, session, span, reason);
            using var read = System.Text.Json.JsonDocument.Parse(message);
            string[] names = [.. read.RootElement.EnumerateObject().Select(field => field.Name)];
            h.Expect(read.RootElement.GetProperty("reason").GetString() == word && read.RootElement.GetProperty("spanId").GetString() == span && ExamWire.Problem(message, "ListenDiscarding") is null, $"{word}: a message that meets the schema copy");
            h.Expect(names.SequenceEqual(["type", "tenantId", "deviceId", "protocolVersion", "examSessionId", "spanId", "reason"]), "with the fields the relay takes and no other, so never which window it was");
        }
    }

#if TOESIG_DEVELOPMENT
    private static readonly Guid _member = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("listening over the wire, as the agent builds exam mode: listenStart gives chunks the relay's rules take, listenStop and a lost connection end them, a failure is told once with its reason, and an end and a release close it before they are acknowledged (W57-S3, W35-S11-AC4, AC5, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);

        // The relay ends a connection as soon as it has answered one of the messages that say so, as a link that dropped would have.
        bool drop = false;
        using var relay = new TestRelay(
            authority,
            TestRelay.Greeting("10", "300"),
            answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null,
            closeAfter: text => Volatile.Read(ref drop) && LiveVideoTests.Field(text, "type") is "examStartAck" or "releaseAck");
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        var source = new StandInMicrophones();
        var screen = new Curtain();
        var said = new List<string>();
        void Say(string line)
        {
            lock (said)
            {
                said.Add(line);
            }
        }

        AgentSession? session = null;
        ExamMicrophone? hears = null;
        Func<NoticeSight>? gate = null;
        ManualResetEventSlim? thinking = null;
        var answer = new ExamGrant(GrantState.Unavailable, GrantState.Granted, "this computer has no camera");
        var ridge = new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
        (ExamController exam, WindowsExamNotice made, _) = WindowsExamMode.Make(
            ui,
            () => ridge,
            () => (PrivacyState.Allowed, PrivacyState.Allowed),
            ask: new Answering(() => answer, () => Volatile.Read(ref thinking)?.Wait(TimeSpan.FromSeconds(20))),
            log: Say,
            microphone: notice => hears = WindowsExamMode.SessionMicrophone(source.Make, (out string? why) =>
            {
                why = null;
                return new StandInEncoder();
            }, () => PrivacyState.Allowed, () => session, connection, TimeProvider.System, Say, screen)(gate = notice));
        using WindowsExamNotice notice = made;
        using ExamMicrophone microphone = hears ?? throw new InvalidOperationException("no microphone was made");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), Say, exam: exam);
        session = built;
        using var stop = new CancellationTokenSource();
        Task running = new RelayLink(connection, null, new Backoff(random: () => 0.0)).RunAsync(stop.Token);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to an assessment room");

        Guid first = Guid.NewGuid();
        relay.Send(Listen(first, "span-0"));
        string? early = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(early is not null && LiveVideoTests.Field(early, "detail") == "no exam is running under that session" && source.Opens == 0, "listening asked before any exam: refused, said, and nothing opened");

        relay.Send(Begin(first));
        string? started = LiveVideoTests.Until(relay, "examStartAck");
        h.Expect(started is not null && Eventually.Reaches(() => notice.IsShowing ? 1 : 0, 1) && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.MicOnly) && built.MayListen && !built.MicrophoneIsOpen, "an exam in which the child allowed the microphone alone: the notice says a teacher can listen, and nobody does");

        source.Sound = 9;
        relay.Send(Listen(first, "span-1"));
        byte[]? chunk = Sound(relay);
        h.Expect(chunk is not null && new Guid(chunk.AsSpan(52, 16), bigEndian: true) == _member && SoundFrames.Count(chunk.AsSpan(76), out _) > 0 && Heard(chunk).SequenceEqual([(byte)9]), "listenStart: whole frames of what is heard reach the relay as sound, under the membership");
        h.Expect(built.MicrophoneIsOpen && notice.Drawing().Line == StudentExamCopy.Notice("Ridge High", ExamAllowance.MicOnly), "the icon can say the microphone is on, and the notice does not change");

        screen.Locked = true;
        h.Expect(Quiet(relay, microphone), "the screen locked: the microphone stays open and nothing more is sent");
        source.Sound = 10;
        screen.Locked = false;
        byte[]? after = Sound(relay);
        h.Expect(after is not null && Heard(after).SequenceEqual([(byte)10]), "unlocked, the room is heard again with nobody asking");

        relay.Send(Stop(first, "span-1"));
        h.Expect(Off(microphone) && Quiet(relay, null), "listenStop: closed, and nothing more comes");

        // The server says it again where sound was still on its way when it first did (W49-S8-AC3).
        int opened = source.Opens;
        int lines = Count(said);
        NoticeDrawing drawn = notice.Drawing();
        Messages(TimeSpan.FromMilliseconds(200));
        relay.Send(Stop(first, "span-1"));
        bool silent = Quiet(relay, null);
        List<string?> answered = Messages(TimeSpan.FromMilliseconds(200));
        h.Expect(silent && Off(microphone) && !built.MicrophoneIsOpen && source.Opens == opened && source.Open == 0 && built.MayListen && notice.Drawing() == drawn && Count(said) == lines && answered.All(type => type == "heartbeat") && source.Misuse.Count == 0, "the same listenStop a second time: nothing is opened, sent, said or drawn again");

        // The types of the messages that reached the relay, until none has for the time given.
        List<string?> Messages(TimeSpan quietFor)
        {
            var types = new List<string?>();
            while (relay.Next(quietFor) is { } text)
            {
                types.Add(LiveVideoTests.Field(text, "type"));
            }

            return types;
        }

        int Count(List<string> list)
        {
            lock (list)
            {
                return list.Count;
            }
        }

        // As a server names a span (W60-S2-AC1): told as soon as the lock has something thrown away, and that it is over.
        string told = Guid.NewGuid().ToString("D");
        relay.Send(Listen(first, told));
        _ = Sound(relay);
        screen.Locked = true;
        string? why = LiveVideoTests.Until(relay, "listenDiscarding");
        screen.Locked = false;
        string? heardAgain = LiveVideoTests.Until(relay, "listenDiscarding");

        // Another test's window, in a run beside this one, may lie over the notice for a moment: what is waited for is that it is over.
        for (int i = 0; i < 10 && heardAgain is not null && LiveVideoTests.Field(heardAgain, "reason") != "none"; i++)
        {
            heardAgain = LiveVideoTests.Until(relay, "listenDiscarding");
        }

        h.Expect(why is not null && LiveVideoTests.Field(why, "spanId") == told && LiveVideoTests.Field(why, "examSessionId") == first.ToString("D") && LiveVideoTests.Field(why, "reason") == "screen_locked" && LiveVideoTests.Field(why, "protocolVersion") == "1.21" && ExamWire.Problem(Encoding.UTF8.GetBytes(why), "ListenDiscarding") is null, "the screen locked while a teacher listens: the relay is told that what is heard is thrown away, and why, naming the span");
        h.Expect(heardAgain is not null && LiveVideoTests.Field(heardAgain, "reason") == "none" && LiveVideoTests.Field(heardAgain, "spanId") == told, "and unlocked, that it is over");
        relay.Send(Stop(first, told));
        _ = Off(microphone);
        _ = Quiet(relay, null);

        source.OpenFails = unchecked((int)0x8889000A);
        relay.Send(Listen(first, "span-2"));
        string? busy = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(busy is not null && LiveVideoTests.Field(busy, "spanId") == "span-2" && LiveVideoTests.Field(busy, "detail") == "another program is using the microphone and will not share it" && ExamWire.Problem(Encoding.UTF8.GetBytes(busy), "ListenFailed") is null, "another program keeps the microphone: listenFailed, naming the span and why");
        source.OpenFails = null;

        relay.Send(Listen(first, "span-3"));
        h.Expect(Sound(relay) is not null, "free again, the next listening opens it");
        source.ReadFails = unchecked((int)0x88890004);
        string? unplugged = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(unplugged is not null && LiveVideoTests.Field(unplugged, "spanId") == "span-3" && LiveVideoTests.Field(unplugged, "detail") == "the microphone was unplugged or switched off in Windows" && Off(microphone), "unplugged while a teacher listens: listenFailed, once, naming the span");
        source.ReadFails = null;

        relay.Send(Listen(first, "span-4"));
        _ = Sound(relay);
        relay.Send($$"""{"type":"examEnd","examSessionId":"{{first:D}}","membershipId":"{{_member:D}}","endedAt":"2026-12-04T05:30:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["MIC_STOP","CAMERA_STOP","CAMERA_INDICATOR_CLEAR"]}""");
        string? ended = LiveVideoTests.Until(relay, "examEndAck");
        h.Expect(ended is not null && !ended.Contains("\"failed\":[{", StringComparison.Ordinal) && !microphone.IsOn && source.Open == 0 && !notice.IsShowing, "the exam's end while a teacher listens: the microphone let go and the notice cleared before it is acknowledged");

        // An exam's end that arrives while a driver takes its time over the opening: the opening is given up as the end arrives, on the
        // relay's receive path, and not once the exam's work has waited for the driver.
        Guid brief = Guid.NewGuid();
        relay.Send(Begin(brief));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        var driver = new ManualResetEventSlim();
        source.HoldOpen = driver;
        relay.Send(Listen(brief, "span-4b"));
        bool opening = Eventually.Reaches(() => microphone.IsOn ? 1 : 0, 1);
        var clock = Stopwatch.StartNew();
        relay.Send($$"""{"type":"examEnd","examSessionId":"{{brief:D}}","membershipId":"{{_member:D}}","endedAt":"2026-12-04T05:35:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["MIC_STOP","CAMERA_STOP","CAMERA_INDICATOR_CLEAR"]}""");
        string? given = LiveVideoTests.Until(relay, "listenFailed");
        bool atOnce = clock.Elapsed < TimeSpan.FromSeconds(3);
        source.HoldOpen = null;
        driver.Set();
        string? over = LiveVideoTests.Until(relay, "examEndAck");
        h.Expect(opening && atOnce && given is not null && LiveVideoTests.Field(given, "spanId") == "span-4b" && LiveVideoTests.Field(given, "detail") == MicrophoneCopy.Stopped, "an exam's end while the device is still opening: given up as it arrives, without waiting for the driver");
        h.Expect(over is not null && !over.Contains("\"failed\":[{", StringComparison.Ordinal) && !microphone.IsOn && source.Open == 0, "and acknowledged once Windows has let go");

        // The next exam's start is acknowledged and the relay ends that connection, with a teacher's listening asked on it just before.
        Guid second = Guid.NewGuid();
        relay.Send(Begin(second));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        relay.Send(Listen(second, "span-5"));
        h.Expect(Sound(relay) is not null, "another exam, and a teacher listens");
        Volatile.Write(ref drop, true);
        int connections = relay.Connections;
        relay.Send(Begin(second));
        h.Expect(Eventually.Reaches(() => relay.Connections, connections + 1) && Off(microphone) && notice.IsShowing, "the connection lost: the microphone closes, and the exam and its notice carry on");
        Volatile.Write(ref drop, false);
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "the agent connects again, and is in its room");
        h.Expect(Quiet(relay, null) && !microphone.IsOn, "and does not listen again by itself");

        // Asked while the child was still thinking, on a connection that has gone by the time they answer.
        Guid pending = Guid.NewGuid();
        var child = new ManualResetEventSlim();
        Volatile.Write(ref thinking, child);
        relay.Send(Begin(pending));
        relay.Send(Listen(pending, "span-5b"));
        Volatile.Write(ref drop, true);
        connections = relay.Connections;
        relay.Send($$"""{"type":"release","membershipId":"{{Guid.NewGuid():D}}","releasedAt":"2026-12-04T05:38:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        bool again = Eventually.Reaches(() => relay.Connections, connections + 1);
        Volatile.Write(ref drop, false);
        again &= LiveVideoTests.Until(relay, "admitAck") is not null;
        int before = source.Opens;
        Volatile.Write(ref thinking, null);
        child.Set();
        string? gone = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(again && gone is not null && LiveVideoTests.Field(gone, "spanId") == "span-5b" && LiveVideoTests.Field(gone, "detail") == "the connection the span was asked on has gone" && source.Opens == before && !microphone.IsOn, "a listening asked while the child was thinking, on a connection that has gone since, opens nothing on the next one, though they said yes");

        relay.Send(Listen(pending, "span-6"));
        h.Expect(Sound(relay) is not null, "asked again on the new connection, it does");
        relay.Send($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:40:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        string? released = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(released is not null && !released.Contains("\"failed\":[{", StringComparison.Ordinal) && !microphone.IsOn && source.Open == 0 && !built.MayListen, "a release while a teacher listens closes the microphone before it is acknowledged, with nothing failed");

        // A study room, whatever a server asks there (an exam, and so a listening, is an assessment room's alone).
        Guid studying = Guid.NewGuid(), third = Guid.NewGuid();
        string Studying(string message) => message.Replace(_member.ToString("D"), studying.ToString("D"), StringComparison.Ordinal);
        relay.Send(LiveVideoTests.Admit(studying).Replace("FULL_DESKTOP", "STUDY_WINDOWS", StringComparison.Ordinal));
        h.Expect(LiveVideoTests.Until(relay, "admitAck") is not null, "admitted to a study room");
        relay.Send(Studying(Begin(third)));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        int opens = source.Opens;
        relay.Send(Studying(Listen(third, "span-7")));
        string? study = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(study is not null && LiveVideoTests.Field(study, "detail") == AgentSession.StudyRoomNotHeard && source.Opens == opens && !microphone.IsOn, "listening asked for in a study room: refused, said, and nothing opened");

        // The notice's own part in the door, as exam mode is assembled: drawn, and saying that both are off.
        answer = new ExamGrant(GrantState.Unavailable, GrantState.Refused, "this computer has no camera");
        relay.Send(Studying(Begin(Guid.NewGuid())));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        h.Expect(notice.IsShowing && notice.Sight() != NoticeSight.Gone && gate!() == NoticeSight.Gone, "a notice that is drawn and does not say a teacher can listen allows the microphone nothing");
        relay.Send(Studying($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:50:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}"""));
        h.Expect(LiveVideoTests.Until(relay, "releaseAck") is not null, "and released from it");

        // An exam is listened in under its own membership: with the release of one still owed, because a driver did not let go in time, the
        // next room's opens nothing of it.
        Guid here = Guid.NewGuid(), elsewhere = Guid.NewGuid(), last = Guid.NewGuid();
        string Under(Guid membership, string message) => message.Replace(_member.ToString("D"), membership.ToString("D"), StringComparison.Ordinal);
        answer = new ExamGrant(GrantState.Unavailable, GrantState.Granted, "this computer has no camera");
        relay.Send(Under(here, admit));
        _ = LiveVideoTests.Until(relay, "admitAck");
        relay.Send(Under(here, Begin(last)));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        relay.Send(Under(here, Listen(last, "span-7b")));
        _ = Sound(relay);
        var keeping = new ManualResetEventSlim();
        source.HoldClose = keeping;
        string owing = Under(here, $$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:55:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        relay.Send(owing);
        string? owed = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(owed is not null && owed.Contains("\"effect\":\"CAPTURE_STOP\"", StringComparison.Ordinal) && microphone.IsOn && built.HeldExam == last, "a release while a driver will not let go says that not everything stopped, and is owed");
        relay.Send(Under(elsewhere, admit));
        _ = LiveVideoTests.Until(relay, "admitAck");
        opens = source.Opens;
        relay.Send(Under(elsewhere, Listen(last, "span-8")));
        string? other = LiveVideoTests.Until(relay, "listenFailed");
        h.Expect(other is not null && LiveVideoTests.Field(other, "detail") == "the exam running is another membership's" && source.Opens == opens, "listening asked in another room's name for the exam that is running: refused, said, and nothing opened (" + (other is null ? "nothing was said" : LiveVideoTests.Field(other, "detail")) + ")");

        // The first room's release, sent again while the next one is held: still owed while the driver holds on, and then confirmed with
        // the microphone let go and the old exam's notice off the next room's screen.
        relay.Send(owing);
        string? still = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(still is not null && still.Contains("\"effect\":\"CAPTURE_STOP\"", StringComparison.Ordinal) && microphone.IsOn && notice.IsShowing, "that release sent again with the next room held and the microphone still not let go: not confirmed, and its notice stays");
        source.HoldClose = null;
        keeping.Set();
        bool freed = Off(microphone);
        relay.Send(owing);
        string? done = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(freed && done is not null && !done.Contains("\"failed\":[{", StringComparison.Ordinal) && built.HeldExam is null && !notice.IsShowing && source.Open == 0, "once Windows has let go, it is confirmed, and the old exam's notice is off the next room's screen");

        // And the next room's own exam is not touched by it, however late it comes once more.
        Guid theirs = Guid.NewGuid();
        relay.Send(Under(elsewhere, Begin(theirs)));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        relay.Send(owing);
        string? late = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(late is not null && !late.Contains("\"failed\":[{", StringComparison.Ordinal) && built.HeldExam == theirs && notice.IsShowing && built.MayListen, "the same release once more, during the next room's own exam: confirmed, and that exam goes on");

        // That exam's own room released while the driver holds on again, and the exam of the room after it started before it lets go: the
        // release is owed until it has, whichever exam is running by then.
        Guid further = Guid.NewGuid(), newest = Guid.NewGuid();
        relay.Send(Under(elsewhere, Listen(theirs, "span-9")));
        _ = Sound(relay);
        keeping = new ManualResetEventSlim();
        source.HoldClose = keeping;
        owing = Under(elsewhere, $$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T06:05:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        relay.Send(owing);
        _ = LiveVideoTests.Until(relay, "releaseAck");
        relay.Send(Under(further, admit));
        _ = LiveVideoTests.Until(relay, "admitAck");
        relay.Send(Under(further, Begin(newest)));
        _ = LiveVideoTests.Until(relay, "examStartAck");
        bool replaced = built.HeldExam == newest && microphone.IsOn;
        relay.Send(owing);
        string? unconfirmed = LiveVideoTests.Until(relay, "releaseAck");
        source.HoldClose = null;
        keeping.Set();
        bool letGo = Off(microphone);
        relay.Send(owing);
        string? confirmed = LiveVideoTests.Until(relay, "releaseAck");
        h.Expect(replaced && unconfirmed is not null && unconfirmed.Contains("\"effect\":\"CAPTURE_STOP\"", StringComparison.Ordinal), "a room's release sent again once the next room's exam has started, the microphone still not let go: not confirmed");
        h.Expect(letGo && confirmed is not null && !confirmed.Contains("\"failed\":[{", StringComparison.Ordinal) && built.HeldExam == newest && notice.IsShowing, "and once Windows has let go it is, with the next room's exam going on");

        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && ui.Faults == 0 && source.Misuse.Count == 0, "and the link ends when the agent stops, the device never misused: " + string.Join(", ", source.Misuse));
        lock (said)
        {
            h.Expect(said.Exists(line => line == "the exam microphone opened") && !said.Exists(line => line.Contains("Sound", StringComparison.Ordinal)), "the log of all of it says when the microphone opened and closed");
        }
    }

    // The next chunk of sound the relay has, skipping the stills.
    private static byte[]? Sound(TestRelay relay)
    {
        for (int i = 0; i < 40; i++)
        {
            if (relay.NextFrame() is not { } frame)
            {
                return null;
            }

            if (frame.Length > FrameEnvelope.HeaderBytes && frame[73] == 2)
            {
                return frame;
            }
        }

        return null;
    }

    // Whether no sound reaches the relay for a second and a quarter, once what was already on its way has: five chunks' time. With a
    // microphone given, it must stay open meanwhile.
    private static bool Quiet(TestRelay relay, ExamMicrophone? open)
    {
        while (relay.NextFrame(TimeSpan.FromMilliseconds(400)) is not null)
        {
        }

        byte[]? late = relay.NextFrame(TimeSpan.FromMilliseconds(1_250));
        return (late is null || late[73] != 2) && open is not { IsOn: false };
    }

    private static string Listen(Guid examSession, string span) =>
        $$"""{"type":"listenStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","spanId":"{{span}}"}""";

    private static string Stop(Guid examSession, string span) =>
        $$"""{"type":"listenStop","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","spanId":"{{span}}","reason":"CLOSED_BY_PROCTOR"}""";

    private static string Begin(Guid examSession) =>
        $$"""{"type":"examStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""";
#endif

    // Whether the microphone is let go within five seconds.
    private static bool Off(ExamMicrophone microphone) => Eventually.Reaches(() => microphone.IsOn ? 0 : 1, 1);

    // The numbers of the sounds in a chunk, in order: the body of each frame, as the stand-in encoder writes it.
    private static IEnumerable<byte> Heard(byte[] frame)
    {
        var heard = new List<byte>();
        for (int at = FrameEnvelope.HeaderBytes; at < frame.Length;)
        {
            int length = SoundFrames.First(frame.AsSpan(at), out _);
            if (length == 0)
            {
                break;
            }

            if (heard.Count == 0 || heard[^1] != frame[at + 7])
            {
                heard.Add(frame[at + 7]);
            }

            at += length;
        }

        return heard;
    }

    // Everything the microphone asks, for a test to change, and its turns taken one at a time on a clock the test moves.
    private sealed class Situation
    {
        private readonly Lock _gate = new();
        private readonly List<string> _said = [];
        private int _given;
        private int _taken;
        private int _waiting;

        public TestClock Clock { get; } = new();

        public StandInMicrophones Source { get; init; } = new();

        public Frames Sink { get; } = new();

        public Curtain Lock { get; } = new();

        public NoticeSight Sight { get; set; } = NoticeSight.Seen;

        public bool SightThrows { get; set; }

        public HeldMembership? Membership { get; set; } = new(Guid.NewGuid());

        public Guid? Device { get; set; } = _device;

        public PrivacyState Privacy { get; set; } = PrivacyState.Allowed;

        public string? NoEncoder { get; init; }

        public List<StandInEncoder> Made { get; } = [];

        public List<string> Said
        {
            get
            {
                lock (_gate)
                {
                    return [.. _said];
                }
            }
        }

        public ExamMicrophone Make(TimeSpan? patience = null, TimeSpan? letGo = null, Func<NoticeSight>? sight = null) => new(
            Source.Make,
            (out string? why) =>
            {
                why = NoEncoder;
                if (NoEncoder is not null)
                {
                    return null;
                }

                var encoder = new StandInEncoder();
                Made.Add(encoder);
                return encoder;
            },
            sight ?? (() => SightThrows ? throw new InvalidOperationException("the interface is gone") : Sight),
            () => Membership,
            () => Sink,
            _tenant,
            () => Device,
            () => Privacy,
            Clock,
            line =>
            {
                lock (_gate)
                {
                    _said.Add(line);
                }
            },
            Lock,
            patience ?? TimeSpan.FromSeconds(5),
            letGo ?? TimeSpan.FromSeconds(5),
            Turn);

        /// <summary>So many quarters of a second, each taken by the microphone's thread before the next.</summary>
        public void Next(ExamMicrophone microphone, int turns = 1)
        {
            for (int i = 0; i < turns && microphone.IsOn; i++)
            {
                // The thread is waiting for its turn first, so what it did before is done.
                _ = Eventually.Reaches(() => Volatile.Read(ref _waiting) == 1 || !microphone.IsOn ? 1 : 0, 1);
                Clock.Advance(ExamMicrophone.Turn);
                int before = Volatile.Read(ref _taken);
                _ = Interlocked.Increment(ref _given);
                _ = Eventually.Reaches(() => (Volatile.Read(ref _taken) > before && Volatile.Read(ref _waiting) == 1) || !microphone.IsOn ? 1 : 0, 1);
            }
        }

        private bool Turn(Task stop)
        {
            Volatile.Write(ref _waiting, 1);
            while (!stop.IsCompleted)
            {
                if (Volatile.Read(ref _given) > Volatile.Read(ref _taken))
                {
                    Volatile.Write(ref _waiting, 0);
                    _ = Interlocked.Increment(ref _taken);
                    return false;
                }

                Thread.Sleep(1);
            }

            Volatile.Write(ref _waiting, 0);
            return true;
        }
    }

    // An exam running in which the child allowed the microphone, and the microphone it opens.
    private sealed class Exam : IDisposable
    {
        public Exam(bool opening)
        {
            Situation = new Situation { Source = new StandInMicrophones { HoldOpen = opening ? new ManualResetEventSlim() : null } };
            ExamController? controller = null;
            Microphone = Situation.Make(patience: TimeSpan.FromSeconds(10), letGo: TimeSpan.FromMilliseconds(200), sight: () => controller is { SaysMayListen: true } && Notice.IsShowing ? Covered ? NoticeSight.Unseen : NoticeSight.Seen : NoticeSight.Gone);
            Controller = controller = new ExamController(Notice, new NotYetBuilt(), Microphone, new Answering(() => Answer, () =>
            {
                Asked++;
                WhileAsked?.Invoke();
            }), () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Greenside High");
            Microphone.StoppedOnItsOwn += Controller.MicrophoneStopped;
            Microphone.Heard += Controller.MicrophoneHeard;
            Controller.ListeningDiscarded += (exam, span, reason) => Discards.Add((exam, span, reason));
            Controller.ListeningFailed += (exam, span, why) => Failures.Add((exam, span, why));
            _ = Controller.StartAsync(new ExamStart(Session, Situation.Membership!.Id, [ExamController.CameraIndicatorShow], false), _ => true).GetAwaiter().GetResult();
        }

        public Guid Session { get; } = Guid.NewGuid();

        public Situation Situation { get; }

        public ExamMicrophone Microphone { get; }

        public ExamController Controller { get; }

        public Line Notice { get; } = new();

        public ExamGrant Answer { get; set; } = new(GrantState.Unavailable, GrantState.Granted, "this computer has no camera");

        public int Asked { get; private set; }

        public Action? WhileAsked { get; set; }

        public (bool MayListen, string Line) SaidWhileAsked { get; set; }

        public Told<(Guid Exam, string Span, string Why)> Failures { get; } = new();

        /// <summary>Whether something lies over the notice.</summary>
        public volatile bool Covered;

        public Told<(Guid Exam, string Span, ListenDiscard Reason)> Discards { get; } = new();

        public void Dispose()
        {
            Situation.Source.HoldOpen?.Set();
            Situation.Source.HoldClose?.Set();
            Microphone.Dispose();
        }
    }

    private sealed class Line : IExamNotice
    {
        public bool IsShowing { get; private set; }

        public string? Text { get; private set; }

        /// <summary>Set, a drawing waits for it, as a busy interface keeps one waiting.</summary>
        public ManualResetEventSlim? HoldShow { get; set; }

        /// <summary>Set once a drawing that is held has begun.</summary>
        public ManualResetEventSlim Showing { get; } = new();

        string? IExamNotice.Show(string line)
        {
            if (HoldShow is { } hold)
            {
                Showing.Set();
                hold.Wait();
            }

            Text = line;
            IsShowing = true;
            return null;
        }

        public string? Clear()
        {
            IsShowing = false;
            return null;
        }
    }

    // The child's answer, given at once.
    private sealed class Answering(Func<ExamGrant> answer, Action? asked) : IExamAsk
    {
        public string? WhyNoCamera() => null;

        public Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown)
        {
            asked?.Invoke();
            return Task.FromResult<ExamGrant?>(answer());
        }
    }

    // An opening that is over, whose word that it stopped comes late.
    private sealed class Earlier : IMicrophoneOpening
    {
        public string? Wait() => null;
    }

    // The screen's lock, for a test to turn.
    private sealed class Curtain : IScreenLock
    {
        public volatile bool Locked;

        public volatile bool Throws;

        public bool IsLocked => Throws ? throw new InvalidOperationException("the lock cannot be read") : Locked;
    }

    // What the microphone hands the connection, in order; it can hold every write open, as a slow line does, or refuse them.
    private sealed class Frames : IFrameSink
    {
        private readonly Lock _gate = new();
        private readonly List<byte[]> _frames = [];
        private readonly List<TaskCompletionSource<bool>> _writing = [];

        public bool Hold { get; set; }

        public bool Refuses { get; set; }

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

        public void LetGo()
        {
            Hold = false;
            lock (_gate)
            {
                _writing.ForEach(write => write.SetResult(true));
                _writing.Clear();
            }
        }

        public Task<bool> SendFrameAsync(byte[] frame)
        {
            lock (_gate)
            {
                _frames.Add(frame);
                if (Hold)
                {
                    var write = new TaskCompletionSource<bool>();
                    _writing.Add(write);
                    return write.Task;
                }
            }

            return Task.FromResult(!Refuses);
        }

        public Task<bool> SendMessageAsync(byte[] message) => Task.FromResult(true);

        public void Report(string line)
        {
        }
    }
}
