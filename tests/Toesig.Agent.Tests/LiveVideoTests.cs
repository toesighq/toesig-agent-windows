using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S12-AC1) @ac(W35-S12-AC2) Live video's unit half (ADR-0070, as the macOS agent's): started only for the membership held, within
/// 3,840 pixels and 15 frames a second whatever the relay asks; stopped on the proctor's stop, a release, a lost connection (never resumed)
/// and its own limit of ten and a half minutes; a start it cannot make said to the relay with why. No display is encoded in these tests: the
/// encoder is a stand-in that records what it was asked.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class LiveVideoTests
{
    private static readonly Guid _membership = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    public static void Run(Harness h)
    {
        h.Section("live video started only for the membership held, within its bounds, and stopped by everything that must stop it (W35-S12-AC1, AC2)");

        var encoder = new MadeUpEncoder();
        var clock = new TestClock();
        var failures = new List<(string Span, string Detail)>();
        using var video = new LiveVideoController(encoder, clock, (span, detail) => failures.Add((span, detail)), (_, _) => null);

        video.Start(new LiveVideoSpan(_membership, "span-1", 1920, 10, 2_000_000), null);
        h.Expect(!encoder.IsOn && failures.SingleOrDefault() is ("span-1", var why) && why.Contains("no such membership", StringComparison.Ordinal), "with no membership held, nothing is encoded, and the relay is told why");
        video.Start(new LiveVideoSpan(_membership, "span-1", 1920, 10, 2_000_000), Guid.NewGuid());
        h.Expect(!encoder.IsOn && failures.Count == 2, "nor under another membership than the one it names");

        video.Start(new LiveVideoSpan(_membership, "span-2", 7680, 60, 8_000_000), _membership);
        h.Expect(encoder.IsOn && encoder.Asked == (LiveVideoController.WidestPixels, LiveVideoController.MostFramesPerSecond, LiveVideoController.MostBitsPerSecond), "under the membership held it starts, at most 3,840 pixels wide, 15 frames and 2,000,000 bits a second whatever the relay asked");
        video.Keyframe("span-2");
        video.Keyframe("span-other");
        h.Expect(encoder.Keyframes == 1, "a keyframe asked for the span running is sent; one for another span is not");
        video.Stop("span-other");
        h.Expect(encoder.IsOn, "a stop for another span changes nothing");
        video.Stop("span-2");
        h.Expect(!encoder.IsOn && video.Running is null, "the proctor's stop stops it");

        video.Start(new LiveVideoSpan(_membership, "span-3", 1920, 10, 2_000_000), _membership);
        clock.Advance(LiveVideoController.Limit - TimeSpan.FromSeconds(1));
        h.Expect(encoder.IsOn, "it runs until its limit");
        clock.Advance(TimeSpan.FromSeconds(1));
        h.Expect(Eventually.Reaches(() => encoder.IsOn ? 0 : 1, 1) && video.Running is null, "and at ten and a half minutes it stops itself");
        h.Expect(Eventually.Reaches(() => failures.Count(f => f == ("span-3", LiveVideoController.PastLimit)), 1), "and says so to the relay, as the Mac does");

        video.Start(new LiveVideoSpan(_membership, "span-4", 1920, 10, 2_000_000), _membership);
        h.Expect(video.StopAll() is null && !encoder.IsOn, "a release, or a lost connection, stops it at once");
        clock.Advance(LiveVideoController.Limit * 2);
        h.Expect(!encoder.IsOn && encoder.Opens == 3, "and nothing starts it again: it is never resumed");
        video.Start(new LiveVideoSpan(_membership, "span-4", 1920, 10, 2_000_000), _membership);
        h.Expect(!encoder.IsOn && failures[^1] is ("span-4", var ended) && ended.Contains("never resumed", StringComparison.Ordinal), "not even by the relay sending the same span's start again");

        encoder.Refuses = true;
        video.Start(new LiveVideoSpan(_membership, "span-5", 1920, 10, 2_000_000), _membership);
        h.Expect(failures[^1] is ("span-5", var refused) && refused.Contains("refuses", StringComparison.Ordinal) && video.Running is null, "an encoder that will not start: the relay is told, with why");

        var lines = 0;
        var none = new LiveVideoController(new NoLiveVideoEncoder(), clock, (span, detail) => failures.Add((span, detail)), (_, _) =>
        {
            lines++;
            return null;
        });
        none.Start(new LiveVideoSpan(_membership, "span-6", 1920, 10, 2_000_000), _membership);
        h.Expect(failures[^1] is ("span-6", var notBuilt) && notBuilt.Contains("not built", StringComparison.Ordinal), "this Windows build, with no encoder yet, says so to the relay");
        h.Expect(lines == 0, "without changing the indicator: no line flashes on for a span that cannot start");
        none.Dispose();

        var said = new List<string>();
        string? refuseLine = null;
        var lineEncoder = new MadeUpEncoder { Said = said };
        using (var lined = new LiveVideoController(lineEncoder, clock, (span, detail) => failures.Add((span, detail)), (membership, on) =>
        {
            said.Add(on ? "line on" : "line off");
            return on ? refuseLine : null;
        }))
        {
            lined.Start(new LiveVideoSpan(_membership, "span-8", 1920, 10, 2_000_000), _membership);
            h.Expect(said.SequenceEqual(["line on", "open"]), "the indicator's line goes on before the encoder starts");
            lined.Stop("span-8");
            h.Expect(said.SequenceEqual(["line on", "open", "close", "line off"]), "and comes off only after it has stopped");
            said.Clear();
            refuseLine = "the indicator on the screen does not name this room";
            lined.Start(new LiveVideoSpan(_membership, "span-9", 1920, 10, 2_000_000), _membership);
            h.Expect(said.SequenceEqual(["line on", "line off"]) && !lineEncoder.IsOn && failures[^1] is ("span-9", var noLine) && noLine.Contains("indicator", StringComparison.Ordinal), "an indicator that cannot say so: nothing is encoded, whatever it did is taken back, and the relay is told why");
            said.Clear();
            refuseLine = null;
            lineEncoder.Refuses = true;
            lined.Start(new LiveVideoSpan(_membership, "span-10", 1920, 10, 2_000_000), _membership);
            h.Expect(said.SequenceEqual(["line on", "line off"]), "an encoder that will not start takes the line back off");
        }

        h.Section("nothing the encoder or the indicator throws escapes, and the line never says less than is happening (W35-S12-AC1, AC2)");

        var faults = new List<string>();
        var faulty = new MadeUpEncoder { Said = faults };
        bool lineThrows = false;
        using (var shaky = new LiveVideoController(faulty, clock, (span, detail) => failures.Add((span, detail)), (_, on) =>
        {
            faults.Add(on ? "line on" : "line off");
            return lineThrows && on ? throw new InvalidOperationException("a path that must not be sent") : null;
        }))
        {
            faulty.OpenThrows = true;
            shaky.Start(new LiveVideoSpan(_membership, "span-11", 1920, 10, 2_000_000), _membership);
            h.Expect(failures[^1] is ("span-11", var threw) && threw == "the encoder failed to start: InvalidOperationException" && faults[^1] == "line off" && shaky.Running is null, "an encoder that throws as it starts: said by its kind, never its message, and the line comes back off");
            faulty.OpenThrows = false;
            lineThrows = true;
            shaky.Start(new LiveVideoSpan(_membership, "span-12", 1920, 10, 2_000_000), _membership);
            h.Expect(!faulty.IsOn && failures[^1] is ("span-12", var noLine) && noLine == "the indicator could not be changed: InvalidOperationException", "an indicator that throws: nothing encoded, said by its kind");
            lineThrows = false;
            shaky.Start(new LiveVideoSpan(_membership, "span-13", 1920, 10, 2_000_000), _membership);
            faulty.CloseThrows = true;
            faults.Clear();
            h.Expect(shaky.StopAll() is { } stuck && stuck.Contains("did not stop", StringComparison.Ordinal) && !faults.Contains("line off"), "an encoder that throws and stays on as it stops: said not stopped, and the line stays on");
            faulty.CloseThrows = false;
            h.Expect(shaky.StopAll() is null && !faulty.IsOn && faults[^1] == "line off" && shaky.Running is null, "and a stop that works later stops it, and only then takes the line off");
            shaky.Start(new LiveVideoSpan(_membership, "span-14", 1920, 10, 2_000_000), _membership);
            faulty.CloseThrows = true;
            int before = failures.Count;
            clock.Advance(LiveVideoController.Limit);
            h.Expect(Eventually.Reaches(() => failures.Count - before, 1) && failures[^1] == ("span-14", LiveVideoController.PastLimitStuck) && faulty.IsOn && shaky.Running == "span-14", "and the limit's own stop, on a timer's thread, throws nothing out of it, and says the span would not stop rather than ended");
            clock.Advance(LiveVideoController.RetryStop);
            h.Expect(failures.Count - before == 1 && faulty.IsOn && shaky.Running == "span-14", "tried again and still stuck, it is not said again");
            faulty.CloseThrows = false;
            faults.Clear();
            clock.Advance(LiveVideoController.RetryStop);
            h.Expect(Eventually.Reaches(() => failures.Count - before, 2) && failures[^1] == ("span-14", LiveVideoController.PastLimit) && !faulty.IsOn && shaky.Running is null && faults[^1] == "line off", "tried again shortly, it stops, the relay is told it ended, and only then the line comes off");

            shaky.Start(new LiveVideoSpan(_membership, "span-15", 1920, 10, 2_000_000), _membership);
            faulty.IsOnThrows = true;
            faults.Clear();
            h.Expect(shaky.StopAll() is { } unsure && unsure.Contains("did not stop", StringComparison.Ordinal) && !faults.Contains("line off"), "an encoder that cannot say whether it stopped is taken as still on: the line stays");
            faulty.IsOnThrows = false;
        }

        string hello = System.Text.Encoding.UTF8.GetString(AgentHello.Build(Guid.NewGuid(), Guid.NewGuid(), "0.1.0", "DEVELOPER", "granted", null));
        h.Expect(!hello.Contains("capabilities", StringComparison.Ordinal) && !hello.Contains("liveVideo", StringComparison.Ordinal), "the hello offers no live video, as this build's encoder does not work yet (W35-S12-AC1)");
        h.Expect(ExamWire.Problem(LiveVideoController.Failed(Guid.NewGuid(), Guid.NewGuid(), "aabbccdd-0011-4223-8445-566778899aab", new string('x', 300)), "LiveVideoFailed") is null, "and what it tells the relay meets the schema copy, its detail held to its length");
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-video-" + Guid.NewGuid().ToString("N"));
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

#if TOESIG_DEVELOPMENT
    private static readonly Guid _second = Guid.Parse("ddeeff00-1122-4334-8556-6778899aabbc");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("live video over the wire: the relay's start, keyframe and stop, ended by the release and by a lost connection (W35-S12-AC1, AC2, development build)");

        Guid tenant = Guid.NewGuid();
        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Field(text, "type") == "hello" ? Admit(_membership) : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var indicator = new LineIndicator();
        var encoder = new MadeUpEncoder();
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, liveVideo: encoder);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        h.Expect(Until(relay, "admitAck") is not null, "admitted, with the indicator shown and capture started");

        const string Span = "aabbccdd-0011-4223-8445-566778899aab";
        relay.Send(Start(Guid.NewGuid(), Span));
        string? other = Until(relay, "liveVideoFailed");
        h.Expect(other is not null && Field(other, "spanId") == Span && ExamWire.Problem(System.Text.Encoding.UTF8.GetBytes(other), "LiveVideoFailed") is null && !encoder.IsOn, "a start for another membership than the one held: nothing encoded, and the relay told so in a message that meets the schema");

        relay.Send(Start(_membership, Span));
        h.Expect(Eventually.Reaches(() => encoder.IsOn ? 1 : 0, 1) && indicator.Shown?.LiveVideo == true, "a start for the membership held: encoding, with the indicator saying enhanced screen view is on");
        relay.Send($$"""{"type":"liveVideoKeyframe","membershipId":"{{_membership:D}}","spanId":"{{Span}}"}""");
        h.Expect(Eventually.Reaches(() => encoder.Keyframes, 1), "the relay's keyframe is asked of the encoder");
        relay.Send($$"""{"type":"liveVideoStop","membershipId":"{{_membership:D}}","spanId":"{{Span}}","reason":"CLOSED_BY_PROCTOR"}""");
        h.Expect(Eventually.Reaches(() => encoder.IsOn ? 0 : 1, 1) && Eventually.Reaches(() => indicator.Shown?.LiveVideo == false ? 1 : 0, 1), "the proctor's stop stops it, and the indicator's line goes");

        relay.Send(Start(_membership, Span));
        h.Expect(Eventually.Reaches(() => encoder.IsOn ? 1 : 0, 1), "started again by the proctor");
        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        string? released = Until(relay, "releaseAck");
        bool offAtAck = !encoder.IsOn;
        h.Expect(released is not null && offAtAck && !released.Contains("\"failed\":[{", StringComparison.Ordinal) && indicator.Shown is null, "a release stops it before the release is acknowledged, with nothing failed, and the indicator is gone");
        relay.Send(Start(_membership, "bbccddee-0011-4223-8445-566778899aab"));
        string? afterRelease = Until(relay, "liveVideoFailed");
        h.Expect(afterRelease is not null && afterRelease.Contains("no such membership", StringComparison.Ordinal) && !encoder.IsOn, "a start after the release encodes nothing: the membership is no longer held");

        relay.Send(Admit(_second));
        h.Expect(Until(relay, "admitAck") is not null, "admitted to another room");
        relay.Send(Start(_second, Span));
        string? resumed = Until(relay, "liveVideoFailed");
        h.Expect(resumed is not null && resumed.Contains("never resumed", StringComparison.Ordinal) && !encoder.IsOn, "a span the release ended is never started again, even for another room");
        const string Third = "ccddeeff-0011-4223-8445-566778899aab";
        relay.Send(Start(_second, Third));
        h.Expect(Eventually.Reaches(() => encoder.IsOn ? 1 : 0, 1), "and live video started there");
        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:20:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
        h.Expect(Until(relay, "releaseAck") is not null && encoder.IsOn, "a stale release for the room before leaves this room's live video running");
        int opens = encoder.Opens;
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && !encoder.IsOn, "a lost connection stops it");

        using var again = new CancellationTokenSource();
        running = connection.RunAsync(again.Token);
        h.Expect(Until(relay, "hello") is not null && Until(relay, "admitAck") is not null, "connected again, the room released before refused again");
        relay.Send(Admit(_second));
        h.Expect(Until(relay, "admitAck") is not null, "connected again and admitted again to the same room");
        relay.Send(Start(_second, Third));
        string? notResumed = Until(relay, "liveVideoFailed");
        h.Expect(notResumed is not null && notResumed.Contains("never resumed", StringComparison.Ordinal) && encoder.Opens == opens && !encoder.IsOn, "and the span the lost connection ended is never resumed, even when the relay starts it again");
        again.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string Admit(Guid membership) =>
        $$"""{"type":"admit","membershipId":"{{membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"SUPERVISED_STUDY","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW","CAPTURE_START"]}""";

    private static string Start(Guid membership, string span) =>
        $$"""{"type":"liveVideoStart","membershipId":"{{membership:D}}","spanId":"{{span}}","maxWidth":1920,"maxFps":10,"maxBitsPerSecond":1500000}""";

    private static string? Until(TestRelay relay, string kind)
    {
        for (int i = 0; i < 30; i++)
        {
            if (relay.Next() is not { } text)
            {
                return null;
            }

            if (Field(text, "type") == kind)
            {
                return text;
            }
        }

        return null;
    }

    private static string? Field(string? text, string name)
    {
        if (text is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private sealed class LineIndicator : IIndicatorSurface
    {
        private IndicatorContent? _shown;

        public IndicatorContent? Shown => Volatile.Read(ref _shown);

        public bool IsShowing => Shown is not null;

        public void Show(IndicatorContent content) => Volatile.Write(ref _shown, content);

        public void Clear() => Volatile.Write(ref _shown, null);
    }

    private sealed class NoSource : ICaptureSource
    {
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the live video test");

        public void Discard()
        {
        }
    }
#endif

    private sealed class MadeUpEncoder : ILiveVideoEncoder
    {
        public bool IsOn
        {
            get => IsOnThrows ? throw new InvalidOperationException("the encoder cannot say") : _on;
            private set => _on = value;
        }

        private bool _on;

        public bool Refuses { get; set; }

        public (int Width, int Fps, int Bits) Asked { get; private set; }

        public int Keyframes { get; private set; }

        public int Opens { get; private set; }

        public List<string>? Said { get; init; }

        public bool OpenThrows { get; set; }

        public bool CloseThrows { get; set; }

        public bool IsOnThrows { get; set; }

        public string? Unavailable => null;

        public string? Open(int maxWidth, int maxFps, int maxBitsPerSecond)
        {
            if (Refuses)
            {
                return "the test's encoder refuses";
            }

            if (OpenThrows)
            {
                throw new InvalidOperationException("a path that must not be sent");
            }

            Opens++;
            Said?.Add("open");
            Asked = (maxWidth, maxFps, maxBitsPerSecond);
            IsOn = true;
            return null;
        }

        public void Close()
        {
            if (CloseThrows)
            {
                throw new InvalidOperationException("the encoder would not stop");
            }

            if (IsOn)
            {
                Said?.Add("close");
            }

            IsOn = false;
        }

        public void Keyframe() => Keyframes++;
    }
}
