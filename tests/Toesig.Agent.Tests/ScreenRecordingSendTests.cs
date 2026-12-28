using System.Runtime.Versioning;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S2-AC3) @ac(W59-S2-AC4) What is sent of the held screen, as the macOS agent's tests hold it (ADR-0111): a flag sends what is held,
/// oldest first, and goes on; a stop sends what came before it and the last chunk says so; at most two chunks are on their way for all
/// recordings together; what the server has taken is held until it is stored; and a link that drops loses nothing that is held.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenRecordingSendTests
{
    private static readonly Guid _one = RecordingOrders.Recording, _two = RecordingOrders.Second, _three = RecordingOrders.Third;

    public static void Run(Harness h)
    {
        Flagged(h);
        Stopped(h);
        BegunAgain(h);
        StoppedAway(h);
        TakesNoMore(h);
        Refused(h);
        Window(h);
        Safe(h);
        Several(h);
        LinkDrops(h);
    }

    private static string Id(Guid recording) => recording.ToString("D");

    private static string Whose(RecorderRig rig) => string.Concat(rig.Sent.Select(sent => sent.Recording == _one ? '1' : sent.Recording == _two ? '2' : '3'));

    private static string Numbers(RecorderRig rig, int from = 0) => Rows.Of(rig.Sent.Skip(from).Select(sent => sent.Sequence));

    private static void Flagged(Harness h)
    {
        h.Section("a flag sends what is held, oldest first, and goes on (W59-S2-AC3)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(420, bytes: 3_000);
            int flag = rig.Screen.LastNumber;

            // The server flagged 200 ms ago.
            rig.Start(RecordingOrders.Start(elapsedMs: 200));
            h.Equal(Numbers(rig), "0, 1", "two chunks are on their way, numbered from 0, and no more until one is taken");
            h.Expect(rig.Chunks.All(chunk => chunk is { Last: false } && chunk.Recording == _one), "each says whose it is, and not that it is the last");
            h.Expect(rig.Sent.All(sent => sent.Payload.Length <= 131_072) && rig.Sent[0].Payload.Length > 120_000, "and is no larger than the contract aims for, nor much smaller with this much waiting");
            h.Expect(rig.Sent[0] is { BeginsWithKeyframe: true, Connection: 1 } first && first.Membership == RecordingOrders.Membership, "the first begins at a keyframe and says so to the envelope");
            rig.Ack(0);
            h.Equal(rig.Sent.Count, 3, "one taken, one more is sent");
            rig.Ack(9);
            h.Equal(rig.Sent.Count, 3, "an acknowledgement of one that was never sent is worth nothing");
            rig.AcknowledgeAll();
            h.Expect(rig.Pictures[0] is { IsKeyframe: true, AtMs: >= -305_000 and <= -295_000 }, $"the first picture is a keyframe from five minutes before the flag ({rig.Pictures[0].AtMs} ms)");
            rig.Run(30, bytes: 3_000, acknowledging: true);
            IReadOnlyList<ReadPicture> all = rig.Pictures;
            h.Expect(all[^1].Number > flag && Rows.Unbroken([.. all.Select(p => p.Number)]), "and it goes on after the flag, every picture once and in order, none left out");
            h.Expect(all[^1].AtMs > 27_000, $"to within two seconds of now ({all[^1].AtMs} of 30,200 ms)");
            h.Equal(all.First(p => p.Number == flag).AtMs, 200, "times count from the flag, not from when this computer heard of it");
        }

        // A quiet screen: a few hundred bytes a second, which never fill a chunk.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Start();
            rig.Run(20, perSecond: 1, acknowledging: true);
            h.Equal(rig.Sent.Count, 6, "a quiet screen is sent every three seconds, not held back until a chunk is full");
        }
    }

    private static void Stopped(Harness h)
    {
        h.Section("a stop sends what came before it, and the last chunk says so (W59-S2-AC3)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            rig.Start();
            rig.Run(10, acknowledging: true);
            rig.WireOpen = false;
            rig.Run(10);
            rig.WireOpen = true;
            rig.Stop(RecordingOrders.Stop(endMs: 15_000));
            rig.Run(3, acknowledging: true);
            h.Expect(rig.Chunks[^1]!.Last && rig.Chunks.Count(chunk => chunk!.Last) == 1, "the last chunk says it is the last, and only that one");
            h.Equal(rig.Pictures.Max(p => p.AtMs), 15_000, "with everything up to the stop and nothing after it");
            h.Equal(Rows.Of(rig.Pictures.Select(p => p.Number)), Rows.Of(Enumerable.Range(1, (60 + 15) * 2)), "none of it left out");
            h.Equal(rig.Service.Holding.Recordings, 0, "once it is taken there is nothing more to send");
            int sent = rig.Sent.Count;
            rig.Run(10, acknowledging: true);
            h.Expect(rig.Sent.Count == sent && rig.Service.Holding.Pictures > 0, "and nothing more is, while the screen goes on being held for the next flag");
            rig.Start(RecordingOrders.Start(Id(_two)));
            h.Expect(rig.Sent[^1].Recording == _two, "which sends it again, for the other recording");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(20);
            rig.Start();
            rig.Run(4, acknowledging: true);
            rig.ScreenLock.Locked = true;
            rig.Run(10, acknowledging: true);
            rig.Stop(RecordingOrders.Stop(endMs: 14_000));
            rig.Run(2, acknowledging: true);
            h.Expect(rig.Chunks[^1] is { Last: true, Pictures.Count: 0 }, "with nothing left to bring, the last chunk is an empty one that says it is the last");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Start(RecordingOrders.Start(maxSeconds: 30));
            rig.Run(60, acknowledging: true);
            h.Expect(rig.Chunks[^1]!.Last && rig.Pictures.Max(p => p.AtMs) == 30_000 && rig.Service.Holding.Recordings == 0, "a stop that never comes: its own limit ends it, at the time the server gave it");
            rig.Stop(RecordingOrders.Stop(endMs: 5_000));
            h.Expect(rig.Noted("which this computer does not have"), "a stop that comes after that is said in the log, and does nothing");
        }

        // The start took 800 ms to arrive and the stop none: by this computer's count the end is still to come.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(10);
            rig.Start();
            rig.Run(5, perSecond: 10, acknowledging: true);
            rig.Stop(RecordingOrders.Stop(endMs: 5_700));
            h.Expect(!rig.Chunks[^1]!.Last, "a stop a moment ahead of this computer's count waits for the pictures that belong to it");
            rig.Run(2, perSecond: 10, acknowledging: true);
            h.Expect(rig.Pictures.Max(p => p.AtMs) == 5_700 && rig.Chunks[^1]!.Last, "and they are sent, to the end of it, with the last chunk saying so");
        }

        // Keyframes of a dense screen, each larger than a chunk aims for.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5, bytes: 60_000);
            for (int i = 0; i < 2; i++)
            {
                rig.Now += 100;
                _ = rig.Screen.Picture(300_000);
            }

            rig.Start();
            rig.Run(3, acknowledging: true);
            int last = rig.Screen.LastNumber;
            rig.Stop(RecordingOrders.Stop(endMs: 3_000));
            rig.Run(1, acknowledging: true);
            h.Expect(rig.Chunks.All(chunk => chunk is not null && (chunk.Pictures.Count == 1 || chunk.Pictures.All(p => p.Bytes <= 131_072))), "pictures larger than a chunk aims for are sent, each alone in its own");
            h.Equal(Rows.Of(rig.Pictures.Select(p => p.Number)), Rows.Of(Enumerable.Range(1, last)), "and none left out");
        }
    }

    private static void BegunAgain(Harness h)
    {
        h.Section("a start on the same connection begins again, under the numbers it names (W59-S2-AC3, W59-S2-AC4)");

        // The server lost its place: neither of the two on their way is ever acknowledged.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start(RecordingOrders.Start(firstSequence: 100_000));
            h.Equal(Numbers(rig), "100000, 100001", "chunks are numbered from the number the start names");
            ReadPicture[] keyframes = [.. rig.Pictures.Where(p => p.IsKeyframe)];
            h.Equal(keyframes.Length, 2, "two keyframes are among them");
            rig.Run(5, bytes: 8_000);
            h.Equal(rig.Sent.Count, 2, "with no acknowledgement it stands still");
            rig.Start(RecordingOrders.Start(fromMs: keyframes[0].AtMs + 1, firstSequence: 200_000));
            h.Equal(Numbers(rig, 2), "200000, 200001", "asked again it begins again, two chunks and no more, from the new number");
            h.Equal(rig.PicturesFrom(2)[0], keyframes[1], "at the first keyframe at the time it names or later, by the times that were counted from the first");
            rig.Ack(100_001);
            rig.Ack(100_000);
            h.Equal(rig.Sent.Count, 4, "a late acknowledgement under the old numbers sends nothing");
            rig.Ack(200_000);
            h.Equal(rig.Sent[^1].Sequence, 200_002u, "one under the new does");
            rig.AcknowledgeAll();
            int[] numbers = [.. rig.PicturesFrom(2).Select(p => p.Number)];
            h.Expect(numbers[0] == keyframes[1].Number && Rows.Unbroken(numbers), "and all of it comes, with nothing left out");
        }

        // The same once the last chunk had gone: its end stays, and the last chunk says so again.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(20);
            rig.Start();
            rig.Run(5, acknowledging: true);
            rig.Stop(RecordingOrders.Stop(endMs: 4_000));
            rig.Run(5);
            h.Expect(rig.Chunks[^1]!.Last, "the last chunk goes, and is never answered");
            int before = rig.Sent.Count;
            rig.Start(RecordingOrders.Start(firstSequence: 100_000));
            h.Expect(rig.Chunks[^1]!.Last && rig.Sent.Count > before, "asked again, it is sent again to the last");
            h.Equal(Rows.Of(rig.PicturesFrom(before).Select(p => p.Number)), Rows.Of(Enumerable.Range(1, (20 + 4) * 2)), "from the beginning where the server has nothing, to the same end");
            rig.AcknowledgeAll();
            h.Equal(rig.Service.Holding.Recordings, 0, "and it is over once that is taken");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start(RecordingOrders.Start(firstSequence: uint.MaxValue));
            rig.AcknowledgeAll();
            h.Equal(Numbers(rig), "4294967295", "past the last number there is, nothing is sent, and the agent goes on");
            rig.Start(RecordingOrders.Start(firstSequence: 0));
            h.Equal(Numbers(rig, 1), "0, 1", "until it is asked again");
        }
    }

    private static void StoppedAway(Harness h)
    {
        h.Section("a recording that was stopped while the computer was away (W59-S2-AC3)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            rig.Start(RecordingOrders.Start(elapsedMs: 10_000, endMs: 4_000));
            rig.AcknowledgeAll();
            h.Expect(rig.Pictures.Max(p => p.AtMs) == 4_000 && rig.Chunks[^1]!.Last && rig.Service.Holding.Recordings == 0, "the start says where it ended: nothing after that is sent, and the last chunk says so before the stop has come");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60);
            rig.Start();
            rig.Run(5, acknowledging: true);
            rig.Service.LinkDropped();
            rig.Run(30);
            int before = rig.Sent.Count;
            rig.Start(RecordingOrders.Start(elapsedMs: 35_000, fromMs: -500, endMs: 12_000), connection: 2);
            rig.Stop(RecordingOrders.Stop(endMs: 12_000));
            rig.AcknowledgeAll(connection: 2);
            h.Expect(rig.PicturesFrom(before).Max(p => p.AtMs) == 12_000 && rig.Service.Holding.Recordings == 0, "nor of one it had begun to send, and the stop that follows changes nothing");
        }
    }

    private static void TakesNoMore(Harness h)
    {
        h.Section("a stop that waits for the rest, and one from a server that takes nothing more (W59-S2-AC3)");
        foreach (string reason in new[] { "STOPPED", "EXAM_ENDED" })
        {
            using var rig = new RecorderRig();
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start();
            rig.Stop(RecordingOrders.Stop(reason: reason));
            h.Equal(rig.Service.Holding.Recordings, 1, $"{reason}: what came before it is still owed");
            rig.Run(5, bytes: 8_000, acknowledging: true);
            h.Expect(rig.Pictures.Max(p => p.AtMs) == 0 && rig.Chunks[^1]!.Last && rig.Service.Holding.Recordings == 0, $"{reason}: and is sent, up to the end, with a last chunk, and then it is over");
        }

        foreach (string reason in new[] { "REFUSED", "STORAGE_FULL", "TIME_LIMIT" })
        {
            using var rig = new RecorderRig();
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start();
            rig.Start(RecordingOrders.Start(Id(_two)));
            (int held, int sent) = (rig.Service.Holding.Pictures, rig.Sent.Count);
            rig.Stop(RecordingOrders.Stop(reason: reason));
            h.Expect(rig.Service.Holding.Recordings == 1 && rig.Service.Holding.Pictures == held, $"{reason}: the recording is let go of there and then, and not the five minutes");
            h.Expect(rig.Sent.Count > sent && rig.Sent.Skip(sent).All(c => c.Recording == _two), $"{reason}: its places are the other recording's at once");
            rig.Run(5, bytes: 8_000, acknowledging: true);
            h.Expect(!rig.Chunks.Any(c => c!.Recording == _one && c.Last), $"{reason}: and no last chunk of it is sent");
            (int failures, int after) = (rig.Failures.Count, rig.Sent.Count);
            rig.Stop(RecordingOrders.Stop(Id(_three), reason: reason));
            h.Expect(rig.Failures.Count == failures && rig.Sent.Count == after && !rig.Noted("which this computer does not have"), $"{reason}: of a recording this computer does not have it is nothing");
        }
    }

    private static void Refused(Harness h)
    {
        h.Section("a flag this computer could not answer with video is settled at its stop (W59-S2-AC6)");
        using (var rig = new RecorderRig())
        {
            rig.Start(RecordingOrders.Start(firstSequence: 100_000));
            h.Expect(rig.Failures is [{ Detail: "this computer is not keeping its screen" } only] && only.Recording == _one && rig.Sent.Count == 0, "a flag for a screen that is not kept is said to have failed, with no chunk before the stop: the server still counts on another try");
            rig.Stop(RecordingOrders.Stop(membership: RecordingOrders.Another.ToString("D"), endMs: 4_000));
            h.Expect(rig.Sent.Count == 0, "a stop for another membership is not answered");
            rig.Stop(RecordingOrders.Stop(endMs: 4_000));
            h.Expect(Numbers(rig) == "100000" && rig.Chunks[0] is { Last: true, Pictures.Count: 0 } && rig.Sent[0].Connection == 1, "its stop is answered with one chunk, under the number the server waits for: an empty one that says it is the last, on the connection the start came by");
            rig.Stop(RecordingOrders.Stop(endMs: 4_000));
            h.Equal(rig.Sent.Count, 1, "once");
            rig.Start(RecordingOrders.Start(Id(_two)));
            rig.Stop(RecordingOrders.Stop(Id(_two), endMs: 4_000, reason: "REFUSED"));
            rig.Stop(RecordingOrders.Stop(Id(_two), endMs: 4_000));
            h.Equal(rig.Sent.Count, 1, "one the server has ended itself is not answered, nor is anything left of it");
            rig.Start(RecordingOrders.Start(Id(_three)));
            rig.Service.LinkDropped();
            rig.Stop(RecordingOrders.Stop(Id(_three), endMs: 4_000));
            h.Equal(rig.Sent.Count, 1, "nor one from a connection that has gone, whose number nobody waits for");
            rig.Start(RecordingOrders.Start(Id(_three)), connection: 2);
            _ = rig.Service.LetGo("release");
            rig.Stop(RecordingOrders.Stop(Id(_three), endMs: 4_000));
            h.Equal(rig.Sent.Count, 1, "and a release leaves nothing to answer with");
            int told = rig.Failures.Count;
            rig.Start(RecordingOrders.Start(membership: RecordingOrders.Another.ToString("D")));
            h.Equal(rig.Failures.Count, told, "one for a membership this computer does not hold is not answered at all");
        }

        // Refused, and then the screen was kept after all and the server asked again.
        using (var rig = new RecorderRig())
        {
            rig.Start();
            rig.Keep();
            rig.Run(10);
            rig.Start(RecordingOrders.Start(elapsedMs: 10_000, firstSequence: 100_000));
            rig.Stop(RecordingOrders.Stop(endMs: 10_000));
            rig.Run(1, acknowledging: true);
            h.Expect(rig.Sent.All(sent => sent.Sequence >= 100_000) && rig.Pictures.Max(p => p.AtMs) == 10_000 && rig.Chunks.Count(c => c!.Last) == 1 && rig.Service.Holding.Recordings == 0, "a start that is answered after all forgets that one was not: it is sent whole under the new numbers, with one last chunk, and is over");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            for (int number = 1; number <= 7; number++)
            {
                rig.Start(RecordingOrders.Start($"00000000-0000-4000-8000-00000000000{number}", firstSequence: number * 100_000));
            }

            rig.Stop(RecordingOrders.Stop("00000000-0000-4000-8000-000000000007"));
            h.Expect(rig.Sent[^1].Sequence == 700_000 && rig.Chunks[^1] is { Last: true, Pictures.Count: 0 }, "so is one that was a recording too many");
        }

        using (var rig = new RecorderRig())
        {
            string[] ids = [.. Enumerable.Range(10, 40).Select(n => $"00000000-0000-4000-8000-0000000000{n}")];
            foreach (string id in ids)
            {
                rig.Start(RecordingOrders.Start(id));
            }

            foreach (string id in ids)
            {
                rig.Stop(RecordingOrders.Stop(id));
            }

            h.Equal(rig.Sent.Count, ScreenRecording.MostRefused, "a server that never stops asking has no more than thirty-two remembered");
        }
    }

    private static void Window(Harness h)
    {
        h.Section("two chunks on their way for all recordings together, and nothing beside a large one, so a heartbeat waits for no more (W59-S2-AC4)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(60, bytes: 8_000);
            rig.Start();
            rig.Start(RecordingOrders.Start(Id(_two)));
            h.Equal(Whose(rig), "11", "a second flag waits while two chunks of the first are on their way");
            rig.Ack(0);
            h.Equal(Whose(rig), "112", "and has the place that comes free, with two on their way and no more");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep();
            _ = rig.Screen.Picture(300_000);
            rig.Run(40, bytes: 8_000);
            rig.Start();
            h.Equal(rig.Sent.Count, 1, "a picture larger than a chunk aims for is on its way alone");
            rig.Start(RecordingOrders.Start(Id(_two)));
            h.Equal(rig.Sent.Count, 1, "with nothing of another recording beside it either");
            rig.Stop(RecordingOrders.Stop(Id(_two), reason: "REFUSED"));
            rig.Ack(0);
            h.Equal(rig.Sent.Count, 3, "and once it is taken two go again");
        }

        // The small one first.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.Start();
            h.Equal(rig.Sent.Count, 1, "a quiet screen's few pictures are on their way");
            rig.Now += 100;
            _ = rig.Screen.Picture(300_000, keyframe: true);
            rig.Run(5);
            h.Equal(rig.Sent.Count, 1, "and a picture larger than a chunk aims for waits until they are taken");
            rig.Ack(0);
            h.Expect(rig.Sent.Count == 2 && rig.Chunks[^1]!.Pictures is [{ Bytes: > 131_072 }], "then it goes, alone");
            rig.Ack(1);
            h.Equal(rig.Sent.Count, 3, "and what follows it follows");
        }

        // The small one of one recording, and the large one of another.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            _ = rig.Screen.Picture(300_000);
            rig.Run(15);
            rig.Start(RecordingOrders.Start(fromMs: -6_000));
            rig.Start(RecordingOrders.Start(Id(_two)));
            h.Equal(Whose(rig), "1", "one recording's few pictures are on their way, and another's large one waits for them too");
            rig.Ack(0);
            h.Equal(Whose(rig), "12", "and goes when they are taken");
        }

        // The first has more to send after everything that is taken, as it has for minutes on a slow connection.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            _ = rig.Screen.Picture(300_000);
            rig.Run(60, bytes: 8_000);
            rig.Start(RecordingOrders.Start(fromMs: -50_000));
            rig.Start(RecordingOrders.Start(Id(_two)));
            h.Equal(Whose(rig), "11", "one recording has two chunks on their way and many more to send");
            rig.Ack(0);
            rig.Ack(1);
            h.Equal(Whose(rig), "112", "another's large picture goes before any more of them, alone");
            rig.Ack(0, _two);
            h.Equal(Whose(rig), "11212", "and then each has one on its way again");
        }

        // The one whose large picture waits is given up, and holds nobody else up.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            _ = rig.Screen.Picture(300_000);
            rig.Run(60, bytes: 8_000);
            rig.Start(RecordingOrders.Start(fromMs: -50_000));
            rig.Start(RecordingOrders.Start(Id(_two)));
            rig.Ack(0);
            rig.Stop(RecordingOrders.Stop(Id(_two), reason: "REFUSED"));
            h.Equal(Whose(rig), "111", "a recording that is given up waits for no turn");
        }
    }

    private static void Safe(Harness h)
    {
        h.Section("what the server has taken is held until it is safe in the server's store (W59-S2-AC4)");

        // The first minute after a flag, when the oldest of it is five minutes old already.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(330, bytes: 3_000);
            rig.Start();
            ReadPicture first = rig.Pictures[0];
            rig.Run(50, bytes: 3_000, acknowledging: true);
            rig.AcknowledgeAll();
            h.Expect(rig.Pictures[^1].AtMs > 45_000, "all of it has been sent and taken");
            h.Equal(rig.Service.Holding.Pictures, rig.Screen.LastNumber - first.Number + 1, "none of it is let go of, although it is older than five minutes: nothing says that it is stored");

            // The server died with all of that in its memory. The next one has nothing.
            rig.Service.LinkDropped();
            int before = rig.Sent.Count;
            rig.Start(RecordingOrders.Start(elapsedMs: 50_000), connection: 2);
            h.Expect(rig.Sent.Count == before + 2 && rig.PicturesFrom(before)[0] == first, "a server that has nothing asks for it on the next connection, and is sent all of it, from the same first picture");

            rig.AcknowledgeAll(connection: 2);
            ReadPicture stored = rig.Pictures.Where(p => p.IsKeyframe && p.AtMs > first.AtMs).ElementAt(1);
            int Oldest() => rig.Screen.LastNumber - rig.Service.Holding.Pictures + 1;
            rig.Run(3, bytes: 3_000);
            rig.Ack(rig.Sent[^1].Sequence, fromMs: stored.AtMs - 1, connection: 2);
            rig.Service.Tick();
            h.Equal(Oldest(), stored.Number, "once a keyframe of it is stored, what is before that goes, and nothing that is not");
            rig.Run(3, bytes: 3_000);
            h.Equal(Oldest(), stored.Number, "it stays so while the server names no other");

            // A new start on this connection, and an acknowledgement from before it that names a later keyframe.
            rig.Start(RecordingOrders.Start(elapsedMs: 56_000, fromMs: stored.AtMs, firstSequence: 100_000), connection: 2);
            rig.Ack(1, fromMs: 40_000, connection: 2);
            rig.AcknowledgeAll(connection: 2);
            rig.Ack(1, fromMs: 40_000, connection: 2);
            rig.Service.Tick();
            h.Equal(Oldest(), stored.Number, "an acknowledgement under older numbers lets go of nothing, with chunks on their way or without");

            rig.Run(3, bytes: 3_000);
            rig.AcknowledgeAll(connection: 2, fromMs: 40_000);
            rig.Service.Tick();
            h.Expect(rig.Service.Holding.SpanMs is >= 300_000 and <= 310_000, $"and once all of it is stored the five minutes are what is held ({rig.Service.Holding.SpanMs} ms)");
        }

        // A server that says a keyframe is stored which it was never sent.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(330, bytes: 3_000);
            rig.Start();
            rig.Ack(0, fromMs: 1_000_000);
            rig.Run(100, bytes: 3_000);
            rig.AcknowledgeAll();
            h.Expect(Rows.Unbroken([.. rig.Pictures.Select(p => p.Number)]), "what has not been sent is held whatever the server says is stored");
        }

        using (var rig = new RecorderRig())
        {
            rig.Keep(RecordingOrders.Keep(maxKeptBytes: 2_097_152));
            rig.Run(30, bytes: 10_000);
            rig.Start();
            rig.Run(200, bytes: 10_000, acknowledging: true);
            h.Expect(rig.Service.Holding.Bytes <= 2_097_152, $"for a server that never says it is stored no more is held than may be ({rig.Service.Holding.Bytes})");
        }
    }

    private static void Several(Harness h)
    {
        h.Section("two recordings and a third (W59-S2-AC3)");
        using var rig = new RecorderRig();
        rig.Keep();
        rig.Run(60, bytes: 8_000);
        rig.Start();
        rig.AcknowledgeAll();
        h.Equal(rig.Pictures.Select(p => p.Number).Distinct().Count(), rig.Pictures.Count, "nothing is sent twice");
        rig.Start(RecordingOrders.Start(Id(_two)));
        rig.Start(RecordingOrders.Start(Id(_three)));
        h.Expect(rig.Service.Holding.Recordings == 3 && !Whose(rig).Contains('3', StringComparison.Ordinal), "three are asked for, and two are sent at a time");
        rig.Stop(RecordingOrders.Stop(endMs: 1_000));
        rig.Stop(RecordingOrders.Stop(Id(_two), endMs: 1_000));
        rig.Run(5, bytes: 8_000, acknowledging: true);
        h.Expect(Whose(rig).Contains('3', StringComparison.Ordinal), "the third has its turn when one of them is over");
        for (int number = 1; number <= 6; number++)
        {
            rig.Start(RecordingOrders.Start($"00000000-0000-4000-8000-00000000000{number}"));
        }

        h.Expect(rig.Service.Holding.Recordings == ScreenRecording.MostRecordings && rig.Failures.Exists(f => f.Detail.Contains("too many recordings", StringComparison.Ordinal)), "a server that never stops asking is given no more than six, and told so for the one after them");
    }

    private static void LinkDrops(Harness h)
    {
        h.Section("a chunk that is being handed over as everything is let go of counts as handed over before it (W59-S2-AC2)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(30);
            long before = rig.Service.TimesLetGo, during = -1;
            Task<bool>? letGo = null;
            rig.Taking = () =>
            {
                if (letGo is null)
                {
                    letGo = Task.Run(() => rig.Service.LetGo("a test"));
                    Thread.Sleep(100);
                    during = rig.Service.TimesLetGo;
                }
            };
            rig.Start();
            h.Expect(letGo is not null && letGo.Wait(TimeSpan.FromSeconds(5)) && during == before && rig.Service.TimesLetGo == before + 1, "it is told apart from what is handed over afterwards, so it is not sent when its turn comes");
        }

        h.Section("a link that drops loses nothing that is held (W59-S2-AC4)");
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(300, bytes: 3_000);
            rig.Start();
            for (int sequence = 0; sequence < 4; sequence++)
            {
                rig.Ack(sequence);
            }

            ReadPicture lastKeyframe = rig.Pictures.Last(p => p.IsKeyframe);
            int heldBefore = rig.Service.Holding.Pictures;
            rig.Service.LinkDropped();
            rig.WireOpen = false;

            // Four minutes without a link: older than the five minutes by now, and still owed.
            rig.Run(240, bytes: 3_000);
            int sentBefore = rig.Sent.Count;
            h.Expect(rig.Service.Holding.Pictures >= rig.Screen.LastNumber - lastKeyframe.Number && rig.Service.Holding.Pictures > heldBefore + 250, $"what is owed is held past the five minutes ({rig.Service.Holding.Pictures} pictures, where five minutes are 600)");
            rig.WireOpen = true;
            rig.Run(2, bytes: 3_000);
            h.Equal(rig.Sent.Count, sentBefore, "nothing is sent on the new link before the server asks");

            // The server has the first keyframes; it says which was the last, and a count that is two seconds out.
            rig.Start(RecordingOrders.Start(elapsedMs: 244_000, fromMs: lastKeyframe.AtMs), connection: 2);
            h.Expect(Numbers(rig, sentBefore) == "0, 1" && rig.Sent.Skip(sentBefore).All(sent => sent.Connection == 2), "numbered from 0 again, on the new connection");
            h.Equal(rig.PicturesFrom(sentBefore)[0].AtMs, lastKeyframe.AtMs, "from the keyframe the server named, by the times it was counting");
            rig.Ack(0, connection: 1);
            h.Equal(rig.Sent.Count, sentBefore + 2, "an acknowledgement from the old connection counts for nothing on the new one");
            for (int had = 0; had != rig.Sent.Count;)
            {
                had = rig.Sent.Count;
                rig.Ack(rig.Sent[^1].Sequence, connection: 2);
            }

            int[] numbers = [.. rig.PicturesFrom(sentBefore).Select(p => p.Number)];
            h.Expect(Rows.Unbroken(numbers) && numbers[^1] >= rig.Screen.LastNumber - 6, "and everything since, to now, with nothing left out");
        }

        // The same with more owed than may be held: the oldest goes, and what is sent goes on at a keyframe.
        using (var rig = new RecorderRig())
        {
            rig.Keep(RecordingOrders.Keep(maxKeptBytes: 2_097_152));
            rig.Run(30, bytes: 10_000);
            rig.Start();
            rig.Run(200, bytes: 10_000);
            h.Expect(rig.Service.Holding.Bytes <= 2_097_152, $"what is owed is held within the bytes that may be ({rig.Service.Holding.Bytes})");
            rig.AcknowledgeAll();
            (ReadPicture From, ReadPicture To) = rig.Pictures.Zip(rig.Pictures.Skip(1)).FirstOrDefault(pair => pair.Second.Number != pair.First.Number + 1);
            h.Expect(To.Number > From.Number + 1 && To.IsKeyframe && rig.Chunks.All(chunk => chunk is not null), "a server that takes nothing for three minutes loses the oldest of it, and what comes after the gap begins at a keyframe");
        }

        // The student's computer started again: nothing is held from before, and the server's count is all there is.
        using (var rig = new RecorderRig())
        {
            rig.Keep();
            rig.Run(5);
            rig.Start(RecordingOrders.Start(elapsedMs: 600_000, fromMs: 480_000));
            rig.Run(3, acknowledging: true);
            h.Equal(rig.Pictures[0].AtMs, 595_500, "a program that started again counts from what the server says");

            // The server never asks for it on another connection. Its hour ends 2,992 seconds from here, and the server waits ten minutes more.
            rig.Service.LinkDropped();
            rig.Now += (2_992 + 590) * 1000;
            rig.Service.Tick();
            h.Equal(rig.Service.Holding.Recordings, 1, "one that nobody has asked for again is still owed within ten minutes of its end");
            rig.Now += 20_000;
            rig.Service.Tick();
            h.Equal(rig.Service.Holding.Recordings, 0, "and given up after them");
        }
    }
}
