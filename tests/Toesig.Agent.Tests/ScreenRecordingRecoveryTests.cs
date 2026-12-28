using System.Runtime.Versioning;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S2-AC6) What fails and comes back, as the macOS agent's tests hold it (ADR-0111): another display, a computer that wakes and an
/// encoder that fails or falls silent, each begun again, less and less often, with a teacher told once when there is no video; and the guard
/// that keeps a driver from crashing the agent twice (ADR-0120).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenRecordingRecoveryTests
{
    public static void Run(Harness h)
    {
        Displays(h);
        Fails(h);
        Silent(h);
        BehindTheLock(h);
        Guard(h);
    }

    private static void Displays(Harness h)
    {
        h.Section("another display and a computer that wakes (W59-S2-AC6)");
        using var rig = new RecorderRig();
        rig.Keep();
        rig.Run(30);
        int held = rig.Service.Holding.Pictures;
        rig.Service.DisplaysChanged();
        h.Equal(rig.Screen.Starts.Count, 1, "a change that leaves the main display as it was (a second screen) begins nothing again");
        rig.Display = "2 1920x1080";
        rig.Service.DisplaysChanged();
        h.Expect(rig.Screen.Starts.Count == 2 && rig.Service.Holding.Pictures == held, "another main display begins the capture again at once, and what was held stays");
        rig.Now += 100;
        _ = rig.Screen.Picture(ago: 1, keyframe: true);
        h.Equal(rig.Service.Holding.Pictures, held, "a picture still on its way from the old display is not kept as one of the new");
        rig.Run(5);
        h.Equal(rig.Service.Holding.Pictures, held + 10, "the new display's are");
        rig.Display = "2 1280x720";
        rig.Run(10);
        h.Equal(rig.Screen.Starts.Count, 3, "a change Windows never spoke of is seen within ten seconds");
        rig.Display = "";
        rig.Run(30);
        rig.Display = "2 1280x720";
        rig.Run(30);
        h.Equal(rig.Screen.Starts.Count, 3, "no display at all for a while is not another one, and the same one back is no change");

        // Three hours asleep: Windows' own clock went on, and no look came.
        rig.Now += 3 * 3_600_000;
        rig.Service.Tick();
        h.Equal(rig.Screen.Starts.Count, 4, "a computer that wakes begins again, because a capture from before sleep may never bring a picture");
        rig.Now += 1_000;
        rig.Service.Tick();
        h.Equal(rig.Screen.Starts.Count, 4, "once");
        h.Expect(rig.Failures.Count == 0, "none of this is a failure, and no teacher is told of one");
    }

    private static void Fails(Harness h)
    {
        h.Section("a capture that fails is tried again, less and less often, and a teacher is told once (W59-S2-AC6)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(30);
            int held = rig.Service.Holding.Pictures;
            rig.Screen.Fail("the screen could not be captured");
            h.Expect(!rig.Screen.IsRunning, "what the failed one left open is closed");
            rig.Run(1);
            h.Equal(rig.Screen.Starts.Count, 2, "it begins again a second later");
            rig.Run(15);
            h.Expect(rig.Service.Holding.Pictures == held + 30 && rig.Failures.Count == 0, "what was held stays, the screen is kept again, and a failure that is over in a second is nobody's to be told about");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(30);
            rig.Screen.RefuseNext(100);
            rig.Screen.Fail("the encoder refused a picture");
            var tried = new List<int>();
            for (int second = 1; second <= 200; second++)
            {
                int before = rig.Screen.Starts.Count;
                rig.Run(1);
                if (rig.Screen.Starts.Count > before)
                {
                    tried.Add(second);
                }
            }

            h.Equal(Rows.Of(tried), "1, 3, 7, 15, 31, 63, 123, 183", "it waits 1, 2, 4, 8, 16, 32 and then 60 seconds");
            h.Expect(rig.Failures is [{ Recording: null, Detail: "Windows would not give the screen" } only] && only.Membership == RecordingOrders.Membership, "a teacher is told once in all that time, in the computer's own words, for no recording because nothing was flagged");
            rig.Start();
            h.Expect(rig.Failures.Count == 2 && rig.Failures[^1].Recording == RecordingOrders.Recording, "a flag raised while it goes on is told for itself, by its own name");
            rig.Keep();
            h.Expect(rig.Failures.Count == 3 && rig.Failures[^1].Recording == RecordingOrders.Recording, "and the next connection's order is answered once, for the recording that is waiting for pictures: the last answer may have gone with the link");
            rig.Screen.RefuseNext(0);
            rig.Run(75, acknowledging: true);
            h.Expect(rig.Noted("the screen is being recorded again") && rig.Pictures[^1].AtMs > 60_000, "it works again when it can, and the recording has pictures from then on");
            rig.Screen.RefuseNext(3);
            rig.Screen.Fail("the encoder refused a picture");
            rig.Run(8);
            h.Equal(rig.Failures.Count, 4, "another failure after that is another to be told about");
        }

        // One that works for five seconds and fails, over and over, is one failure and not a new one each time.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            for (int i = 0; i < 12; i++)
            {
                rig.Run(5);
                if (rig.Screen.IsRunning)
                {
                    rig.Screen.Fail("the encoder stopped");
                }
            }

            h.Expect(rig.Failures.Count == 1 && rig.Screen.Starts.Count < 9, $"one that keeps failing after a few seconds is told of once, and tried less and less often ({rig.Screen.Starts.Count} in a minute)");
        }
    }

    private static void Silent(Harness h)
    {
        h.Section("a capture that says nothing is wrong and brings nothing (W59-S2-AC6)");

        static void Quiet(RecorderRig rig, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                rig.Now += 1_000;
                rig.Service.Tick();
            }
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            Quiet(rig, 9);
            h.Equal(rig.Screen.Starts.Count, 1, "nine seconds without a picture may still be a slow computer");
            Quiet(rig, 3);
            h.Equal(rig.Screen.Starts.Count, 2, "ten are a capture that has died, and it begins again");
            h.Expect(rig.Failures.Count == 0, "no teacher is told of the first");
        }

        // Each capture that is begun brings its pictures, and dies three seconds later.
        using (var rig = new RecorderRig())
        {
            rig.Screen.DiesAfterMs = 3_000;
            rig.Keep();
            var begun = new List<int> { 0 };
            for (int second = 1; second <= 200; second++)
            {
                int before = rig.Screen.Starts.Count;
                rig.Run(1, perSecond: 1);
                if (rig.Screen.Starts.Count > before)
                {
                    begun.Add(second);
                }

                if (second == 45)
                {
                    h.Equal(rig.Failures.Count, 1, "silent three seconds after every start: a teacher is told at the third");
                }
            }

            h.Equal(Rows.Of(begun.Skip(1).Zip(begun, (after, before) => after - before - 13)), "1, 2, 4, 8, 16, 32", "three seconds of working are not a recovery: thirteen to be known for dead, and then a wait that grows");
            h.Expect(rig.Failures.Count == 1 && !rig.Noted("being recorded again"), "told once, with nothing in the log about its being recorded again");
            rig.Screen.DiesAfterMs = null;
            rig.Run(80);
            h.Expect(rig.Noted("the screen is being recorded again"), "one that lives is a recovery");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(12, perSecond: 1, bytes: 1_100_000);
            h.Expect(rig.Screen.Starts.Count >= 2, "pictures that cannot be kept, each larger than a message, are no pictures, and the capture is begun again");
            rig.Run(40, perSecond: 1, bytes: 1_100_000);
            h.Expect(rig.Failures[0].Detail.Contains("no picture of the screen that can be kept", StringComparison.Ordinal) && rig.Service.Holding.Pictures == 0, "and a teacher is told, with nothing held");
        }
    }

    private static void BehindTheLock(Harness h)
    {
        h.Section("what fails behind a locked screen is nobody's to be told of, and is tried at the unlock (W59-S2-AC5, W59-S2-AC6)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.ScreenLock.Locked = true;
            rig.Screen.RefuseNext(100);
            rig.Screen.Fail("the screen could not be captured");
            rig.Run(100);
            h.Expect(rig.Failures.Count == 0, "what cannot be captured behind a lock screen is not said to be a failure");
            rig.Screen.RefuseNext(0);
            rig.ScreenLock.Locked = false;
            int before = rig.Screen.Starts.Count;
            rig.Service.Tick();
            h.Equal(rig.Screen.Starts.Count, before + 1, "the unlock tries again");
        }

        // Five failures while it could be seen, so the next try is half a minute away when the screen is locked for a moment.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.Screen.RefuseNext(100);
            rig.Screen.Fail("the encoder stopped");
            rig.Run(34);
            int before = rig.Screen.Starts.Count;
            rig.ScreenLock.Locked = true;
            rig.Run(2);
            h.Equal(rig.Screen.Starts.Count, before, "with half a minute still to wait, nothing is tried behind the lock");
            rig.ScreenLock.Locked = false;
            rig.Service.Tick();
            h.Equal(rig.Screen.Starts.Count, before + 1, "and the unlock does not wait out the rest of it");
        }

        // Two failures while it could be seen, and the third as the screen is locked.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.Screen.RefuseNext(1);
            rig.Screen.Fail("the encoder stopped");
            rig.Run(3);
            h.Expect(rig.Screen.IsRunning, "it works again at the third try");
            rig.ScreenLock.Locked = true;
            rig.Screen.Fail("the screen could not be captured");
            rig.Run(5);
            h.Expect(rig.Failures.Count == 0, "the third failure in a row is not told of while the screen is locked");
            rig.Screen.RefuseNext(1);
            rig.ScreenLock.Locked = false;
            rig.Run(1);
            h.Equal(rig.Failures.Count, 1, "and the next is, once it is unlocked and there is something to record");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.ScreenLock.Locked = true;
            rig.Run(60);
            rig.ScreenLock.Locked = false;
            for (int i = 0; i < 8; i++)
            {
                rig.Now += 1_000;
                rig.Service.Tick();
            }

            h.Expect(rig.Screen.Starts.Count == 1 && rig.Failures.Count == 0, "a capture that brought nothing behind a lock is left alone there, and has its ten seconds from the unlock");
        }

        var clock = new TestClock();
        var notes = new List<string>();
        long at = 0;
        using (var service = new ScreenRecording(new FakeRecordedScreen(() => at), new RecordingSurroundings
        {
            StillHeld = _ => true,
            BannerShows = () => true,
            Send = _ => true,
            Failed = (_, _, _) => { },
            Note = notes.Add,
            MainDisplay = () => at == 0 ? "1" : throw new InvalidOperationException(),
            Clock = () => at,
        }, clock))
        {
            service.Keep(RecordingWire.Keep(RecorderRig.Read(RecordingOrders.Keep()))!);
            at = 60_000;
            clock.Advance(TimeSpan.FromSeconds(1));
            h.Expect(notes.Exists(line => line.EndsWith("could not be made (InvalidOperationException)", StringComparison.Ordinal)), "a look that throws is written down and does not end the agent");
        }
    }

    private static void Guard(Harness h)
    {
        h.Section("a driver that crashes the agent while it records does not do it twice (W59-S2-AC6, ADR-0120)");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-recording-guard-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, "screen-recording-running");
        const int accessViolation = unchecked((int)0xC0000005), ourOwn = unchecked((int)0xE0434352);
        try
        {
            var clock = new TestClock();
            RecordingGuard Next(int? lastExit, string version = "0.1.6") => new(path, version, lastExit, clock);

            RecordingGuard first = Next(null);
            h.Expect(first.Began(), "the note is written before a driver is asked");
            h.Equal(Rows.Of(File.ReadAllLines(path)), "0.1.6, running, 0, 0", "while it records a file says so: a version, a word, a number and a time, and nothing else");
            first.Ended();
            h.Expect(first.Never is null && !File.Exists(path), "an end that came as it should takes the file away");

            _ = Next(null).Began();
            h.Equal(Next(accessViolation).Never, RecordingGuard.NotAgain, "an agent that crashed while it recorded: this version does not try it again");
            h.Equal(Next(null).Never, RecordingGuard.NotAgain, "nor after the next start of the computer");
            clock.Advance(TimeSpan.FromDays(30));
            h.Equal(Next(null).Never, RecordingGuard.NotAgain, "nor a month later");
            h.Expect(Next(null, "0.1.7").Never is null, "a new version may");

            File.Delete(path);
            _ = Next(null).Began();
            h.Expect(Next(null).Never is null, "a power cut while it recorded is no driver's fault");
            _ = Next(null).Began();
            h.Expect(Next(ourOwn).Never is null, "nor is an error of the agent's own, twice in a row now");
            _ = Next(null).Began();
            h.Equal(Next(null).Never, RecordingGuard.NotAgain, "three ends in a row that nobody can explain are");
            clock.Advance(TimeSpan.FromHours(23));
            h.Equal(Next(ExitCodes.Clean).Never, RecordingGuard.NotAgain, "for a day");
            clock.Advance(TimeSpan.FromHours(2));
            h.Expect(Next(ExitCodes.Clean).Never is null && !File.Exists(path), "and not for good: whoever ended the program three times has not switched the recording off");
            for (int day = 0; day < 4; day++)
            {
                _ = Next(null).Began();
                clock.Advance(TimeSpan.FromHours(25));
            }

            h.Expect(Next(null).Never is null, "nor does a power cut a day ever come to three");

            File.Delete(path);
            _ = Next(null).Began();
            RecordingGuard second = Next(null);
            _ = second.Began();
            second.Ended();
            _ = Next(null).Began();
            _ = Next(null).Began();
            h.Expect(Next(null).Never is null, "and one that ended as it should between them begins the count again");

            File.Delete(path);
            foreach (int planned in new[] { ExitCodes.Clean, ExitCodes.SessionEnded, ExitCodes.Updated, ExitCodes.Clean })
            {
                _ = Next(null).Began();
                h.Expect(Next(planned).Never is null, $"nor is an end of the agent's own choosing ({planned}) whose driver had not let go in time ever counted");
            }

            File.Delete(path);
            _ = Next(null).Began();
            Next(null).Ended();
            h.Expect(Next(accessViolation).Never is null, "a crash while nothing was recorded says nothing about recording");

            _ = Directory.CreateDirectory(folder);
            File.WriteAllText(path, "nonsense");
            h.Expect(Next(accessViolation).Never is null, "a file that is not one of ours costs nothing");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        h.Expect(RecordingGuard.IsCrash(accessViolation) && RecordingGuard.IsCrash(unchecked((int)0xC0000409)) && !RecordingGuard.IsCrash(ourOwn) && !RecordingGuard.IsCrash(0) && !RecordingGuard.IsCrash(1) && !RecordingGuard.IsCrash(null), "a crash is one of Windows' own error codes, never 1, which is Task Manager's, nor the runtime's own");
    }
}
