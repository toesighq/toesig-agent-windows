#if TOESIG_DEVELOPMENT
using System.Buffers.Binary;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
#endif
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W59-S2-AC2) @ac(W59-S2-AC3) @ac(W59-S2-AC4) @ac(W59-S2-AC5) The recording through the session and a real socket, as the server's messages arrive
/// (ADR-0111, ADR-0120): offered in the hello; kept only for the student admitted, in an assessment room and under the banner; let go of
/// before a release is acknowledged; two chunks on their way while the heartbeat goes on; and a link that drops and comes back with nothing
/// lost. The screen is a stand-in, and nothing is captured. Development build, for the test's trust anchor.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ScreenRecordingSessionTests
{
    public static void Run(Harness h)
    {
        h.Section("the hello says whether this computer can keep its screen for a flag (W59-S2-AC3)");
        static string Said(bool video, bool recording) => System.Text.Encoding.UTF8.GetString(AgentHello.Build(Guid.NewGuid(), Guid.NewGuid(), "0.1.6", "DEVELOPER", "granted", null, "unknown", video, null, examMicrophone: false, screenRecording: recording));
        h.Expect(Said(true, true).Contains("\"capabilities\":[\"liveVideo\",\"screenRecording\"]", StringComparison.Ordinal) && Said(false, true).Contains("\"capabilities\":[\"screenRecording\"]", StringComparison.Ordinal), "one that can says screenRecording");
        h.Expect(!Said(true, false).Contains("screenRecording", StringComparison.Ordinal), "and one that cannot does not, which is the agent as it was: the server then keeps still pictures");

        h.Section("the supervisor's word on how the last agent ended (W59-S2-AC6)");
        const int Violation = unchecked((int)0xC0000005);
        h.Expect(LastAgent.Arguments(null).Count == 0 && LastAgent.ExitCode([.. LastAgent.Arguments(Violation)]) == Violation, "the first agent is told nothing, and the next the code the last one ended with");
        var environment = new Dictionary<string, string?> { ["DOTNET_DbgEnableMiniDump"] = "1", ["PATH"] = "kept" };
        LastAgent.NoDump(environment);
        h.Expect(environment["DOTNET_DbgEnableMiniDump"] == "0" && environment["COMPlus_DbgEnableMiniDump"] == "0" && environment["PATH"] == "kept", "and is started with .NET's own copy of a crashed program's memory switched off, whatever this user's environment asks (W59-S2-AC1)");
        h.Expect(LastAgent.ExitCode([]) is null && LastAgent.ExitCode(["after"]) is null && LastAgent.ExitCode(["after", "soon"]) is null && LastAgent.ExitCode(["setup", "1"]) is null, "anything else says nothing");

        h.Section("the program gives the recording what it asks of (W59-S2-AC1, W59-S2-AC5, W59-S2-AC6)");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(program.Contains("new ScreenRecorder(source, OpenRecordingEncoder(source, log), screenLock, recordingGuard, log, around.BannerShows)", StringComparison.Ordinal)
            && program.Contains("around with { ScreenLock = screenLock, MainDisplay = source.MainDisplay }", StringComparison.Ordinal), "the screen's lock and the banner, to what takes the pictures and to what keeps them, and which display is the main one");
        h.Expect(program.Contains("new RecordingGuard(Path.Combine(data, \"screen-recording-running\"), version, lastExit)", StringComparison.Ordinal) && program.Contains("recordingGuard.Never));", StringComparison.Ordinal)
            && program.Contains("connection.ScreenRecording = noVideo is null;", StringComparison.Ordinal), "the note of a crash with how the last agent ended, and the hello says it only where there is an encoder");
        string supervisor = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Supervisor", "Program.cs"));
        h.Expect(supervisor.Contains("LastAgent.NoDump(start.Environment);", StringComparison.Ordinal), "and the supervisor starts it with no copy of its memory to be made");
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-recording-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            Ends(h, folder);
            Rooms(h, folder);
            Link(h, folder);
            Stuck(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

#if TOESIG_DEVELOPMENT
    private const string Release = """{"type":"release","membershipId":"c0b1a2d3-0001-4a5b-8c9d-0e1f2a3b4c5d","releasedAt":"2026-12-28T03:10:00.000Z","reason":"ENDED_BY_PROCTOR","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""";

    private static readonly Guid _here = RecordingOrders.Membership;

    // Every end of a membership. With no look of the service's own in any of these: that would let go of it a moment later and hide an end that does not.
    private static void Ends(Harness h, string folder)
    {
        h.Section("every end of a membership lets go of all of it, a release before it is acknowledged (W59-S2-AC2, development build)");
        using (var rig = new Wire(folder, ticking: false))
        {
            h.Expect(rig.Hello?.Contains("\"screenRecording\"", StringComparison.Ordinal) == true, "the connection's own hello says screenRecording");
            rig.AdmitAndKeep();
            h.Equal(rig.Service.Holding.Pictures, 20, "in an assessment room, admitted, the screen is held");
            int heldAtTheClear = -1;
            rig.Indicator.OnClear = () => heldAtTheClear = rig.Service.Holding.Pictures;
            rig.Relay.Send(Release);
            string? released = LiveVideoTests.Until(rig.Relay, "releaseAck");
            h.Expect(heldAtTheClear == 0 && released is not null && !released.Contains("\"failed\":[{", StringComparison.Ordinal), "a release has let go of all of it before the banner is cleared, so before it is acknowledged");
            h.Expect(rig.Service.Holding.Membership is null && !rig.Screen.IsRunning, "and the capture is closed");
            _ = rig.Screen.Picture();
            rig.Relay.Send(RecordingOrders.Keep());
            rig.Settle();
            h.Expect(rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0) && rig.Screen.Starts.Count == 1, "a picture still being encoded is not kept, and an order that comes after the release starts nothing");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Screen.ClosesInTime = false;
            rig.Relay.Send(Release);
            string? owed = LiveVideoTests.Until(rig.Relay, "releaseAck");
            h.Expect(owed is not null && owed.Contains("CAPTURE_STOP", StringComparison.Ordinal) && owed.Contains("did not stop in time", StringComparison.Ordinal) && rig.Service.Holding.Pictures == 0, "a capture that will not close is said, so the release stays owed and is sent again, with nothing held in the meantime");
            rig.Screen.ClosesInTime = true;
            rig.Relay.Send(Release);
            string? done = LiveVideoTests.Until(rig.Relay, "releaseAck");
            h.Expect(done is not null && !done.Contains("\"failed\":[{", StringComparison.Ordinal), "and once it has closed the release is confirmed whole");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Relay.Send("""{"type":"withdraw","headline":"Monitoring has ended","body":"Consent was withdrawn.","howToRemove":"Remove it from Settings."}""");
            h.Expect(Eventually.Reaches(() => rig.Service.Holding.Membership is null ? 1 : 0, 1) && !rig.Screen.IsRunning, "a withdrawal lets go of it and closes the capture");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Session.Dispose();
            h.Expect(rig.Service.Holding.Membership is null && !rig.Screen.IsRunning, "so does the end of the agent: a sign-out, an update and an uninstall all come to it");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Admit(_here);
            h.Expect(rig.Service.Holding.Pictures == 20 && rig.Screen.IsRunning, "the same admission again, as a reconnect brings it, loses nothing");
            rig.Admit(_here, "STUDY_WINDOWS");
            h.Expect(rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0) && !rig.Screen.IsRunning, "the same one for a study room lets go of what was held of the whole display, with nothing more from the server");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Admit(Guid.Parse("c0b1a2d3-0009-4a5b-8c9d-0e1f2a3b4c5d"), "STUDY_WINDOWS");
            h.Expect(rig.Session.Held?.Id == _here && rig.Service.Holding.Pictures == 20 && rig.Screen.IsRunning, "an admission to another room that is refused, because this one is held, touches nothing of it");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Indicator.Refuses = true;
            rig.Admit(_here);
            h.Expect(rig.Service.Holding.Membership is null && !rig.Screen.IsRunning, "one whose banner could not be drawn again lets go of it");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Admit(Guid.NewGuid());
            h.Expect(rig.Service.Holding.Membership == _here && rig.Service.Holding.Pictures == 20, "an admission to another room is refused while this one is still held, so the banner still names this room and what is held is still this room's");
            rig.Relay.Send(Release);
            _ = LiveVideoTests.Until(rig.Relay, "releaseAck");
            rig.Admit(Guid.NewGuid());
            h.Expect(rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0) && !rig.Screen.IsRunning, "and once this one is released the next begins with nothing held");
        }
    }

    private static void Rooms(Harness h, string folder)
    {
        h.Section("only for a student who is admitted, only in an assessment room and never without the banner (W59-S2-AC2, W59-S2-AC5, development build)");
        using (var rig = new Wire(folder, ticking: false))
        {
            rig.Relay.Send(RecordingOrders.Keep());
            rig.Settle();
            h.Equal(rig.Screen.Starts.Count, 0, "with no student admitted an order to keep the screen starts nothing");
            rig.Admit(_here, "STUDY_WINDOWS");
            rig.Relay.Send(RecordingOrders.Keep());
            string? told = LiveVideoTests.Until(rig.Relay, "recordingFailed");
            h.Expect(rig.Screen.Starts.Count == 0 && LiveVideoTests.Field(told, "detail") == AgentSession.StudyRoomNotRecorded && LiveVideoTests.Field(told, "membershipId") == _here.ToString("D"), "nor does one in a study room, whose pictures are of its study windows, whatever the server asks: it is told why");
            rig.Relay.Send(RecordingOrders.Start());
            told = LiveVideoTests.Until(rig.Relay, "recordingFailed");
            h.Expect(rig.Screen.Starts.Count == 0 && LiveVideoTests.Field(told, "recordingId") == RecordingOrders.Recording.ToString("D") && rig.Relay.NextFrame(TimeSpan.Zero) is null, "nor is a flag there answered with anything but that");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.Indicator.Hidden = true;
            _ = rig.Screen.Picture();
            h.Equal(rig.Service.Holding.Pictures, 20, "a picture is not kept once the banner has gone from the screen, though nothing has cleared it");
        }

        using (var rig = new Wire(folder, ticking: false))
        {
            rig.AdmitAndKeep();
            rig.MainDisplay = "2";
            rig.Indicator.SayDisplaysChanged();
            h.Expect(Eventually.Reaches(() => rig.Screen.Starts.Count, 2) && rig.Service.Holding.Pictures == 20, "another main display, as Windows says it to the banner's window: the capture begins again at once, and what is held stays (W59-S2-AC6)");
        }

        using (var rig = new Wire(folder, ticking: true))
        {
            rig.AdmitAndKeep();
            rig.Screen.RefuseNext(100, "the encoder would not start (-12915)");
            rig.Screen.Fail("the encoder stopped");
            string? told = LiveVideoTests.Until(rig.Relay, "recordingFailed");
            h.Expect(LiveVideoTests.Field(told, "detail") == "the encoder would not start (-12915)" && LiveVideoTests.Field(told, "membershipId") == _here.ToString("D"), "a video that cannot be made: the server is told for the student it is about, in the computer's own words (W59-S2-AC6)");
        }
    }

    private static void Link(Harness h, string folder)
    {
        h.Section("five minutes wait behind two chunks and the heartbeat does not, and a link that drops loses nothing (W59-S2-AC4, development build)");
        using var rig = new Wire(folder, ticking: true);
        rig.AdmitAndKeep(pictures: 2_400, bytes: 8_000);
        h.Expect(rig.Service.Holding.Bytes > 19_000_000, $"with {rig.Service.Holding.Bytes} bytes held");
        long flagged = Environment.TickCount64;
        int Elapsed() => (int)(Environment.TickCount64 - flagged);
        rig.Relay.Send(RecordingOrders.Start());
        byte[]? first = rig.NextChunk(), second = rig.NextChunk();
        h.Expect(first is not null && second is not null, "a flag sends two chunks");
        string? beat = null;
        for (int i = 0; i < 30 && LiveVideoTests.Field(beat, "type") != "heartbeat"; i++)
        {
            beat = rig.Relay.Next(TimeSpan.FromSeconds(9));
        }

        h.Expect(LiveVideoTests.Field(beat, "type") == "heartbeat", "while the server takes neither, the heartbeat goes on");
        h.Expect(rig.Relay.NextFrame(TimeSpan.Zero) is null, "and nothing more is sent");
        ReadChunk[] both = [.. new[] { first!, second! }.Select(frame => ReadChunk.Of(frame.AsSpan(76))!)];
        h.Expect(first![73] == 5 && new Guid(first.AsSpan(52, 16), bigEndian: true) == _here && first[6] == 1 && both[0].Pictures[0].IsKeyframe && both[1] is not null, "each chunk names the membership it is of, the first begins at a keyframe, and the server can read both");
        rig.Relay.Send(RecordingOrders.Ack(null, 0));
        h.Expect(rig.NextChunk() is not null, "one taken, the next is sent");

        ReadPicture lastKeyframe = both.SelectMany(chunk => chunk.Pictures).Last(picture => picture.IsKeyframe);
        int held = rig.Service.Holding.Pictures;
        rig.Drop();
        for (int i = 0; i < 5; i++)
        {
            Thread.Sleep(2);
            _ = rig.Screen.Picture(8_000);
        }

        h.Expect(rig.Connect() is not null && rig.Service.Holding.Pictures >= held + 5, "the agent comes back with everything it held, and what came since");
        rig.Admit(_here);
        rig.Relay.Send(RecordingOrders.Keep());
        rig.Settle();
        h.Expect(rig.Relay.NextFrame(TimeSpan.FromMilliseconds(200)) is null, "nothing is sent on the new link before the server asks");
        RecordingChunkOut Late(long connection) => new(connection, _here, RecordingOrders.Recording, 7, true, [1, 0, 0, 0]);
        h.Expect(!rig.Around.Send(Late(1)) && rig.Relay.NextFrame(TimeSpan.FromMilliseconds(200)) is null, "a chunk made for the link that dropped is not handed to the one that came after it");
        h.Expect(rig.Around.Send(Late(2)) && Sequence(rig.NextChunk()) == 7, "and one made for this link is");
        rig.Relay.Send(RecordingOrders.Start(elapsedMs: Elapsed(), fromMs: lastKeyframe.AtMs));
        byte[]? again = rig.NextChunk(), next = rig.NextChunk();
        h.Expect(Sequence(again) == 0 && Sequence(next) == 1 && ReadChunk.Of(again.AsSpan(76))!.Pictures[0].Number == lastKeyframe.Number, "asked, it goes on, numbered from 0 again, from the keyframe the server named");
        rig.Relay.Send(RecordingOrders.Start(elapsedMs: Elapsed(), fromMs: lastKeyframe.AtMs, firstSequence: 100_000));
        again = rig.NextChunk();
        next = rig.NextChunk();
        h.Expect(Sequence(again) == 100_000 && Sequence(next) == 100_001 && ReadChunk.Of(again.AsSpan(76))!.Pictures[0].Number == lastKeyframe.Number, "asked again on the same connection, it begins again under the numbers it was given, from the same keyframe");
        h.Equal(rig.Screen.Starts.Count, 1, "over a capture that never stopped");

        // To the end of it: each chunk acknowledged as it comes, and then the stop.
        rig.Relay.Send(RecordingOrders.Stop(endMs: Elapsed()));
        var numbers = new List<int>();
        bool last = false;
        for (byte[]? chunk = again, after = next; chunk is not null && !last; (chunk, after) = (after ?? rig.NextChunk(), null))
        {
            ReadChunk read = ReadChunk.Of(chunk.AsSpan(76))!;
            numbers.AddRange(read.Pictures.Select(picture => picture.Number));
            last = read.Last;
            rig.Relay.Send(RecordingOrders.Ack(null, Sequence(chunk)));
        }

        h.Expect(last && numbers[0] == lastKeyframe.Number && Rows.Unbroken(numbers) && numbers[^1] == rig.Screen.LastNumber, "stopped, it sends the rest and says which is the last, with every picture from there on, in order");
        rig.Relay.Send(Release);
        h.Expect(LiveVideoTests.Until(rig.Relay, "releaseAck") is not null && rig.Service.Holding == new RecordingHeld(null, 0, 0, 0, 0), "and a release is acknowledged with nothing held");
    }

    // A server that reads nothing and asks again and again, and a release that comes while what was handed over still waits for its turn.
    private static void Stuck(Harness h, string folder)
    {
        h.Section("what waits for its turn on the connection is bounded, and is not sent once its student is released (W59-S2-AC2, W59-S2-AC4, development build)");
        using var rig = new Wire(folder, ticking: false);
        rig.AdmitAndKeep();
        rig.Settle();
        rig.Relay.ReadsNothing = true;
        var payloads = new List<byte[]>();
        int taken = 0;
        for (int i = 0; i < 20; i++)
        {
            byte[] payload = new byte[900_000];
            Array.Fill(payload, (byte)7);
            payloads.Add(payload);
            taken += rig.Around.Send(new RecordingChunkOut(1, _here, RecordingOrders.Recording, (uint)i, true, payload)) ? 1 : 0;
        }

        // What the sockets themselves hold is written and gone from the agent, so one or two more may be taken than wait.
        h.Expect(taken is >= 3 and <= 6, $"with a server that reads nothing, no more than two megabytes are left waiting ({taken} of 20 taken)");
        h.Expect(payloads.Take(3).All(payload => payload.All(b => b == 0)), "and what was handed over is not left in the memory it was made in");
        bool held = rig.Session.Held is not null;
        rig.Relay.Send(Release);
        h.Expect(Eventually.Reaches(() => rig.Session.Held is null ? 1 : 0, 1) && held, "released meanwhile");
        rig.Relay.ReadsNothing = false;
        string? acknowledged = LiveVideoTests.Until(rig.Relay, "releaseAck");
        int came = 0;
        while (rig.Relay.NextFrame(TimeSpan.FromMilliseconds(300)) is not null)
        {
            came++;
        }

        h.Expect(acknowledged is not null && came < taken, $"the ones whose turn had not come are not sent ({came} of {taken} had begun)");

        Narrowed(h, folder);
    }

    // The same room, no longer captured whole: what waited was of the whole display.
    private static void Narrowed(Harness h, string folder)
    {
        using var rig = new Wire(folder, ticking: false);
        rig.AdmitAndKeep();
        rig.Settle();
        rig.Relay.ReadsNothing = true;
        int came = 0, taken = 0;
        for (int i = 0; i < 20; i++)
        {
            taken += rig.Around.Send(new RecordingChunkOut(1, _here, RecordingOrders.Recording, (uint)i, true, new byte[900_000])) ? 1 : 0;
        }

        rig.Relay.Send(LiveVideoTests.Admit(_here).Replace("FULL_DESKTOP", "STUDY_WINDOWS", StringComparison.Ordinal));
        bool still = Eventually.Reaches(() => rig.Service.Holding.Membership is null ? 1 : 0, 1) && rig.Session.Held?.Id == _here;
        rig.Relay.ReadsNothing = false;
        while (rig.Relay.NextFrame(TimeSpan.FromMilliseconds(300)) is not null)
        {
            came++;
        }

        h.Expect(still && taken >= 3 && came < taken, $"nor are they once the room is one that is not captured whole ({came} of {taken} had begun)");
        byte[] refused = [1, 2, 3];
        h.Expect(!rig.Around.Send(new RecordingChunkOut(99, _here, RecordingOrders.Recording, 0, true, refused)) && refused.All(b => b == 0), "and one that is not taken is not left in memory either");
    }

    private static long Sequence(byte[]? frame) => frame is null ? -1 : BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8));

    /// <summary>The session with the recording, connected to a relay inside the test; the screen and the banner are stand-ins.</summary>
    private sealed class Wire : IDisposable
    {
        private readonly TestAuthority _authority = new();
        private readonly RelayConnection _connection;
        private CancellationTokenSource _stop = new();
        private Task<RelayResult> _running;

        public Wire(string folder, bool ticking)
        {
            Guid tenant = Guid.NewGuid();
            LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", tenant.ToString("D"), [TestAuthority.PinOf(_authority.Server)], _authority.WriteRoot(folder)).Configuration
                ?? throw new InvalidOperationException("the test's configuration is refused");
            var store = new CredentialStore(Path.Combine(folder, "credential-" + Guid.NewGuid().ToString("N")));
            store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
            Relay = new TestRelay(_authority, TestRelay.Greeting("5", "300"), answer: TestRelay.Acknowledge);
            _connection = new RelayConnection(where, store, "0.1.6", null, Relay.Connect, null) { ScreenPermission = () => "granted", ScreenRecording = true };
            DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
            Session = new AgentSession(
                _connection, tenant, Indicator,
                sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, tenant, () => _connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)),
                line => { lock (Log) { Log.Add(line); } },
                recording: around => Service = new ScreenRecording(Screen, (Around = around) with { MainDisplay = () => MainDisplay }, ticking ? TimeProvider.System : null));
            _running = _connection.RunAsync(_stop.Token);
            Hello = LiveVideoTests.Until(Relay, "hello");
        }

        public TestRelay Relay { get; }

        public Banner Indicator { get; } = new();

        public FakeRecordedScreen Screen { get; } = new(() => Environment.TickCount64);

        public ScreenRecording Service { get; private set; } = null!;

        /// <summary>What the session gave the recording.</summary>
        public RecordingSurroundings Around { get; private set; } = null!;

        public string MainDisplay { get; set; } = "1";

        public AgentSession Session { get; }

        public List<string> Log { get; } = [];

        public string? Hello { get; }

        public void Admit(Guid membership, string scope = "FULL_DESKTOP")
        {
            Relay.Send(LiveVideoTests.Admit(membership).Replace("FULL_DESKTOP", scope, StringComparison.Ordinal));
            _ = LiveVideoTests.Until(Relay, "admitAck") ?? throw new InvalidOperationException("the admission was not acknowledged");
        }

        /// <summary>Admitted to an assessment room and keeping its screen, with some pictures held.</summary>
        public void AdmitAndKeep(int pictures = 20, int bytes = 200)
        {
            Admit(_here);
            Relay.Send(RecordingOrders.Keep());
            if (!Eventually.Reaches(() => Screen.Starts.Count, 1))
            {
                throw new InvalidOperationException("the screen is not kept from the server's word on");
            }

            for (int i = 0; i < pictures; i++)
            {
                _ = Screen.Picture(bytes);
            }
        }

        /// <summary>Until everything sent so far has been handled: the release of a membership nobody holds is answered in its turn.</summary>
        public void Settle()
        {
            Relay.Send(Release.Replace("c0b1a2d3-0001-4a5b-8c9d-0e1f2a3b4c5d", Guid.NewGuid().ToString("D"), StringComparison.Ordinal));
            _ = LiveVideoTests.Until(Relay, "releaseAck") ?? throw new InvalidOperationException("the relay's messages were not handled");
        }

        /// <summary>The next binary message that is a chunk of a recording.</summary>
        public byte[]? NextChunk()
        {
            while (Relay.NextFrame() is { } frame)
            {
                if (frame[73] == 5)
                {
                    return frame;
                }
            }

            return null;
        }

        public void Drop()
        {
            _stop.Cancel();
            _ = _running.Wait(TimeSpan.FromSeconds(10));
            while (Relay.NextFrame(TimeSpan.Zero) is not null)
            {
                // What was on its way on the old link.
            }
        }

        public string? Connect()
        {
            _stop.Dispose();
            _stop = new CancellationTokenSource();
            _running = _connection.RunAsync(_stop.Token);
            return LiveVideoTests.Until(Relay, "hello");
        }

        public void Dispose()
        {
            _stop.Cancel();
            _ = _running.Wait(TimeSpan.FromSeconds(10));
            Session.Dispose();
            Relay.Dispose();
            _authority.Dispose();
            _stop.Dispose();
        }
    }

    // The banner: shown and cleared as the session asks, unless it will not be drawn, and gone from the screen when a test says so.
    private sealed class Banner : IIndicatorSurface
    {
        private volatile bool _shown;

        public event Action? DisplaysChanged;

        public Action? OnClear { get; set; }

        public bool Refuses { get; set; }

        public bool Hidden { get; set; }

        public bool IsShowing => _shown;

        public bool ShowsNow => _shown && !Hidden;

        public void SayDisplaysChanged() => DisplaysChanged?.Invoke();

        public void Show(IndicatorContent content) => _shown = !Refuses ? true : throw new IndicatorException("refused by the test");

        public void Clear()
        {
            OnClear?.Invoke();
            _shown = false;
        }
    }
#endif
}
