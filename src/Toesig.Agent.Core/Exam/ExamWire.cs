using System.Text.Json;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Membership;

namespace Toesig.Agent.Core.Exam;

/// <summary>What the agent tells the relay about an exam (W35-S11): the grant, each acknowledgement, a listening span it could not open, why
/// what a teacher listens to is thrown away (W60-S2), and the camera stopping itself (W35-S21).</summary>
public static class ExamWire
{
    public static byte[] StartAck(Guid tenant, Guid device, Guid examSession, EffectOutcome outcome) => Ack("examStartAck", tenant, device, examSession, outcome);

    public static byte[] EndAck(Guid tenant, Guid device, Guid examSession, EffectOutcome outcome) => Ack("examEndAck", tenant, device, examSession, outcome);

    public static byte[] Grant(Guid tenant, Guid device, Guid examSession, ExamGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return Build("examGrant", tenant, device, examSession, writer =>
        {
            writer.WriteString("camera", ExamGrant.Wire(grant.Camera));
            writer.WriteString("mic", ExamGrant.Wire(grant.Mic));
            if (grant.Detail is { Length: > 0 } detail)
            {
                writer.WriteString("detail", detail.Length > 200 ? detail[..200] : detail);
            }
        });
    }

    public static byte[] ListenFailed(Guid tenant, Guid device, Guid examSession, string spanId, string detail)
    {
        ArgumentNullException.ThrowIfNull(spanId);
        ArgumentNullException.ThrowIfNull(detail);
        return Build("listenFailed", tenant, device, examSession, writer =>
        {
            writer.WriteString("spanId", spanId);
            writer.WriteString("detail", detail.Length > 200 ? detail[..200] : detail);
        });
    }

    /// <summary>Why what the microphone hears for this listening is thrown away, or that it is sent again (protocol 1.20, ADR-0116).</summary>
    public static byte[] ListenDiscarding(Guid tenant, Guid device, Guid examSession, string spanId, ListenDiscard reason)
    {
        ArgumentNullException.ThrowIfNull(spanId);
        return Build("listenDiscarding", tenant, device, examSession, writer =>
        {
            writer.WriteString("spanId", spanId);
            writer.WriteString("reason", Wire(reason));
        });
    }

    /// <summary>The exam's camera stopped itself (protocol 1.17, ADR-0093): the reason alone, from the protocol's list.</summary>
    public static byte[] CameraStopped(Guid tenant, Guid device, Guid examSession, CameraStopReason reason) =>
        Build("cameraStopped", tenant, device, examSession, writer => writer.WriteString("reason", Wire(reason)));

    /// <summary>Why a message does not meet the schema copy's <paramref name="schema"/>, or null when it does.</summary>
    public static string? Problem(byte[] message, string schema) => Outbound.Problem(message, schema);

    // The protocol's words for each reason (its CameraStopReasonSchema), which a test holds to the copy's list.
    private static string Wire(CameraStopReason reason) => reason switch
    {
        CameraStopReason.NoticeRemoved => "notice_removed",
        CameraStopReason.MembershipEnded => "membership_ended",
        CameraStopReason.CameraFailed => "camera_failed",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "not one of the protocol's reasons"),
    };

    // A word for each, that it is over included: the protocol has no null here.
    private static string Wire(ListenDiscard reason) => reason switch
    {
        ListenDiscard.None => "none",
        ListenDiscard.ScreenLocked => "screen_locked",
        ListenDiscard.NoticeOutOfSight => "notice_out_of_sight",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "not one of the protocol's reasons"),
    };

    private static byte[] Ack(string type, Guid tenant, Guid device, Guid examSession, EffectOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return Build(type, tenant, device, examSession, writer =>
        {
            writer.WriteStartArray("applied");
            foreach (string effect in outcome.Applied)
            {
                writer.WriteStringValue(effect);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("failed");
            foreach (FailedEffect failed in outcome.Failed)
            {
                writer.WriteStartObject();
                writer.WriteString("effect", failed.Effect);
                writer.WriteString("detail", failed.Detail);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    private static byte[] Build(string type, Guid tenant, Guid device, Guid examSession, Action<Utf8JsonWriter> fields)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("examSessionId", examSession.ToString("D"));
            fields(writer);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }
}

/// <summary>
/// What this agent build does not have for exam mode on Windows: the microphone and the question asking the student what they allow (the
/// notice is WindowsExamNotice, ADR-0091, and the camera ExamCamera, ADR-0092). Each says so when it is asked to open or ask, so every
/// effect that needs one is reported failed with its reason, never acknowledged, and the grant is reported as the computer's: unavailable.
/// Standing in as a notice or a camera too, as the tests use it, it shows and opens nothing and says so.
/// </summary>
public sealed class NotYetBuilt : IExamNotice, IExamDevice, IExamMicrophone, IMicrophoneOpening, IExamAsk
{
    private const string Why = "exam mode's microphone and the question asking the student are not built into this Windows agent yet";

    public bool IsShowing => false;

    public bool IsOn => false;

    public string? Show(string line) => Why;

    public string? Clear() => null;

    public string? Open() => Why;

    public void Close()
    {
    }

    public event Action<IMicrophoneOpening, string>? StoppedOnItsOwn
    {
        add { }
        remove { }
    }

    public event Action<IMicrophoneOpening, ListenDiscard, TimeSpan>? Heard
    {
        add { }
        remove { }
    }

    public string? Refuses() => Why;

    public IMicrophoneOpening Begin() => this;

    public string? Wait() => Why;

    public void AskToStop()
    {
    }

    public Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown) => Task.FromResult<ExamGrant?>(null);

    public string? WhyNoCamera() => CameraCopy.None;
}
