using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S7-AC1) @ac(W35-S6-AC2) @ac(W35-S5-AC2) The effects of an admission and a release (ADR-0015, ADR-0033): each reported, none
/// acknowledged that was not applied; capture never started without the indicator naming this room on the screen; the indicator never
/// cleared while capture runs; a release that can only stop, clear and lift, and a membership released never captured again; a second
/// membership never captured while one is held; and the acknowledgements meeting the schema copy. With an indicator and capture that
/// record what they are asked.
/// </summary>
internal static class MembershipEffectsTests
{
    private static readonly string[] _admit = [MembershipEffects.IndicatorShow, MembershipEffects.CaptureStart];
    private static readonly string[] _release = [MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear];

    public static void Run(Harness h)
    {
        h.Section("an admission shows the indicator naming its room, then captures under its membership (W35-S7-AC1, CLAUDE.md section 8)");

        var indicator = new FakeIndicator();
        var capture = new FakeCapture();
        var effects = new MembershipEffects(indicator, capture);
        var admission = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        EffectOutcome admitted = effects.ApplyAdmission(admission, _admit);
        h.Expect(admitted.Applied.SequenceEqual(_admit) && admitted.Failed.Count == 0, "both applied and said so");
        h.Expect(indicator.Shown is { } shown && shown.Lines[0] == "Grade 9 Mathematics", "the indicator names the room the admission named");
        h.Expect(capture.StartedFor?.Id == admission.Membership && capture.StartedFor.IsActive && capture.Scope == CaptureScope.FullDesktop, "capture started under the membership the admission named, in its scope");
        h.Expect(effects.Held == capture.StartedFor, "and that membership is the one held");
        h.Expect(effects.ApplyAdmission(admission, _admit).Failed.Count == 0 && capture.Starts == 1, "the same admission again changes nothing and starts nothing twice");

        h.Section("no capture without the indicator naming this room on the screen, asked of the screen (CLAUDE.md section 8)");

        var refusing = new MembershipEffects(new FakeIndicator { Refuses = true }, new FakeCapture());
        EffectOutcome refused = refusing.ApplyAdmission(Fresh(), _admit);
        h.Expect(refused.Failed.Select(f => f.Effect).SequenceEqual(_admit) && refusing.Held is null, "an indicator that would not show: both reported failed, and nothing captured or held");
        h.Expect(refused.Failed.All(f => f.Detail.Length is > 0 and <= 200), "each with its reason, within the schema's 200 characters");
        var blind = new FakeCapture();
        var covered = new MembershipEffects(new FakeIndicator { Covered = true }, blind);
        EffectOutcome unseen = covered.ApplyAdmission(Fresh(), _admit);
        h.Expect(unseen.Applied.SequenceEqual([MembershipEffects.IndicatorShow]) && unseen.Failed.Single().Effect == MembershipEffects.CaptureStart && blind.StartedFor is null, "an indicator shown but no longer seen when capture would start: capture refused");
        var early = new FakeCapture();
        h.Expect(new MembershipEffects(new FakeIndicator(), early).ApplyAdmission(Fresh(), [MembershipEffects.CaptureStart]).Failed.Count == 1 && early.StartedFor is null, "capture asked for with no indicator shown for it: refused");
        var failing = new FakeCapture { Fails = true };
        var broken = new MembershipEffects(new FakeIndicator(), failing);
        h.Expect(broken.ApplyAdmission(Fresh(), _admit).Failed.Single().Effect == MembershipEffects.CaptureStart && broken.Held is null, "capture that could not start: reported failed, and no membership held for it");
        var throwing = new MembershipEffects(new FakeIndicator(), new FakeCapture { Throws = true });
        EffectOutcome thrown = throwing.ApplyAdmission(Fresh(), _admit);
        h.Expect(thrown.Failed.Single().Detail == "CAPTURE_START failed: InvalidOperationException", "capture that throws: reported failed by its kind, and the acknowledgement still goes");
        var wordy = new MembershipEffects(new FakeIndicator { Refuses = true, Message = new string('w', 300) }, new FakeCapture());
        h.Expect(wordy.ApplyAdmission(Fresh(), [MembershipEffects.IndicatorShow]).Failed.Single().Detail.Length == 200, "a reason longer than the schema allows is cut to its 200 characters");

        h.Section("a second membership is never captured while one is held, nor under another room's indicator (W35-S5-AC2)");

        var other = new Admission(Guid.NewGuid(), CaptureScope.StudyWindows, "Grade 10 History", null);
        EffectOutcome second = effects.ApplyAdmission(other, [MembershipEffects.CaptureStart]);
        h.Expect(second.Failed.Single().Effect == MembershipEffects.CaptureStart && capture.Starts == 1 && effects.Held?.Id == admission.Membership, "another membership's capture while one is held: refused, and the first goes on");
        EffectOutcome both = effects.ApplyAdmission(other, _admit);
        h.Expect(both.Failed.Select(f => f.Effect).SequenceEqual(_admit) && capture.Starts == 1 && indicator.Shown?.Lines[0] == "Grade 9 Mathematics", "even asking to show its own indicator first: neither applied, and the indicator still names the room being captured");
        var foreign = new FakeCapture();
        var naming = new MembershipEffects(new FakeIndicator(), foreign);
        Admission room = Fresh();
        naming.ApplyAdmission(room, [MembershipEffects.IndicatorShow]);
        h.Expect(naming.ApplyAdmission(Fresh(), [MembershipEffects.CaptureStart]).Failed.Count == 1 && foreign.StartedFor is null, "capture for a membership whose room the indicator does not name: refused");

        h.Section("a release stops capture before the indicator goes, can only stop, clear and lift, and its membership is never held again (W35-S7-AC1)");

        EffectOutcome released = effects.ApplyRelease(admission.Membership, [MembershipEffects.PolicyLift, MembershipEffects.IndicatorClear, MembershipEffects.CaptureStop]);
        h.Expect(capture.Order.SequenceEqual(["start", "stop"]) && indicator.Order.SequenceEqual(["show", "show", "clear"]), "capture stopped, then the indicator cleared");
        h.Expect(released.Applied.SequenceEqual([MembershipEffects.PolicyLift, MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear]) && released.Failed.Count == 0, "every effect applied and said, the stop before the clear");
        h.Expect(capture.StartedFor is { IsActive: false } && effects.Held is null, "the membership held is released and no longer held");
        EffectOutcome again = effects.ApplyAdmission(admission, _admit);
        h.Expect(again.Failed.Select(f => f.Effect).SequenceEqual(_admit) && capture.Starts == 1 && indicator.Shown is null, "an admission naming the released membership again: neither shown nor captured");

        var restart = new FakeCapture();
        var tricked = new MembershipEffects(new FakeIndicator(), restart);
        Admission tricky = Fresh();
        tricked.ApplyAdmission(tricky, _admit);
        EffectOutcome sneaky = tricked.ApplyRelease(tricky.Membership, [MembershipEffects.CaptureStop, MembershipEffects.CaptureStart, MembershipEffects.IndicatorShow, MembershipEffects.PolicyApply]);
        h.Expect(sneaky.Applied.SequenceEqual([MembershipEffects.CaptureStop]) && sneaky.Failed.Select(f => f.Effect).SequenceEqual([MembershipEffects.CaptureStart, MembershipEffects.IndicatorShow, MembershipEffects.PolicyApply]), "a release naming a start, a show or a policy: those refused as not part of a release");
        h.Expect(restart.Starts == 1 && !restart.IsCapturing && tricked.Held is null, "and capture stays stopped");

        var kept = new FakeCapture();
        var keptIndicator = new FakeIndicator();
        var steady = new MembershipEffects(keptIndicator, kept);
        Admission running = Fresh();
        steady.ApplyAdmission(running, _admit);
        EffectOutcome elsewhere = steady.ApplyRelease(Guid.NewGuid(), _release);
        h.Expect(elsewhere.Failed.Count == 0 && kept.IsCapturing && keptIndicator.IsShowing && steady.Held?.Id == running.Membership, "a release naming another membership: applied, being already true for it, and the membership captured is left as it was");

        var reshow = new FakeIndicator();
        var reshown = new FakeCapture();
        var resent = new MembershipEffects(reshow, reshown);
        Admission back = Fresh();
        resent.ApplyAdmission(back, _admit);
        reshow.Refuses = true;
        EffectOutcome unshown = resent.ApplyAdmission(back, _admit);
        h.Expect(unshown.Failed.Select(f => f.Effect).SequenceEqual(_admit) && !reshown.IsCapturing && resent.Held is null, "an admission re-sent for the membership captured whose indicator then fails to show: capture stops, never left running without it");

        var stuck = new FakeCapture { WillNotStop = true };
        var stuckIndicator = new FakeIndicator();
        var stubborn = new MembershipEffects(stuckIndicator, stuck);
        Admission hard = Fresh();
        stubborn.ApplyAdmission(hard, _admit);
        HeldMembership? before = stubborn.Held;
        EffectOutcome partial = stubborn.ApplyRelease(hard.Membership, _release);
        h.Expect(partial.Failed.Select(f => f.Effect).SequenceEqual(_release), "capture that will not stop: the stop reported failed, and the indicator is not cleared over it");
        h.Expect(stuckIndicator.IsShowing && before is { IsActive: false }, "the indicator stays on the screen, and the membership is ended all the same, so nothing more is captured under it");

        var idle = new MembershipEffects(new FakeIndicator(), new FakeCapture());
        h.Expect(idle.ApplyRelease(Guid.NewGuid(), [MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear, MembershipEffects.PolicyLift]).Failed.Count == 0, "a release of nothing running is applied whole: stopping what has stopped and lifting what was never applied are already true (ADR-0015)");
        h.Expect(idle.ApplyAdmission(Fresh(), [MembershipEffects.PolicyApply]).Failed.Single().Detail.Contains("not implemented", StringComparison.Ordinal), "while a policy is reported failed, never acknowledged: lifting is true only because applying always fails");
        h.Expect(idle.ApplyAdmission(Fresh(), ["SOMETHING_NEW"]).Failed.Single().Detail.Contains("does not know", StringComparison.Ordinal), "and an effect this build does not know is reported failed");

        h.Section("the acknowledgements say exactly what was and was not applied, and meet the schema copy");

        Guid tenant = Guid.NewGuid(), device = Guid.NewGuid();
        byte[] admitAck = MembershipAcks.Admit(tenant, device, admission.Membership, admitted);
        byte[] releaseAck = MembershipAcks.Release(tenant, device, hard.Membership, partial);
        h.Expect(MembershipAcks.AdmitProblem(admitAck) is null && MembershipAcks.ReleaseProblem(releaseAck) is null, "an admission's and a release's acknowledgement each meet the schema copy");
        using JsonDocument ack = JsonDocument.Parse(releaseAck);
        h.Expect(ack.RootElement.GetProperty("membershipId").GetString() == hard.Membership.ToString("D") && ack.RootElement.GetProperty("applied").GetArrayLength() == 0 && ack.RootElement.GetProperty("failed").GetArrayLength() == 2, "naming the membership, what was applied and what failed with its reason");
        byte[] invented = MembershipAcks.Admit(tenant, device, admission.Membership, new EffectOutcome([], [new FailedEffect("SOMETHING_NEW", "unknown")]));
        h.Expect(MembershipAcks.AdmitProblem(invented) is null, "an effect name the schema does not have is left out, so the acknowledgement still meets it and goes");

        h.Section("live video's line on the indicator: on only for the room it names, and gone with it (W35-S12-AC1, CLAUDE.md section 8)");

        var lineIndicator = new FakeIndicator();
        var lineCapture = new FakeCapture();
        var lineEffects = new MembershipEffects(lineIndicator, lineCapture);
        Admission watched = Fresh();
        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, true) is { } unnamed && unnamed.Contains("does not name this room", StringComparison.Ordinal), "before the indicator names the room, the line is refused, so live video does not start");
        _ = lineEffects.ApplyAdmission(watched, _admit);
        h.Expect(lineEffects.ShowLiveVideo(Guid.NewGuid(), true) is not null && lineIndicator.Shown?.LiveVideo == false, "nor for another membership than the one the indicator names");
        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, true) is null && lineIndicator.Shown?.Lines.Contains(IndicatorContent.LiveVideoLine) == true && lineEffects.SaysLiveVideo, "for the room it names, the indicator says enhanced screen view is on, and the icon's menu is told the same (@ac(W60-S5-AC5))");
        _ = lineEffects.ApplyAdmission(watched, _admit);
        h.Expect(lineIndicator.Shown?.LiveVideo == true, "and keeps saying so when the indicator is shown again for the same room");
        h.Expect(lineEffects.ShowLiveVideo(Guid.NewGuid(), false) is null && lineIndicator.Shown?.LiveVideo == true, "an off for another membership changes nothing");
        _ = lineEffects.ApplyAdmission(watched, _admit);
        h.Expect(lineIndicator.Shown?.LiveVideo == true, "not even at the banner's next showing");
        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, false) is null && lineIndicator.Shown?.LiveVideo == false && !lineEffects.SaysLiveVideo, "an off takes the line away, in the menu too");
        lineIndicator.Refuses = true;
        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, true) is not null && !lineEffects.SaysLiveVideo, "an indicator that will not change: refused, with why, so live video does not start");
        h.Expect(lineEffects.Held?.IsActive == true && lineCapture.IsCapturing, "and nothing else is changed from here: what is held and captured is the admission's and the release's to change");
        lineIndicator.Refuses = false;
        _ = lineEffects.ApplyAdmission(watched, _admit);
        h.Expect(lineIndicator.Shown?.LiveVideo == false, "shown again, the line it could not show is not claimed");

        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, true) is null, "the line on again");
        EffectOutcome stillOn = lineEffects.ApplyRelease(watched.Membership, _release);
        h.Expect(stillOn.Failed.Any(f => f.Effect == MembershipEffects.IndicatorClear && f.Detail.Contains("live video is still running", StringComparison.Ordinal)) && lineIndicator.Shown?.LiveVideo == true, "a release never clears the banner while live video still runs under its membership");
        h.Expect(lineEffects.ShowLiveVideo(watched.Membership, false) is null && lineEffects.ApplyRelease(watched.Membership, _release).Failed.Count == 0 && lineIndicator.Shown is null, "once it has stopped, the release clears it");

        var lostIndicator = new FakeIndicator();
        var lostEffects = new MembershipEffects(lostIndicator, new FakeCapture());
        Admission lostRoom = Fresh();
        _ = lostEffects.ApplyAdmission(lostRoom, _admit);
        _ = lostEffects.ShowLiveVideo(lostRoom.Membership, true);
        lostIndicator.Refuses = true;
        _ = lostEffects.ApplyAdmission(lostRoom, _admit);
        lostIndicator.Refuses = false;
        h.Expect(lostEffects.Held is null && lostEffects.ApplyRelease(lostRoom.Membership, _release).Failed.Any(f => f.Effect == MembershipEffects.IndicatorClear && f.Detail.Contains("live video", StringComparison.Ordinal)), "a banner that could not be shown again stops capture, but its live video line is kept until the video's own stop: a release never clears over an encoder that would not stop");
        h.Expect(lostEffects.ShowLiveVideo(lostRoom.Membership, false) is null && lostEffects.ApplyRelease(lostRoom.Membership, _release).Failed.Count == 0, "and once the video has stopped, the release goes through");
    }

    private static Admission Fresh() => new(Guid.NewGuid(), CaptureScope.FullDesktop, "Room", null);

    private sealed class FakeIndicator : IIndicatorSurface
    {
        public bool Refuses { get; set; }

        public bool Covered { get; init; }

        public string Message { get; init; } = "the indicator is not on the screen after being shown";

        public IndicatorContent? Shown { get; private set; }

        public List<string> Order { get; } = [];

        public bool IsShowing => Shown is not null && !Covered;

        public void Show(IndicatorContent content)
        {
            if (Refuses)
            {
                // As its contract says: one that throws is not on the screen afterwards.
                Shown = null;
                throw new IndicatorException(Message);
            }

            Order.Add("show");
            Shown = content;
        }

        public void Clear()
        {
            Order.Add("clear");
            Shown = null;
        }
    }

    private sealed class FakeCapture : ICaptureControl
    {
        public bool Fails { get; init; }

        public bool Throws { get; init; }

        public bool WillNotStop { get; init; }

        public HeldMembership? StartedFor { get; private set; }

        public CaptureScope? Scope { get; private set; }

        public List<string> Order { get; } = [];

        public int Starts { get; private set; }

        public bool IsCapturing { get; private set; }

        public bool StartCapture(HeldMembership held, CaptureScope scope)
        {
            if (Throws)
            {
                throw new InvalidOperationException("a message that may hold a path");
            }

            if (Fails)
            {
                return false;
            }

            Order.Add("start");
            Starts++;
            StartedFor = held;
            Scope = scope;
            IsCapturing = true;
            return true;
        }

        public void StopCapture()
        {
            Order.Add("stop");
            IsCapturing = WillNotStop && IsCapturing;
        }
    }
}
