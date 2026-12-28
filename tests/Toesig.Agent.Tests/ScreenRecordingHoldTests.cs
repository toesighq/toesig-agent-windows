using System.Globalization;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Video;
using Toesig.Agent.Core.Video.Windows;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S2-AC1) @ac(W59-S2-AC2) @ac(W59-S2-AC5) What is held of the screen, as the macOS agent's tests hold it (ADR-0111, ADR-0120): the last
/// five minutes, whole keyframe groups at a time and no more than may be; nothing from behind a locked screen or from a screen without its
/// banner; all of it let go of when the membership ends, whoever forgot to say so; and in memory that Windows was asked about.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenRecordingHoldTests
{
    public static void Run(Harness h)
    {
        FiveMinutes(h);
        Bounded(h);
        Undecodable(h);
        Locked(h);
        LetGo(h);
        Banner(h);
        Unheld(h);
        Memory(h);
    }

    private static void FiveMinutes(Harness h)
    {
        h.Section("the last five minutes are held, whole groups at a time (W59-S2-AC1)");
        using var rig = new RecorderRig();
        rig.Keep();
        h.Equal(Rows.Of(rig.Screen.Starts), Rows.Of([new RecordingLimits(1920, 10, 800_000, 10)]), "the server's order starts one capture, at the size, rate and keyframes it asked for");
        rig.Run(120);
        h.Equal(rig.Service.Holding.Pictures, 240, "after two minutes all of them are held");
        rig.Run(580);

        // Over twenty seconds, because what is held is let go of ten seconds at a time.
        var spans = new List<long>();
        for (int i = 0; i < 20; i++)
        {
            rig.Run(1);
            spans.Add(rig.Service.Holding.SpanMs);
        }

        int held = rig.Service.Holding.Pictures;
        h.Expect(spans.Min() >= 299_000 && spans.Max() <= 311_000, $"after twelve, never less than the last five, and no more than the rest of the group they begin in ({spans.Min()} to {spans.Max()} ms)");
        rig.Keep();
        h.Expect(rig.Screen.Starts.Count == 1 && rig.Service.Holding.Pictures == held, "the same order again, as every connection brings it, starts nothing again and loses nothing");
        rig.Keep(RecordingOrders.Keep(maxWidth: 1280));
        h.Expect(rig.Screen.Starts.Count == 2 && rig.Screen.Starts[^1].MaxWidth == 1280 && rig.Service.Holding.Pictures == held, "another size begins the capture again with it, and still loses nothing");
        h.Expect(rig.Sent.Count == 0, "none of it is sent: nobody has flagged");
    }

    private static void Bounded(Harness h)
    {
        h.Section("no more is held than may be, and what is left begins at a keyframe (W59-S2-AC1)");

        // Two pictures a second of 40 KB: 24 MB in five minutes, where 8 may be held.
        using (var rig = new RecorderRig())
        {
            rig.Keep(RecordingOrders.Keep(maxKeptBytes: 8_388_608));
            int most = 0, asked = rig.Screen.KeyframesAsked;
            for (int i = 0; i < 300; i++)
            {
                rig.Run(1, bytes: 40_000);
                most = Math.Max(most, rig.Service.Holding.Bytes);
            }

            h.Equal(rig.Screen.KeyframesAsked, asked, "letting go of the oldest never costs a keyframe: the group being added to stays");
            h.Expect(most is <= 8_388_608 and > 7_000_000, $"never more bytes than may be held, and nearly all of them ({most})");
            rig.Start();
            h.Expect(rig.Pictures[0].IsKeyframe, "what is left begins at a keyframe");
            rig.AcknowledgeAll();
            h.Expect(Rows.Unbroken([.. rig.Pictures.Select(p => p.Number)]), "and has no hole in it: only the oldest was let go of");
        }

        // No keyframe for longer than may be held: the one group is let go of, and the encoder is asked to begin another.
        using (var rig = new RecorderRig())
        {
            rig.Keep(RecordingOrders.Keep(maxKeptBytes: 1_048_576));
            _ = rig.Screen.Picture(1000);
            int asked = rig.Screen.KeyframesAsked;
            for (int i = 0; i < 30; i++)
            {
                rig.Now += 100;
                _ = rig.Screen.Picture(40_000, keyframe: false);
            }

            h.Expect(rig.Service.Holding.Bytes <= 1_048_576, "a group larger than everything that may be held is let go of");
            h.Expect(rig.Screen.KeyframesAsked > asked, "and a keyframe asked for, without which nothing more could be kept");
            rig.Now += 100;
            _ = rig.Screen.Picture();
            h.Equal(rig.Service.Holding.Pictures, 1, "which begins again");
        }
    }

    private static void Undecodable(Harness h)
    {
        h.Section("a picture that nobody could decode, or that no message could carry, is not kept (W59-S2-AC1)");
        using var rig = new RecorderRig();
        rig.Keep();
        _ = rig.Screen.Picture(keyframe: false);
        h.Equal(rig.Service.Holding.Pictures, 0, "one that needs a keyframe nobody has is not kept");
        rig.Now += 100;
        _ = rig.Screen.Picture();
        h.Equal(rig.Service.Holding.Pictures, 1, "the keyframe is");
        rig.Now += 100;
        _ = rig.Screen.Picture(RecordingChunk.LargestPicture + 100);
        h.Equal(rig.Service.Holding.Pictures, 1, "nor is a picture larger than one message may be");
        int asked = rig.Screen.KeyframesAsked;
        rig.Now += 1_100;
        _ = rig.Screen.Picture(keyframe: false);
        h.Expect(rig.Service.Holding.Pictures == 1 && rig.Screen.KeyframesAsked > asked, "nor what comes after it and depends on it: a keyframe is asked for");
    }

    private static void Locked(Harness h)
    {
        h.Section("nothing is kept while the screen is locked (W59-S2-AC5)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            int before = rig.Service.Holding.Pictures;
            rig.ScreenLock.Locked = true;
            rig.Run(20);
            h.Equal(rig.Service.Holding.Pictures, before, "twenty seconds of a lock screen add nothing");
            int asked = rig.Screen.KeyframesAsked;
            rig.ScreenLock.Locked = false;
            rig.Now += 500;
            _ = rig.Screen.Picture(keyframe: false);
            h.Equal(rig.Service.Holding.Pictures, before, "nor does the first after it, which needs one that was not kept");
            h.Equal(rig.Screen.KeyframesAsked, asked + 1, "the encoder is asked for one that needs none");
            rig.Run(5);
            h.Equal(rig.Service.Holding.Pictures, before + 10, "and from that one on everything is kept");
            rig.Start();
            rig.Run(3, acknowledging: true);
            IReadOnlyList<ReadPicture> sent = rig.Pictures;
            (ReadPicture From, ReadPicture To) gap = sent.Zip(sent.Skip(1)).MaxBy(pair => pair.Second.AtMs - pair.First.AtMs);
            h.Expect(gap.To.AtMs - gap.From.AtMs >= 20_000 && gap.To.IsKeyframe, $"what is sent says so by its times, {gap.To.AtMs - gap.From.AtMs} ms with nothing in them, and begins again at a keyframe");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            rig.ScreenLock.Locked = true;
            rig.Run(290);
            h.Expect(rig.Service.Holding.Pictures > 0, "what came before the lock is held for its five minutes");
            rig.Run(20);
            h.Equal(rig.Service.Holding.Pictures, 0, "and no longer, although nothing has come after it");
            rig.Start();
            h.Expect(rig.Pictures.Count == 0 && rig.Chunks.All(chunk => chunk is not null), "a flag then is sent nothing from before the lock");
            rig.ScreenLock.Locked = false;
            rig.Run(5);
            h.Expect(rig.Service.Holding.Pictures is >= 5 and <= 12, $"what comes after the lock is held as before ({rig.Service.Holding.Pictures} pictures)");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            rig.Start();
            rig.ScreenLock.Locked = true;
            rig.Run(400);
            h.Expect(rig.Service.Holding.Pictures >= 120, $"with a flag open they are held until they are safe ({rig.Service.Holding.Pictures} pictures)");
        }

        // A lid closed for an hour: no look has passed when the first picture comes, and it is no keyframe.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            int asked = rig.Screen.KeyframesAsked;
            rig.Now += 3_600_000;
            _ = rig.Screen.Picture(keyframe: false);
            h.Expect(rig.Service.Holding.Pictures == 0 && rig.Screen.KeyframesAsked == asked + 1, "pictures from before an hour's sleep are not gone on from: a keyframe is asked for");
            rig.Now += 100;
            _ = rig.Screen.Picture();
            h.Equal(rig.Service.Holding.Pictures, 1, "and what is held begins again with it");
        }
    }

    private static void LetGo(Harness h)
    {
        h.Section("what is let go of is all of it, and is said in the log in counts and times only (W59-S2-AC2)");
        foreach ((string why, Action<RecorderRig> end) in new (string, Action<RecorderRig>)[]
        {
            ("release", rig => _ = rig.Service.LetGo("release")),
            ("the student was admitted to another room", rig => rig.Service.Admitted(RecordingOrders.Another)),
            ("this computer no longer holds the membership", rig =>
            {
                rig.Held.Clear();
                rig.Service.Tick();
            }),
            ("the agent ends", rig => rig.Service.Dispose()),
        })
        {
            using var rig = new RecorderRig();
            rig.Keep();

            // 41 pictures, the first at half a second and the last at twenty and a half; the live run reads this line.
            rig.Run(20);
            rig.Now += 500;
            _ = rig.Screen.Picture();
            RecordingHeld held = rig.Service.Holding;
            h.Expect(held is { Pictures: 41, SpanMs: 20_000 } && held.Bytes > 41 * 200, "forty-one pictures over twenty seconds are held");
            end(rig);
            h.Equal(rig.Notes[^1], string.Create(CultureInfo.InvariantCulture, $"let go of the screen that was held: {why} (41 pictures, {held.Bytes} bytes, 20 seconds)"), $"{why}: how much, in whole numbers");
            h.Expect(rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0) && rig.Service.Ring.Memory is null && !rig.Screen.IsRunning, $"{why}: nothing is held, its memory is Windows' again and the capture is closed");
            _ = rig.Screen.Picture();
            h.Equal(rig.Service.Holding.Pictures, 0, $"{why}: and a picture that was still being encoded is not kept");
            int said = rig.Notes.Count;
            _ = rig.Service.LetGo("again");
            h.Equal(rig.Notes.Count, said, $"{why}: a second end, with nothing held, says nothing");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Screen.ClosesInTime = false;
            h.Expect(!rig.Service.LetGo("release") && rig.Service.Holding.Pictures == 0, "a capture that has not closed in time is said, with nothing held all the same");
            h.Equal(rig.Notes[^1], "let go of the screen that was held: release (0 pictures, 0 bytes, 0 seconds)", "with no picture yet, none");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.Service.Admitted(RecordingOrders.Membership);
            h.Expect(rig.Service.Holding.Pictures == 10 && rig.Screen.IsRunning, "the same admission again, as a reconnect may bring it, loses nothing");
        }
    }

    private static void Banner(Harness h)
    {
        h.Section("nothing is kept that was on the screen while the banner was not (CLAUDE.md section 8, W59-S2-AC2)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(20);
            int held = rig.Service.Holding.Pictures;
            rig.Banner = false;
            _ = rig.Screen.Picture(keyframe: true);
            h.Equal(rig.Service.Holding.Pictures, held, "the first picture after the banner went is not kept");
            rig.Service.Tick();
            h.Expect(!rig.Screen.IsRunning && rig.Service.Holding.Pictures == held, "within a second the capture is closed, with what was taken under the banner still held");
            int starts = rig.Screen.Starts.Count;
            rig.Start();
            h.Expect(rig.Sent.Count == 0 && rig.Service.Holding.Recordings == 0, "a flag raised without it sends nothing");
            h.Expect(rig.Failures[^1] is { Detail: "the banner that tells the student is not showing" } last && last.Recording == RecordingOrders.Recording, "the teacher is told for that recording, and why");
            rig.Stop(RecordingOrders.Stop());
            h.Expect(rig.Chunks is [{ Last: true, Pictures.Count: 0 }], "and its stop is answered with an empty last chunk");
            int told = rig.Failures.Count;
            rig.Run(30);
            h.Equal(rig.Screen.Starts.Count, starts, "no capture is opened while it is away");
            h.Equal(Rows.Of(rig.Failures.Skip(told).Select(f => f.Detail)), ScreenRecording.BannerGone, "a teacher is told once that it stays away");
            rig.Banner = true;
            rig.Run(60);
            h.Expect(rig.Screen.IsRunning && rig.Service.Holding.Pictures > held + 60, "and when it is back the screen is kept again");
        }

        // Back before anybody looked: what comes next cannot be decoded without what was not kept.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            int held = rig.Service.Holding.Pictures;
            rig.Banner = false;
            _ = rig.Screen.Picture(keyframe: false);
            rig.Banner = true;
            _ = rig.Screen.Picture(keyframe: false);
            h.Equal(rig.Service.Holding.Pictures, held, "nor is one that needs it, though the banner is back");
            rig.Now += 100;
            _ = rig.Screen.Picture();
            h.Equal(rig.Service.Holding.Pictures, held + 1, "and the keyframe that was asked for is");
        }

        // A recording that is being sent, and asked for again on the same connection without the banner.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(20);
            rig.Start();
            int sent = rig.Sent.Count;
            rig.Banner = false;
            rig.Start(RecordingOrders.Start(elapsedMs: 1_000, firstSequence: 100_000));
            h.Expect(rig.Sent.Count == sent && rig.Service.Holding.Recordings == 0, "one asked for again without the banner is not gone on with");
            rig.Stop(RecordingOrders.Stop(endMs: 1_000));
            h.Equal(Rows.Of(rig.Sent.Skip(sent).Select(c => c.Sequence)), "100000", "and is settled by one chunk under the new number");
        }

        using (var rig = new RecorderRig { Banner = false })
        {
            rig.Keep();
            h.Expect(rig.Screen.Starts.Count == 0, "with no banner the capture is not opened at all");
        }
    }

    private static void Unheld(Harness h)
    {
        h.Section("nothing is held for a membership this computer does not hold, whoever forgot to say so (W59-S2-AC2)");
        using (var rig = new RecorderRig())
        {
            rig.Keep(RecordingOrders.Keep(RecordingOrders.Another.ToString("D")));
            h.Equal(rig.Screen.Starts.Count, 0, "an order for a membership this computer does not hold starts nothing");
            rig.Keep();
            rig.Run(10);
            rig.Held.Clear();
            rig.Now += 500;
            _ = rig.Screen.Picture();
            h.Expect(rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0) && !rig.Screen.IsRunning, "the next picture lets go of it all, and the capture is stopped");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start();
            int sent = rig.Sent.Count;
            rig.Held.Clear();
            rig.Ack(0);
            h.Expect(rig.Sent.Count == sent && rig.Service.Holding.Pictures == 0, "and not one more chunk goes: that is asked before each of them too");
        }

        using (var rig = new RecorderRig(never: RecordingGuard.NotAgain))
        {
            rig.Keep();
            rig.Start(RecordingOrders.Start(firstSequence: 100_000));
            h.Expect(rig.Screen.Starts.Count == 0 && rig.Sent.Count == 0, "on a computer where recording crashed this version, no capture is opened (W59-S2-AC6)");
            h.Equal(Rows.Of(rig.Failures.Select(f => $"{f.Recording}: {f.Detail}")), $": {RecordingGuard.NotAgain}, {RecordingOrders.Recording}: {RecordingGuard.NotAgain}", "a teacher is told why, at the order and at a flag");
            rig.Stop(RecordingOrders.Stop());
            h.Expect(rig.Chunks is [{ Last: true, Pictures.Count: 0 }] && rig.Sent[0].Sequence == 100_000, "and the flag's stop is settled at once");
        }
    }

    private static void Memory(Harness h)
    {
        h.Section("what is held is in memory Windows does not write to its page file, and is cleared as it is let go of (W59-S2-AC1, ADR-0120)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            h.Expect(rig.Service.Ring.Memory is null, "no memory is taken for it before the first picture");
            rig.Run(300, bytes: 48_000);
            LockedMemory memory = rig.Service.Ring.Memory!;
            int[] taken = [.. Enumerable.Range(0, memory.Bytes / LockedMemory.BlockBytes).Where(memory.IsLocked)];
            h.Expect(rig.Service.Holding.Bytes > 28_000_000 && taken.Length == memory.Taken && (long)taken.Length * LockedMemory.BlockBytes >= rig.Service.Holding.Bytes, $"Windows itself says that every one of the {memory.Taken} blocks that hold {rig.Service.Holding.Bytes} bytes is locked into memory");
            h.Expect(memory.LeftOutOfReports, "and all of it is left out of any report Windows makes of a crash");
            h.Expect(rig.Screen.LastNumber >= 300 && rig.Screen.LeftInMemory == 0, "and nothing of a picture stays in the ordinary memory the encoder handed it over in");
        }

        using (var memory = new LockedMemory(2))
        {
            int first = memory.Take()!.Value;
            memory.Block(first).Fill(0xA5);
            memory.GiveBack(first);
            h.Expect(!memory.IsLocked(first) && memory.Taken == 0, "a block that is given back is no longer locked, or there at all");
            int again = memory.Take()!.Value;
            h.Expect(again == first && !memory.Block(again).ContainsAnyExcept((byte)0), "and the same addresses, taken again, hold nothing of it");
            h.Expect(memory.Take() is not null && memory.Take() is null, "no more blocks are given out than there are");
        }

        using (var ring = new RecordingRing())
        {
            byte[] picture = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];
            h.Expect(ring.Add(5, true, picture, 1_048_576) && ring.Add(5, false, picture.AsSpan(0, 70_001), 1_048_576), "pictures larger than one block are held");
            RecordingPlace place = ring.FirstKeyframe(0);
            HeldPicture first = ring.At(ref place)!.Value;
            byte[] read = new byte[first.Length];
            first.CopyTo(read);
            place = place with { Picture = 1 };
            HeldPicture second = ring.At(ref place)!.Value;
            byte[] readSecond = new byte[second.Length];
            second.CopyTo(readSecond);
            h.Expect(read.AsSpan().SequenceEqual(picture) && readSecond.AsSpan().SequenceEqual(picture.AsSpan(0, 70_001)), "and are the same bytes when they are read, over the ends of their blocks");
            h.Expect(second.At == 6, "two pictures of one moment are a millisecond apart: the server refuses a chunk whose times do not rise");
        }
    }
}
