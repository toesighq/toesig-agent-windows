using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S5-AC2) @ac(W35-S5-AC3) @ac(W35-S5-AC4) @ac(W35-S5-AC5) @ac(W35-S5-AC7) @ac(W35-S5-AC8) The capture core, with a source that
/// records every capture it is asked for and captures nothing: no capture without a membership held, change-driven capture with its
/// ceiling, floor and still-keyframe rule, the send width, the topology, the envelope and frames in flight, and an interruption.
/// </summary>
internal static class CaptureTests
{
    private static readonly Guid _tenant = Guid.Parse("6f1c2d3e-4a5b-4c6d-8e7f-001122334455");
    private static readonly Guid _device = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9fa0b1c2d3");
    private static readonly string[] _reasons = ["no_study_window", "window_minimised", "window_unreadable", "permission_lost"];
    private static readonly DisplayInfo[] _one = [new(0, "one", 1920, 1080, true)];

    public static void Run(Harness h)
    {
        Detector(h);
        Envelope(h);
        Configuration(h);
        Boundary(h);
        Cadence(h);
        Widths(h);
        StillKeyframe(h);
        KeptPictures(h);
        GapsAndFailures(h);
        Gate(h);
        Messages(h);
    }

    private static void Detector(Harness h)
    {
        h.Section("change is judged on a 160 by 90 plane against the last plane sent, by the macOS agent's rule (ADR-0016)");

        var detector = new ChangeDetector();
        byte[] plane = Plane(0);
        h.Equal(detector.Score(plane), 1.0, "the first plane of a stream is wholly changed, so it is always sent");
        detector.Sent(plane);
        h.Equal(detector.Score(plane), 0.0, "the same plane again has not changed");
        h.Expect(!ChangeDetector.IsMaterial(detector.Score(Cells(0, 71, 200))) && ChangeDetector.IsMaterial(detector.Score(Cells(0, 72, 200))), "71 changed cells of 14,400 are not material and 72, 0.5%, are");
        h.Expect(!ChangeDetector.IsMaterial(detector.Score(Cells(0, 200, 15))), "a cell moved by 15 is noise, however many move");
        h.Expect(ChangeDetector.IsMaterial(detector.Score(Cells(0, 200, 16))), "a cell moved by 16 counts");
        detector.Sent(Plane(100));
        h.Expect(ChangeDetector.IsMaterial(detector.Score(Cells(100, 200, 84))) && !ChangeDetector.IsMaterial(detector.Score(Cells(100, 200, 85))), "and so does one that darkened by 16, but not by 15");
        detector.Sent(Plane(0));
        detector.Score(Cells(0, 40, 200));
        h.Expect(ChangeDetector.IsMaterial(detector.Score(Cells(0, 80, 200))), "compared with the plane sent, not the last one captured, so drift between sends adds up");
        detector.Reset();
        h.Equal(detector.Score(plane), 1.0, "after a reset, the next plane is sent whatever it shows");
        h.Expect(ChangeDetector.HeaderScore(0) == 0 && ChangeDetector.HeaderScore(1) == 255 && ChangeDetector.HeaderScore(0.5) == 128 && ChangeDetector.HeaderScore(2) == 255, "the envelope's score is the fraction in 0 to 255, rounded and held within it");
    }

    private static void Envelope(Harness h)
    {
        h.Section("frames go in the binary envelope the schema copy's $frame describes (W35-S5-AC7)");

        var held = new HeldMembership(Guid.Parse("11223344-5566-4778-8899-aabbccddeeff"));
        var identity = new FrameIdentity(_tenant, _device, held);
        byte[] picture = Encoding.ASCII.GetBytes("picture");
        byte[] frame = FrameEnvelope.Encode(identity, 2, 0x01020304, 0x0000_0192_0304_0506, true, 200, picture) ?? [];
        string[] version = ProtocolSchema.Embedded.ProtocolVersion.Split('.');
        h.Equal(FrameEnvelope.HeaderBytes, 76, "the header is the copy's 76 bytes");
        h.Equal(frame.Length, 76 + picture.Length, "and the picture follows it");
        h.Equal(Encoding.ASCII.GetString(frame, 0, 4), "TSG1", "it starts with the magic");
        h.Expect(frame[4] == byte.Parse(version[0], CultureInfo.InvariantCulture) && frame[5] == byte.Parse(version[1], CultureInfo.InvariantCulture), "then the protocol version the copy was taken at");
        h.Expect(frame[6] == 1 && frame[7] == 2, "then the keyframe flag and the display");
        h.Equal(BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(8)), 0x01020304u, "the sequence, big-endian");
        h.Equal(BinaryPrimitives.ReadInt64BigEndian(frame.AsSpan(12)), 0x0000_0192_0304_0506L, "the moment it was captured, big-endian");
        h.Equal(Convert.ToHexString(frame, 20, 16), "6F1C2D3E4A5B4C6D8E7F001122334455", "the tenant in the order its text is written");
        h.Equal(Convert.ToHexString(frame, 36, 16), "0A1B2C3D4E5F4A6B9C7D8E9FA0B1C2D3", "the device likewise");
        h.Equal(Convert.ToHexString(frame, 52, 16), "11223344556647788899AABBCCDDEEFF", "and the membership that authorises it");
        h.Equal(BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(68)), (uint)picture.Length, "the picture's length");
        h.Expect(frame[72] == 200 && frame[73] == 0 && frame[74] == 0 && frame[75] == 0, "the change score, the screen's stream kind and two zero bytes");
        h.Equal(Encoding.ASCII.GetString(frame, 76, picture.Length), "picture", "and the picture itself");
        h.Equal(FrameEnvelope.Encode(identity, 0, 0, 0, false, 0, picture)![6], (byte)0, "a frame that is not a keyframe says so");

        h.Equal(FrameEnvelope.MaximumPayloadBytes, 262144, "the copy's limit is 256 KiB");
        h.Expect(FrameEnvelope.Encode(identity, 0, 0, 0, false, 0, new byte[262144]) is not null, "a picture of exactly the limit goes");
        h.Expect(FrameEnvelope.Encode(identity, 0, 0, 0, false, 0, new byte[262145]) is null, "one byte more is refused here, never sent to be refused by the relay");
        h.Expect(FrameEnvelope.Encode(identity, 0, 0, 0, false, 0, []) is null, "and an empty picture is never a frame");
        h.Expect(FrameEnvelope.Encode(identity, 4, 0, 0, false, 0, picture) is null && FrameEnvelope.Encode(identity, -1, 0, 0, false, 0, picture) is null, "nor is a fifth display or a negative one (ADR-0024)");
        h.Expect(FrameEnvelope.Encode(identity, 0, 0, -1, false, 0, picture) is null, "nor a moment before the epoch");
        held.Release();
        h.Expect(FrameEnvelope.Encode(identity, 0, 0, 0, false, 0, picture) is null, "and once its membership is released, no frame is made under it, whoever asks");
    }

    private static void Configuration(Harness h)
    {
        h.Section("a capture configuration is read after the schema copy, and refused for what the copy cannot say (ADR-0077 decision 6)");

        InboundMessages inbound = InboundMessages.ForThisAgent();
        Guid membership = Guid.NewGuid();
        (CaptureConfiguration? read, string? refusal) = Read(inbound, Config(membership, 2000, 30000, """[{"displayIndex":0,"mode":"normal"},{"displayIndex":1,"mode":"focused","maxWidthPx":1200}]"""));
        h.Expect(read is not null && refusal is null, "a configuration the relay sends is read");
        h.Expect(read is { CeilingMs: 2000, KeyframeMs: 30000, Scope: CaptureScope.FullDesktop } && read.Membership == membership, "with its membership, scope, ceiling and floor");
        h.Expect(read is not null && read.Modes[0] == DisplayMode.Normal && read.Modes[1] == DisplayMode.Focused && read.MaximumWidths.TryGetValue(1, out int named) && named == 1200 && !read.MaximumWidths.ContainsKey(0), "and each display's mode and any width the server names");
        h.Expect(Read(inbound, Config(membership, 1000, 30000, """[{"displayIndex":0,"mode":"normal"}]""")).Configuration is null, "a one-second ceiling with no display focused is refused, as the relay's own schema refuses it");
        h.Expect(Read(inbound, Config(membership, 1999, 30000, """[{"displayIndex":0,"mode":"keyframe"}]""")).Configuration is null, "so is anything under two seconds");
        h.Expect(Read(inbound, Config(membership, 1000, 30000, """[{"displayIndex":0,"mode":"focused"}]""")).Configuration is not null, "while a focused display may have its one second");
        h.Expect(Read(inbound, Config(membership, 2000, 30000, """[{"displayIndex":0,"mode":"normal"},{"displayIndex":0,"mode":"focused"}]""")).Configuration is null, "a display named twice is refused, never resolved by guessing which was meant");
        h.Expect(Read(inbound, Config(membership, 2000, 30000, """[{"displayIndex":0,"mode":"normal"}]""").Replace("FULL_DESKTOP", "STUDY_WINDOWS", StringComparison.Ordinal)).Configuration?.Scope == CaptureScope.StudyWindows, "a study room's scope is read as such");
        h.Expect(inbound.Accept(Encoding.UTF8.GetBytes(Config(membership, 999, 30000, """[{"displayIndex":0,"mode":"focused"}]"""))) is RefusedMessage, "and what the copy can say, a ceiling under a second, the copy refuses first");

        // Read without the copy before it, as a careless caller might: it holds the same ranges itself.
        h.Expect(Direct(Config(membership, 2000, 30000, """[{"displayIndex":4,"mode":"normal"}]""")) is null && Direct(Config(membership, 2000, 30000, """[{"displayIndex":-1,"mode":"normal"}]""")) is null, "read on its own, a fifth display or a negative one is refused");
        h.Expect(Direct(Config(membership, 2000, 30000, """[{"displayIndex":0,"mode":"normal","maxWidthPx":15361}]""")) is null, "and so is a width past the schema's 15,360");
        h.Expect(Direct(Config(membership, 2000, 30001, """[{"displayIndex":0,"mode":"normal"}]""")) is null && Direct(Config(membership, 2000, 0, """[{"displayIndex":0,"mode":"normal"}]""")) is null, "and a floor past 30 seconds or of nothing");

        CaptureConfiguration good = Configuration(membership);
        h.Expect(CaptureConfiguration.Problem(good) is null, "a configuration made in code with sane values passes the same rules");
        h.Expect(CaptureConfiguration.Problem(good with { CeilingMs = 0 }) is not null && CaptureConfiguration.Problem(good with { KeyframeMs = -1 }) is not null, "one made with no ceiling or a negative floor does not");
        h.Expect(CaptureConfiguration.Problem(good with { Modes = new Dictionary<int, DisplayMode>() }) is not null, "nor one with no display");
    }

    private static void Boundary(Harness h)
    {
        h.Section("nothing is captured without an active membership the agent holds (W35-S5-AC2, ADR-0006)");

        var source = new FakeSource();
        var loop = new CaptureLoop(source);
        h.Expect(loop.Tick(0).Count == 0 && source.Captures.Count == 0, "a loop never started captures nothing, however often it ticks");

        var held = new HeldMembership(Guid.NewGuid());
        CaptureConfiguration other = Configuration(Guid.NewGuid());
        h.Equal(loop.Start(held, other, _one), StartOutcome.WrongMembership, "a configuration naming another membership starts nothing");
        h.Expect(loop.Tick(0).Count == 0 && source.Captures.Count == 0 && !loop.IsCapturing, "and nothing is captured after it");

        var released = new HeldMembership(Guid.NewGuid());
        released.Release();
        h.Equal(loop.Start(released, Configuration(released.Id), _one), StartOutcome.MembershipNotActive, "a released membership starts nothing");
        h.Expect(loop.Tick(0).Count == 0 && source.Captures.Count == 0, "and captures nothing");
        h.Equal(loop.Start(held, Configuration(held.Id) with { CeilingMs = 0 }, _one), StartOutcome.InvalidConfiguration, "nor does a configuration made in code that breaks the rules");
        h.Expect(loop.Tick(0).Count == 0 && source.Captures.Count == 0, "and nothing is captured after that either");

        h.Equal(loop.Start(held, Configuration(held.Id), _one), StartOutcome.Started, "the membership held, named by its configuration, starts capture");
        IReadOnlyList<CaptureTick> started = loop.Tick(0);
        h.Expect(started is [FrameReady] && source.Captures.Count == 1 && loop.IsCapturing, "which captures");
        h.Expect(started is [FrameReady { Frame.Membership: var bound }] && ReferenceEquals(bound, held), "and the frame is bound to the membership it was captured under");
        h.Equal(loop.Start(new HeldMembership(Guid.NewGuid()), other, _one), StartOutcome.WrongMembership, "a second start naming the wrong membership is refused");
        h.Expect(loop.IsCapturing && loop.Tick(2000).Count == 1 && source.Captures.Count == 2, "and leaves the capture already running as it was");
        h.Equal(loop.Reconfigure(other), ReconfigureOutcome.WrongMembership, "a configuration for another membership is refused while capturing");
        h.Equal(loop.Reconfigure(Configuration(held.Id) with { Scope = CaptureScope.StudyWindows }), ReconfigureOutcome.WrongScope, "and so is one that would change the room's scope");
        h.Equal(loop.Reconfigure(Configuration(held.Id) with { KeyframeMs = 0 }), ReconfigureOutcome.InvalidConfiguration, "and one that breaks the rules");
        h.Equal(loop.Reconfigure(Configuration(held.Id) with { CeilingMs = 4000 }), ReconfigureOutcome.Applied, "while one for the membership held, in its scope, applies");

        held.Release();
        int before = source.Captures.Count;
        h.Expect(loop.Tick(60_000).Count == 0 && source.Captures.Count == before, "once the membership is released, the next tick captures nothing, though nobody stopped the loop");
        h.Expect(!loop.IsCapturing && loop.Displays.Count == 0, "and the loop has stopped itself");
        h.Equal(loop.Reconfigure(Configuration(held.Id)), ReconfigureOutcome.NotCapturing, "a configuration after that starts nothing again");
        h.Equal(loop.Start(held, Configuration(held.Id), _one), StartOutcome.MembershipNotActive, "nor can a released membership be started again");
        h.Expect(loop.Tick(120_000).Count == 0 && source.Captures.Count == before, "and nothing more is captured");

        var stopped = new CaptureLoop(source);
        var again = new HeldMembership(Guid.NewGuid());
        stopped.Start(again, Configuration(again.Id), _one);
        stopped.Stop();
        before = source.Captures.Count;
        h.Expect(stopped.Tick(0).Count == 0 && source.Captures.Count == before, "a stopped loop captures nothing either");

        // A release from another thread while a tick is under way: the display being captured is the last.
        var midway = new FakeSource();
        var racing = new CaptureLoop(midway);
        var leaving = new HeldMembership(Guid.NewGuid());
        racing.Start(leaving, Configuration(leaving.Id), Displays(4));
        midway.OnCapture = display =>
        {
            if (display == 1)
            {
                leaving.Release();
            }
        };
        IReadOnlyList<CaptureTick> partial = racing.Tick(0);
        h.Expect(partial.Count == 0 && midway.Captures.Select(c => c.Display).SequenceEqual([0, 1]), "a release in the middle of a tick hands on no frame, and no display after it is captured");
        h.Expect(!racing.IsCapturing, "and the loop stops");
    }

    private static void Cadence(Harness h)
    {
        h.Section("change-driven: never faster than the ceiling, a keyframe at the floor, a hidden tile only at the floor (W35-S5-AC3)");

        var source = new FakeSource();
        var loop = new CaptureLoop(source);
        var held = new HeldMembership(Guid.NewGuid());
        loop.Start(held, Configuration(held.Id), _one);

        h.Expect(loop.Tick(0) is [FrameReady { Frame.IsKeyframe: true }], "the first frame after the start is sent, and is a keyframe");
        source.Level = 200;
        h.Expect(loop.Tick(1999) is [NothingToSend] && source.Captures.Count == 1, "under the two-second ceiling nothing is even captured, however much changed");
        h.Expect(loop.Tick(2000) is [FrameReady { Frame.IsKeyframe: false }], "at the ceiling a changed screen is sent, not as a keyframe");
        h.Expect(loop.Tick(4000) is [NothingToSend] && source.Captures.Count == 3, "an unchanged one is captured and judged, and nothing is sent");
        h.Expect(loop.Tick(31_999) is [NothingToSend], "nor before the floor");
        h.Expect(loop.Tick(32_000) is [FrameReady { Frame.IsKeyframe: true, Frame.ChangeScore: 0 }], "at the 30-second floor an unchanged screen is sent as a keyframe, so a still screen is told from a dead feed");

        var hidden = new FakeSource();
        var tile = new CaptureLoop(hidden);
        var member = new HeldMembership(Guid.NewGuid());
        tile.Start(member, Configuration(member.Id, DisplayMode.Keyframe), _one);
        tile.Tick(0);
        hidden.Level = 99;
        for (long at = 2000; at < 30_000; at += 2000)
        {
            tile.Tick(at);
        }

        h.Equal(hidden.Captures.Count, 1, "a hidden tile is not captured at all between floors, so it costs the computer nothing either");
        h.Expect(tile.Tick(30_000) is [FrameReady { Frame.IsKeyframe: true }] && hidden.Captures.Count == 2, "and is captured and sent at the floor");

        var mixed = new FakeSource();
        var near = new CaptureLoop(mixed);
        var watched = new HeldMembership(Guid.NewGuid());
        near.Start(watched, Configuration(watched.Id) with { CeilingMs = 1000, Modes = new Dictionary<int, DisplayMode> { [0] = DisplayMode.Focused, [1] = DisplayMode.Normal } }, Displays(2));
        near.Tick(0);
        mixed.Level = 50;
        IReadOnlyList<CaptureTick> second = near.Tick(1000);
        h.Expect(second[0] is FrameReady, "a focused display may go every second when its configuration says so");
        h.Expect(second[1] is NothingToSend && mixed.Captures.Count(c => c.Display == 1) == 1, "while the display beside it that is not focused still waits its two seconds (ADR-0016)");

        // @ac(W44-S2-AC9) The independent review before the first release to a family (W35-S18-AC6, R3-4): a floor the relay set under the ceiling made every
        // tick a floor tick, so a display that was not focused was captured and sent as a keyframe at every tick, changed or not, and a hidden
        // tile with it: the data budget (ADR-0016) and PRIVACY.md's "at most one every two seconds" broken by a number the relay chose. The
        // floor is never shorter than the ceiling.
        var quick = new FakeSource();
        var fast = new CaptureLoop(quick);
        var asked = new HeldMembership(Guid.NewGuid());
        fast.Start(asked, Configuration(asked.Id) with { KeyframeMs = 1 }, _one);
        _ = fast.Tick(0);
        h.Expect(fast.Tick(500) is [NothingToSend] && fast.Tick(1999) is [NothingToSend] && quick.Captures.Count == 1, "a floor of a millisecond from the relay sends nothing more often than the two-second ceiling, changed or not");
        h.Expect(fast.Tick(2000) is [FrameReady { Frame.IsKeyframe: true }], "and at the ceiling an unchanged screen goes, as that floor's keyframe");
        var unseenQuick = new FakeSource();
        var hiddenFast = new CaptureLoop(unseenQuick);
        var hiddenAsked = new HeldMembership(Guid.NewGuid());
        hiddenFast.Start(hiddenAsked, Configuration(hiddenAsked.Id, DisplayMode.Keyframe) with { KeyframeMs = 1 }, _one);
        _ = hiddenFast.Tick(0);
        h.Expect(hiddenFast.Tick(1000) is [NothingToSend] && unseenQuick.Captures.Count == 1, "and a hidden tile is not captured or sent at every tick either");

        var many = new FakeSource();
        var four = new CaptureLoop(many);
        var all = new HeldMembership(Guid.NewGuid());
        four.Start(all, Configuration(all.Id), [.. Displays(4), new DisplayInfo(4, "five", 1920, 1080, false), new DisplayInfo(-1, "none", 1920, 1080, false), new DisplayInfo(1, "twice", 1920, 1080, false)]);
        h.Expect(four.Displays.SequenceEqual([0, 1, 2, 3]), "every display is its own stream, at most four, each once (ADR-0024)");
        h.Expect(four.Tick(0).Select(t => t.DisplayIndex).SequenceEqual([0, 1, 2, 3]) && many.Captures.Select(c => c.Display).SequenceEqual([0, 1, 2, 3]), "and each is captured on its own");
        four.DisplaysChanged([.. Displays(4).Where(d => d.Index is 0 or 2)]);
        h.Expect(four.Displays.SequenceEqual([0, 2]), "a display that goes is forgotten");
        four.DisplaysChanged(Displays(3));
        h.Expect(four.Tick(2000).Single(t => t.DisplayIndex == 1) is FrameReady { Frame.IsKeyframe: true }, "and one that comes back is sent at once");
    }

    private static void Widths(Harness h)
    {
        h.Section("each frame is captured at the width it is sent at, never wider than the display (W35-S5-AC4, ADR-0067)");

        h.Expect(CaptureLoop.MaximumWidth(DisplayMode.Normal, null) == 800 && CaptureLoop.MaximumWidth(DisplayMode.Keyframe, null) == 800, "a tile is 800 pixels");
        h.Equal(CaptureLoop.MaximumWidth(DisplayMode.Focused, null), 1600, "a focused display 1,600");
        h.Equal(CaptureLoop.MaximumWidth(DisplayMode.Normal, 1200), 1200, "and the server's width when it names one");

        var source = new FakeSource();
        var loop = new CaptureLoop(source);
        var held = new HeldMembership(Guid.NewGuid());
        CaptureConfiguration config = Configuration(held.Id) with
        {
            Modes = new Dictionary<int, DisplayMode> { [0] = DisplayMode.Normal, [1] = DisplayMode.Focused, [2] = DisplayMode.Normal, [3] = DisplayMode.Focused },
            MaximumWidths = new Dictionary<int, int> { [2] = 1200 },
        };
        DisplayInfo[] displays = [new(0, "a", 1920, 1080, true), new(1, "b", 2560, 1440, false), new(2, "c", 1920, 1080, false), new(3, "d", 1366, 768, false)];
        loop.Start(held, config, displays);
        loop.Tick(0);
        h.Expect(source.Captures.Select(c => c.Width).SequenceEqual([800, 1600, 1200, 1366]), "the source is asked for no more than each display is sent at, and a focused display narrower than 1,600 for its own width");
        h.Expect(source.Encoded.Select(e => e.Width).SequenceEqual([800, 1600, 1200, 1366]), "and each picture is encoded at that width");

        // @ac(W35-S22-AC10) When a proctor leaves the focused view, the server's normal configuration brings the display back to a tile's
        // width and the two-second ceiling, with nothing else asked (W4-S3-AC4).
        h.Section("focus ended: the display goes back to a tile's width and the two-second ceiling (W35-S22-AC10, as W4-S3-AC4)");
        var focusedSource = new FakeSource();
        var focusLoop = new CaptureLoop(focusedSource);
        var watched = new HeldMembership(Guid.NewGuid());
        CaptureConfiguration focused = Configuration(watched.Id) with { CeilingMs = 1000, Modes = new Dictionary<int, DisplayMode> { [0] = DisplayMode.Focused } };
        DisplayInfo[] wide = [new(0, "wide", 2560, 1440, true)];
        focusLoop.Start(watched, focused, wide);
        focusLoop.Tick(0);
        focusedSource.Level = 40;
        h.Expect(focusLoop.Tick(1000) is [FrameReady] && focusedSource.Captures[^1].Width == 1600, "focused: a changed screen every second, at 1,600 pixels");
        h.Expect(focusLoop.Reconfigure(Configuration(watched.Id)) == ReconfigureOutcome.Applied, "the normal configuration, sent when the proctor leaves the focused view, is applied");
        focusedSource.Level = 80;
        h.Expect(focusLoop.Tick(2000) is [NothingToSend], "a second after the last picture, a changed screen now waits: the ceiling is two seconds again");
        h.Expect(focusLoop.Tick(3000) is [FrameReady] && focusedSource.Captures[^1].Width == 800 && focusedSource.Encoded[^1].Width == 800, "at two seconds it is sent, captured and encoded at a tile's 800 pixels again");
    }

    private static void StillKeyframe(Harness h)
    {
        h.Section("a still keyframe only for the membership being captured, at most once every five seconds (ADR-0071)");

        var source = new FakeSource();
        var loop = new CaptureLoop(source);
        var held = new HeldMembership(Guid.NewGuid());
        h.Expect(!loop.ForceKeyframe(held.Id, 0), "a request while nothing is captured does nothing");
        loop.Start(held, Configuration(held.Id), _one);
        loop.Tick(0);
        h.Expect(!loop.ForceKeyframe(Guid.NewGuid(), 1000), "a request naming another membership is refused");
        h.Expect(loop.Tick(1000) is [NothingToSend], "and changes nothing");
        h.Expect(loop.ForceKeyframe(held.Id, 1000), "one naming the membership held is honoured");
        h.Expect(loop.Tick(1000) is [FrameReady { Frame.IsKeyframe: true }], "and the display is sent at once, unchanged and inside the ceiling");
        h.Expect(!loop.ForceKeyframe(held.Id, 5999), "another inside five seconds is refused");
        h.Expect(loop.ForceKeyframe(held.Id, 6000), "and one five seconds on is honoured");
        held.Release();
        int before = source.Captures.Count;
        h.Expect(!loop.ForceKeyframe(held.Id, 20_000) && loop.Tick(20_000).Count == 0 && source.Captures.Count == before, "after a release, no request captures anything");
    }

    private static void KeptPictures(Harness h)
    {
        h.Section("a kept picture is reused only while Windows says nothing changed, and forgotten at every change of what is captured (ADR-0082)");

        var source = new FakeSource();
        var loop = new CaptureLoop(source);
        var held = new HeldMembership(Guid.NewGuid());
        loop.Start(held, Configuration(held.Id), _one);
        int afterStart = source.Discards;
        h.Expect(afterStart >= 1, "a start forgets every picture kept from before, so one made for another membership or scope is never reused");
        loop.Tick(0);
        source.Unchanged = true;
        h.Expect(loop.Tick(2000) is [NothingToSend] && source.Planes == 1, "when Windows says nothing changed, the kept picture is not even compared again");
        h.Expect(loop.Tick(32_000) is [FrameReady { Frame.IsKeyframe: true }], "and at the floor it goes as the keyframe, Windows having confirmed it is what the screen shows");
        loop.Reconfigure(Configuration(held.Id) with { CeilingMs = 3000 });
        h.Expect(source.Discards > afterStart, "a new configuration forgets them");
        int afterReconfigure = source.Discards;
        loop.ForceKeyframe(held.Id, 40_000);
        h.Expect(source.Discards > afterReconfigure, "so does a still-keyframe request, so the proctor is sent a picture made now");
        int afterForce = source.Discards;
        loop.DisplaysChanged(Displays(2));
        h.Expect(source.Discards > afterForce, "and a change of displays");
        int afterDisplays = source.Discards;
        loop.Stop();
        h.Expect(source.Discards > afterDisplays, "and a stop");

        var failing = new FakeSource();
        var retry = new CaptureLoop(failing);
        var member = new HeldMembership(Guid.NewGuid());
        retry.Start(member, Configuration(member.Id), _one);
        failing.Sizes.Enqueue(1_000_000);
        failing.Sizes.Enqueue(1_000_000);
        failing.Sizes.Enqueue(1_000_000);
        h.Expect(retry.Tick(0) is [CaptureFailed], "a picture that could not be sent");
        failing.Unchanged = true;
        h.Expect(retry.Tick(1) is [FrameReady], "is tried again at once, though Windows says nothing changed, since it was never sent");
    }

    private static void GapsAndFailures(Harness h)
    {
        h.Section("a study room's missing window and an interruption are reported, never filled with something else (ADR-0020, W35-S5-AC8)");

        var source = new FakeSource { Throw = new NoStudyWindowException() };
        var loop = new CaptureLoop(source);
        var held = new HeldMembership(Guid.NewGuid());
        loop.Start(held, Configuration(held.Id) with { Scope = CaptureScope.StudyWindows }, _one);
        h.Expect(loop.Tick(0) is [ScopeGap { Reason: "no_study_window" }] && source.Encoded.Count == 0, "no study window is a gap with the schema's reason, and nothing is encoded in its place");
        h.Expect(source.Captures.All(c => c.Scope == CaptureScope.StudyWindows), "the source was asked for the study windows only, never the desktop");

        source.Throw = new CaptureInterruptedException();
        h.Expect(loop.Tick(2000) is [Interrupted] && loop.IsInterrupted, "a locked screen or the secure desktop interrupts capture, and the loop says so for the beat");
        h.Expect(loop.Tick(4000) is [Interrupted] && source.Encoded.Count == 0, "for as long as it lasts, and nothing is sent meanwhile");
        source.Throw = new NoStudyWindowException();
        h.Expect(loop.Tick(6000) is [ScopeGap] && !loop.IsInterrupted, "and once the screen is back, the beat no longer says locked, whatever the room's window is doing");

        var plain = new FakeSource();
        var resumed = new CaptureLoop(plain);
        var member = new HeldMembership(Guid.NewGuid());
        resumed.Start(member, Configuration(member.Id), _one);
        resumed.Tick(0);
        plain.Throw = new CaptureInterruptedException();
        resumed.Tick(2000);
        plain.Throw = null;
        plain.AlwaysUnchanged = true;
        h.Expect(resumed.Tick(4000) is [FrameReady { Frame.IsKeyframe: false }] && !resumed.IsInterrupted, "when it ends, the first picture is sent at once, though it looks as it did, since what happened meanwhile is unknown");

        var big = new FakeSource();
        var heavy = new CaptureLoop(big);
        var large = new HeldMembership(Guid.NewGuid());
        heavy.Start(large, Configuration(large.Id), _one);
        big.Sizes.Enqueue(300_000);
        big.Sizes.Enqueue(280_000);
        big.Sizes.Enqueue(100_000);
        h.Expect(heavy.Tick(0) is [FrameReady { Frame.Picture.Length: 100_000 }], "a picture over the envelope's limit is made again smaller, and goes");
        h.Expect(big.Encoded.Select(e => (e.Width, e.Quality)).SequenceEqual([(800, 60), (800, 35), (400, 35)]), "first at a lower quality, then at half the width");
        big.Level = 77;
        big.Sizes.Enqueue(1_000_000);
        big.Sizes.Enqueue(1_000_000);
        big.Sizes.Enqueue(1_000_000);
        h.Expect(heavy.Tick(2000) is [CaptureFailed], "one still too large is a failure, never sent");
        h.Expect(heavy.Tick(2001) is [FrameReady], "and is not counted as sent, so the next tick tries again at once");

        // @ac(W60-S5-AC4) Nothing drawn on a display yet is no picture yet, never a failure (O25), and the first one is sent when it comes.
        var still = new FakeSource { Throw = new Toesig.Agent.Core.Capture.Windows.NoPictureYetException() };
        var waiting = new CaptureLoop(still);
        var waited = new HeldMembership(Guid.NewGuid());
        waiting.Start(waited, Configuration(waited.Id), _one);
        h.Expect(waiting.Tick(0) is [NoPictureYet { DisplayIndex: 0 }] && !waiting.IsInterrupted, "a display Windows has drawn nothing on yet: no picture yet, and neither a failure nor an interruption");
        still.Throw = null;
        h.Expect(waiting.Tick(1) is [FrameReady { Frame.IsKeyframe: true }], "and its first picture goes at the next tick, whole");

        var broken = new FakeSource { Throw = new InvalidOperationException("a message that may hold a path") };
        var failing = new CaptureLoop(broken);
        var any = new HeldMembership(Guid.NewGuid());
        failing.Start(any, Configuration(any.Id), Displays(2));
        h.Expect(failing.Tick(0) is [CaptureFailed { Reason: "InvalidOperationException" }, CaptureFailed], "a source failing unforeseen is a failure named by its kind, never its message");
        broken.Throw = null;
        broken.EncodeThrow = new InvalidOperationException("the codec's own words");
        h.Expect(failing.Tick(1) is [CaptureFailed { Reason: "InvalidOperationException" }, CaptureFailed { Reason: "InvalidOperationException" }], "and so is a picture that fails to encode, every display still given its tick");
        broken.EncodeThrow = null;
        h.Expect(failing.Tick(2) is [FrameReady, FrameReady], "and the loop goes on");
    }

    private static void Gate(Harness h)
    {
        h.Section("frames in flight are bounded, and nothing is sent after a clear (W35-S5-AC7, as W28-S2)");

        var gate = new FrameGate();
        int generation = gate.Generation;
        h.Expect(gate.Admit(generation) && gate.Admit(generation) && gate.Admit(generation), "three frames may be in flight");
        h.Expect(!gate.Admit(generation), "a fourth waits");
        gate.Done(generation);
        h.Expect(gate.Admit(generation), "and goes once one is written");
        int next = gate.Clear();
        h.Expect(!gate.Admit(generation) && gate.InFlight == 0, "after a clear, no frame of before is admitted");
        gate.Done(generation);
        h.Expect(gate.InFlight == 0 && gate.Admit(next), "a frame of before finishing changes nothing, and the new generation goes");
    }

    private static void Messages(Harness h)
    {
        h.Section("the topology at connect and on change, and a scope gap, each meet the schema copy (W35-S5-AC5)");

        var held = new HeldMembership(Guid.NewGuid());
        var identity = new FrameIdentity(_tenant, _device, held);
        byte[]? one = CaptureMessages.Topology(identity, [new DisplayInfo(0, @"\\.\DISPLAY1", 1920, 1080, true)]);
        h.Expect(one is not null && CaptureMessages.TopologyProblem(one) is null, "one display's topology meets the schema");
        DisplayInfo[] six = [.. Enumerable.Range(0, 6).Select(i => new DisplayInfo(i, $"d{i}", 1280, 720, i == 0)), new DisplayInfo(2, "again", 1280, 720, false)];
        byte[]? capped = CaptureMessages.Topology(identity, six);
        h.Expect(capped is not null && CaptureMessages.TopologyProblem(capped) is null && JsonDocument.Parse(capped).RootElement.GetProperty("displays").GetArrayLength() == 4, "six displays, one named twice, are reported as the four captured, each once");
        byte[]? named = CaptureMessages.Topology(identity, [new DisplayInfo(0, new string('x', 300), 1920, 1080, true)]);
        h.Expect(named is not null && CaptureMessages.TopologyProblem(named) is null, "a long name from Windows is cut to the schema's length, so the topology still goes");
        byte[]? unnamed = CaptureMessages.Topology(identity, [new DisplayInfo(0, "", 1920, 1080, true)]);
        h.Expect(unnamed is not null && CaptureMessages.TopologyProblem(unnamed) is null, "and one with no name is given one");
        h.Expect(CaptureMessages.Topology(identity, []) is null, "no display, no topology");
        h.Expect(_reasons.All(r => CaptureMessages.ScopeGap(identity, r) is { } gap && CaptureMessages.ScopeGapProblem(gap) is null), "a scope gap for each of the schema's reasons meets it");
        h.Expect(CaptureMessages.ScopeGap(identity, "screen_locked") is { } odd && CaptureMessages.ScopeGapProblem(odd) is not null, "and one for a reason the schema does not have would be refused before it is sent");
        held.Release();
        h.Expect(CaptureMessages.Topology(identity, _one) is null && CaptureMessages.ScopeGap(identity, "no_study_window") is null, "once the membership is released, neither is made");
    }

    private static (CaptureConfiguration? Configuration, string? Refusal) Read(InboundMessages inbound, string json) =>
        inbound.Accept(Encoding.UTF8.GetBytes(json)) is AcceptedMessage accepted ? CaptureConfiguration.Read(accepted.Body) : (null, "refused by the schema");

    private static CaptureConfiguration? Direct(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return CaptureConfiguration.Read(document.RootElement).Configuration;
    }

    private static string Config(Guid membership, int ceiling, int keyframe, string displays) =>
        $$"""{"type":"captureConfig","membershipId":"{{membership:D}}","captureScope":"FULL_DESKTOP","ceilingMs":{{ceiling}},"keyframeMs":{{keyframe}},"displays":{{displays}}}""";

    private static CaptureConfiguration Configuration(Guid membership, DisplayMode mode = DisplayMode.Normal) =>
        new(membership, CaptureScope.FullDesktop, 2000, 30000, new Dictionary<int, DisplayMode> { [0] = mode, [1] = mode, [2] = mode, [3] = mode }, new Dictionary<int, int>());

    private static DisplayInfo[] Displays(int count) => [.. Enumerable.Range(0, count).Select(i => new DisplayInfo(i, $"display {i}", 1920, 1080, i == 0))];

    private static byte[] Plane(int value) => Enumerable.Repeat((byte)value, ChangeDetector.PlaneWidth * ChangeDetector.PlaneHeight).ToArray();

    // A plane at one level with its first cells at another.
    private static byte[] Cells(int baseLevel, int count, int value)
    {
        byte[] plane = Plane(baseLevel);
        for (int i = 0; i < count; i++)
        {
            plane[i] = (byte)value;
        }

        return plane;
    }

    /// <summary>
    /// A source that captures nothing: it records what it was asked for and hands back a plane of one level. The JPEG it makes is as
    /// large as the next size queued, or 1,000 bytes.
    /// </summary>
    private sealed class FakeSource : ICaptureSource
    {
        private bool _fresh = true;

        public List<(int Display, CaptureScope Scope, int Width)> Captures { get; } = [];

        public List<(int Width, int Quality)> Encoded { get; } = [];

        public Queue<int> Sizes { get; } = new();

        public int Discards { get; private set; }

        public int Planes { get; private set; }

        public byte Level { get; set; }

        public bool Unchanged { get; set; }

        /// <summary>Claims no change even when a real source could not, to show the loop does not believe it after a gap.</summary>
        public bool AlwaysUnchanged { get; set; }

        public Exception? Throw { get; set; }

        public Exception? EncodeThrow { get; set; }

        public Action<int>? OnCapture { get; set; }

        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth)
        {
            Captures.Add((displayIndex, scope, maximumWidth));
            OnCapture?.Invoke(displayIndex);
            if (Throw is { } problem)
            {
                _fresh = true;
                throw problem;
            }

            bool unchanged = AlwaysUnchanged || (Unchanged && !_fresh);
            _fresh = false;
            return new Surface(this, Level, unchanged);
        }

        public void Discard()
        {
            Discards++;
            _fresh = true;
        }

        private sealed class Surface(FakeSource owner, byte level, bool unchanged) : ICaptureSurface
        {
            public bool Unchanged => unchanged;

            public byte[] Greyscale(int width, int height)
            {
                owner.Planes++;
                return Enumerable.Repeat(level, width * height).ToArray();
            }

            public byte[] Jpeg(int maximumWidth, int quality)
            {
                owner.Encoded.Add((maximumWidth, quality));
                if (owner.EncodeThrow is { } problem)
                {
                    throw problem;
                }

                return new byte[owner.Sizes.Count > 0 ? owner.Sizes.Dequeue() : 1000];
            }

            public void Dispose()
            {
            }
        }
    }
}
