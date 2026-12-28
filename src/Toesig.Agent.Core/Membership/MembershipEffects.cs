using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Policy;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Core.Membership;

/// <summary>An effect that was not applied, and why, in at most the schema's 200 characters.</summary>
public sealed record FailedEffect(string Effect, string Detail);

/// <summary>What became of a list of effects: those applied, and those that were not with their reasons.</summary>
public sealed record EffectOutcome(IReadOnlyList<string> Applied, IReadOnlyList<FailedEffect> Failed);

/// <summary>What starts and stops capture for the effects (the capture service in the running agent).</summary>
public interface ICaptureControl
{
    /// <summary>Whether capture runs, or frames captured before a stop are still being written.</summary>
    bool IsCapturing { get; }

    /// <summary>Starts capture for <paramref name="held"/> in <paramref name="scope"/>; false when it did not start.</summary>
    bool StartCapture(HeldMembership held, CaptureScope scope);

    /// <summary>Stops capture and drops every frame not yet handed over, waiting a little for those that were; harmless when nothing runs.</summary>
    void StopCapture();
}

/// <summary>What an admission names for its effects to act on.</summary>
/// <param name="FullTitle">The room collects windows' titles (its profile's windowTitleDetail is FULL_TITLE); otherwise none are sent.</param>
public sealed record Admission(Guid Membership, CaptureScope Scope, string? RoomName, string? Watchers, bool FullTitle = false);

/// <summary>
/// The effects of an admission and a release (ADR-0015, ADR-0033), as the macOS agent applies them: each named is applied and reported, and
/// one this build cannot truly apply is reported failed with its reason, never acknowledged. Rules that hold whatever the relay sends
/// (CLAUDE.md section 8): capture never starts unless the indicator is on the student's screen, as Windows reports it, naming this
/// membership's room; the indicator is never cleared while capture runs or its frames are still being written, so capture stops first; a
/// release can only stop, clear and lift, and the membership it names is never held again; a second membership is never captured while
/// one is held. Stopping capture is never gated, and a release ends the membership whatever the stop says. Any failure of a part is
/// reported as that effect failed, so an acknowledgement always goes. Not thread-safe: the relay's receive loop calls it.
/// </summary>
public sealed class MembershipEffects(IIndicatorSurface indicator, ICaptureControl capture, Func<Admission, IndicatorContent>? content = null, Func<string?>? clearChat = null, PolicyController? policy = null)
{
    public const string IndicatorShow = "INDICATOR_SHOW";
    public const string CaptureStart = "CAPTURE_START";
    public const string PolicyApply = "POLICY_APPLY";
    public const string PolicyLift = "POLICY_LIFT";
    public const string CaptureStop = "CAPTURE_STOP";
    public const string IndicatorClear = "INDICATOR_CLEAR";

    private const int DetailLength = 200;

    private static readonly string[] _admissionEffects = [IndicatorShow, CaptureStart, PolicyApply];
    private static readonly string[] _releaseEffects = [CaptureStop, IndicatorClear, PolicyLift];

    private readonly IIndicatorSurface _indicator = indicator;
    private readonly ICaptureControl _capture = capture;
    private readonly HashSet<Guid> _released = [];
    private readonly Lock _showGate = new();
    private Guid? _indicatorFor;
    private Guid? _liveVideoFor;
    private volatile bool _saysLiveVideo;

    private Admission? _admitted;

    /// <summary>The membership capture runs under, while it does.</summary>
    public HeldMembership? Held { get; private set; }

    /// <summary>
    /// The admission whose indicator is on the screen, read by the notification-area icon from its own thread (W35-S6-AC4): set when the
    /// indicator is shown for it and cleared only when the indicator is, so the icon never says less than the bar does.
    /// </summary>
    public Admission? Admitted => Volatile.Read(ref _admitted);

    /// <summary>Whether the bar says that enhanced screen view is on, for the icon's menu to say the same (W60-S5-AC5, O36). Read without a lock.</summary>
    public bool SaysLiveVideo => _saysLiveVideo;

    // Called holding the gate the bar is drawn under.
    private void SetLiveVideo(Guid? membership)
    {
        _liveVideoFor = membership;
        _saysLiveVideo = membership is not null;
    }

    /// <summary>Applies an admission's effects for the membership it names.</summary>
    public EffectOutcome ApplyAdmission(Admission admission, IEnumerable<string> effects)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(effects);
        return Apply([.. effects], _admissionEffects, "an admission", effect => effect switch
        {
            IndicatorShow => Show(admission),
            CaptureStart => Start(admission),
            // The room's policy in force (W35-S14-AC1): the extension given its web rules and the blocked applications closed. Without a
            // controller, as in a build that has none, it is failed with its reason, never acknowledged.
            PolicyApply => policy is null ? "restrictions are not implemented in this agent build yet"
                // Only while the indicator names this room, as capture: an admission for another membership whose indicator was refused never
                // puts its block list in force (the independent review, W35-S18-AC6, R2-4).
                : !Names(admission.Membership) ? "the indicator on the screen does not name this room, so its rules were not put in force"
                : policy.Apply(admission.Membership),
            _ => null,
        });
    }

    /// <summary>Applies a release's effects for the membership it names, which is never held again, capture's stop before the indicator's clear.</summary>
    public EffectOutcome ApplyRelease(Guid membership, IEnumerable<string> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        _released.Add(membership);
        if (Held is { } held && held.Id == membership)
        {
            held.Release();
        }

        List<string> named = [.. effects];
        int stop = named.IndexOf(CaptureStop), clear = named.IndexOf(IndicatorClear);
        if (stop > clear && clear >= 0)
        {
            named.RemoveAt(stop);
            named.Insert(clear, CaptureStop);
        }

        return Apply(named, _releaseEffects, "a release", effect => effect switch
        {
            CaptureStop => Stop(membership),
            IndicatorClear => Clear(membership),

            // The extension cleared and nothing more closed; already true where no policy is in force, and a release is never held back by
            // an effect that is already true (ADR-0015).
            PolicyLift => Lift(membership),
            _ => null,
        });
    }

    // Whether the indicator on the screen names <paramref name="membership"/>'s room, read under the lock that changes it.
    private bool Names(Guid membership)
    {
        lock (_showGate)
        {
            return _indicatorFor == membership;
        }
    }

    private string? Lift(Guid membership)
    {
        policy?.Lift(membership);
        return null;
    }

    private static string Truncated(string text) => text.Length > DetailLength ? text[..DetailLength] : text;

    private static EffectOutcome Apply(List<string> named, string[] allowed, string what, Func<string, string?> apply)
    {
        var applied = new List<string>();
        var failed = new List<FailedEffect>();
        foreach (string effect in named)
        {
            string? problem;
            if (!allowed.Contains(effect))
            {
                problem = _admissionEffects.Contains(effect) || _releaseEffects.Contains(effect)
                    ? $"{effect} is not part of {what}"
                    : $"this agent build does not know {(effect.Length > 40 ? effect[..40] : effect)}";
            }
            else
            {
                try
                {
                    problem = apply(effect);
                }
#pragma warning disable CA1031 // A part that fails in a way nobody foresaw is that effect failed, by its kind, and the acknowledgement still goes.
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    problem = $"{effect} failed: {failure.GetType().Name}";
                }
            }

            if (problem is null)
            {
                applied.Add(effect);
            }
            else
            {
                failed.Add(new FailedEffect(effect, Truncated(problem)));
            }
        }

        return new EffectOutcome(applied, failed);
    }

    /// <summary>
    /// Live video's line on the indicator (W35-S12, CLAUDE.md section 8): put on before a span starts, for the membership whose room the
    /// indicator names, and taken off when it stops. Null when the indicator says so now, else why not; a span never starts without it.
    /// Safe from any thread: live video stops at its own limit on a timer's. It changes only the banner, never what is held or captured.
    /// </summary>
    public string? ShowLiveVideo(Guid membership, bool on)
    {
        lock (_showGate)
        {
            if (!on)
            {
                if (_liveVideoFor != membership)
                {
                    return null;
                }

                SetLiveVideo(null);
            }
            else if (_indicatorFor != membership || _admitted is null || !_indicator.IsShowing)
            {
                return "the indicator on the screen does not name this room, so live video did not start";
            }
            else
            {
                SetLiveVideo(membership);
            }

            if (_admitted is not { } admission || _indicatorFor != membership)
            {
                return null;
            }

            try
            {
                _indicator.Show(Content(admission));
                return null;
            }
            catch (IndicatorException problem)
            {
                // Refused, and nothing claimed: the line is not on, so live video does not start (or, for an off, the next showing of the
                // banner leaves it off). Capture is left as it is, as when the banner is covered between admissions; it is never ended
                // here, unreported, from a timer's thread.
                SetLiveVideo(null);
                return problem.Message;
            }
        }
    }

    // No capture without the indicator: if it could not be shown for the membership being captured, capture stops, and nothing about the
    // room is claimed afterwards. Live video's line is kept as it was: only its own stop takes it off, so a release never clears the
    // banner over an encoder that would not stop.
    private void Lost(Guid membership)
    {
        _indicatorFor = null;
        Volatile.Write(ref _admitted, null);
        _ = clearChat?.Invoke();
        if (Held is { } held && held.Id == membership)
        {
            held.Release();
            Held = null;
            _capture.StopCapture();
        }
    }

    private IndicatorContent Content(Admission admission) =>
        (content?.Invoke(admission) ?? IndicatorContent.Unbranded(admission.RoomName, admission.Watchers)) with { LiveVideo = _liveVideoFor == admission.Membership };

    private string? Show(Admission admission)
    {
        lock (_showGate)
        {
            return ShowHolding(admission);
        }
    }

    private string? ShowHolding(Admission admission)
    {
        // The indicator never names another room while a membership is captured: that one must be released first.
        if (Held is { IsActive: true } current && current.Id != admission.Membership)
        {
            return "another membership is still held; the indicator keeps naming its room until it is released";
        }

        if (_released.Contains(admission.Membership))
        {
            return "this membership has been released";
        }

        try
        {
            // From the cache of the school's branding and nothing else, so a slow network never delays or blanks the indicator.
            _indicator.Show(Content(admission));

            // The indicator now names another room than the one before: that room's conversation goes with it, never carried across.
            if (_admitted is { } before && before.Membership != admission.Membership)
            {
                _ = clearChat?.Invoke();
            }

            _indicatorFor = admission.Membership;
            Volatile.Write(ref _admitted, admission);
            return null;
        }
        catch (IndicatorException problem)
        {
            Lost(admission.Membership);
            return problem.Message;
        }
    }

    private string? Start(Admission admission)
    {
        if (_released.Contains(admission.Membership))
        {
            return "this membership has been released, so it is never captured again";
        }

        if (Held is { IsActive: true } current && current.Id != admission.Membership)
        {
            return "another membership is still held; it must be released first";
        }

        // No monitoring without the indicator (CLAUDE.md section 8): asked of the screen, and naming this membership's room.
        if (_indicatorFor != admission.Membership)
        {
            return "the indicator on the screen does not name this room, so capture did not start";
        }

        if (!_indicator.IsShowing)
        {
            return "the indicator is not on the student's screen, so capture did not start";
        }

        if (Held is { IsActive: true } same && same.Id == admission.Membership && _capture.IsCapturing)
        {
            return null;
        }

        var held = new HeldMembership(admission.Membership);
        if (!_capture.StartCapture(held, admission.Scope))
        {
            held.Release();
            return "capture could not start on this computer";
        }

        Held = held;
        return null;
    }

    private string? Stop(Guid membership)
    {
        // A release naming a membership other than the one captured: its capture is already stopped, and the one held is not touched.
        if (Held is { IsActive: true } other && other.Id != membership)
        {
            return null;
        }

        // Never gated: refusing to stop strands a family's screen. The membership was ended above whatever this says.
        Held = null;

        _capture.StopCapture();
        return _capture.IsCapturing ? "capture or its frames were still going after the stop" : null;
    }

    private string? Clear(Guid membership)
    {
        lock (_showGate)
        {
            return ClearHolding(membership);
        }
    }

    private string? ClearHolding(Guid membership)
    {
        // A release naming another membership than the one the indicator names: that membership's indicator is already gone.
        if (_indicatorFor is { } shown && shown != membership)
        {
            return null;
        }

        // The chat panel belongs to the membership as the indicator does, so its clearing is part of the same effect, attempted either
        // way (as the macOS agent's): if either stays on the student's screen, the effect is reported failed and the release stays owed.
        string? chat = clearChat?.Invoke();
        if (_capture.IsCapturing)
        {
            return Joined("capture is still running, so the indicator stays on the screen", chat);
        }

        if (_liveVideoFor == membership)
        {
            return Joined("live video is still running, so the indicator stays on the screen", chat);
        }

        try
        {
            _indicator.Clear();
            _indicatorFor = null;
            SetLiveVideo(null);
            Volatile.Write(ref _admitted, null);
            return chat;
        }
        catch (IndicatorException problem)
        {
            return Joined(problem.Message, chat);
        }
    }

    private static string Joined(string first, string? second) => second is null ? first : $"{first}; {second}";
}

/// <summary>The acknowledgements of an admission and a release, each checked against the schema copy before it is sent.</summary>
public static class MembershipAcks
{
    private static readonly string[] _known =
        [MembershipEffects.IndicatorShow, MembershipEffects.CaptureStart, MembershipEffects.PolicyApply, MembershipEffects.PolicyLift, MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear];

    public static byte[] Admit(Guid tenant, Guid device, Guid membership, EffectOutcome outcome) => Build("admitAck", tenant, device, membership, outcome);

    public static byte[] Release(Guid tenant, Guid device, Guid membership, EffectOutcome outcome) => Build("releaseAck", tenant, device, membership, outcome);

    public static string? AdmitProblem(ReadOnlyMemory<byte> ack) => Outbound.Problem(ack, "AdmitAck");

    public static string? ReleaseProblem(ReadOnlyMemory<byte> ack) => Outbound.Problem(ack, "ReleaseAck");

    // Only the schema's effect names can be acknowledged; one the relay invented (which the schema copy refuses inbound) is left out
    // rather than make the acknowledgement fail to send.
    private static byte[] Build(string type, Guid tenant, Guid device, Guid membership, EffectOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("membershipId", membership.ToString("D"));
            writer.WriteStartArray("applied");
            foreach (string effect in outcome.Applied.Where(_known.Contains))
            {
                writer.WriteStringValue(effect);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("failed");
            foreach (FailedEffect failure in outcome.Failed.Where(f => _known.Contains(f.Effect)))
            {
                writer.WriteStartObject();
                writer.WriteString("effect", failure.Effect);
                writer.WriteString("detail", failure.Detail);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return body.ToArray();
    }
}
