namespace Toesig.Agent.Core.Protocol;

/// <summary>What one of the schema's messages is to this agent.</summary>
public enum MessageRole
{
    /// <summary>The relay sends it and the agent acts on it.</summary>
    Receives,

    /// <summary>The relay sends it and the agent deliberately does nothing with it, as the macOS agent does.</summary>
    ReceivesAndIgnores,

    /// <summary>The agent sends it to the relay.</summary>
    Sends,

    /// <summary>It travels between the agent and the browser extension on the computer itself.</summary>
    ExtensionChannel,

    /// <summary>A payload the agent reads from the server over HTTPS, not over the relay.</summary>
    ServerFeed,

    /// <summary>
    /// It passes between the dashboard and the server, is no longer sent at all, or belongs to a capability this agent does not declare
    /// (the live exam camera, which only the macOS agent offers): never this agent's, and ignored as unknown if it ever arrived.
    /// </summary>
    NotTheAgents,
}

/// <summary>
/// Every message in the schema copy, classified (ADR-0077). A message the copy gains that is not named here, or one named here
/// that the copy no longer has, fails a test: a protocol change reaches the Windows agent as a decision to make, not as silence.
/// The classification follows the macOS agent and the relay as they were on 2026-12-02.
/// </summary>
public static class ProtocolMessages
{
    public static IReadOnlyDictionary<string, MessageRole> Roles { get; } = new Dictionary<string, MessageRole>(StringComparer.Ordinal)
    {
        // From the relay, acted on: the twenty the macOS agent's receive loop handles.
        ["ServerHello"] = MessageRole.Receives,
        ["HeartbeatAck"] = MessageRole.Receives,
        ["AdmitDirective"] = MessageRole.Receives,
        ["ReleaseDirective"] = MessageRole.Receives,
        ["WithdrawDirective"] = MessageRole.Receives,
        ["CaptureConfig"] = MessageRole.Receives,
        ["StillKeyframeDirective"] = MessageRole.Receives,
        ["ChatMessage"] = MessageRole.Receives,
        ["StudentMessageAck"] = MessageRole.Receives,
        ["PolicyBundle"] = MessageRole.Receives,
        ["SignatureUpdate"] = MessageRole.Receives,
        ["EvasionScanRequest"] = MessageRole.Receives,
        ["EgressCheck"] = MessageRole.Receives,
        ["ExamStartDirective"] = MessageRole.Receives,
        ["ExamEndDirective"] = MessageRole.Receives,
        ["ListenStartDirective"] = MessageRole.Receives,
        ["ListenStopDirective"] = MessageRole.Receives,
        ["LiveVideoStartDirective"] = MessageRole.Receives,
        ["LiveVideoStopDirective"] = MessageRole.Receives,
        ["LiveVideoKeyframeDirective"] = MessageRole.Receives,

        // Protocol 1.19 (ADR-0111, ADR-0120): the last minutes of the screen, kept and sent for a flag. Asked only of an agent whose hello
        // says screenRecording.
        ["RecordingKeepDirective"] = MessageRole.Receives,
        ["RecordingStartDirective"] = MessageRole.Receives,
        ["RecordingStopDirective"] = MessageRole.Receives,
        ["RecordingAck"] = MessageRole.Receives,

        // From the relay, and left alone as the macOS agent leaves it: updates come from the release feed (ADR-0012).
        ["UpdateNotice"] = MessageRole.ReceivesAndIgnores,

        // To the relay.
        ["AgentHello"] = MessageRole.Sends,
        ["Heartbeat"] = MessageRole.Sends,
        ["AdmitAck"] = MessageRole.Sends,
        ["ReleaseAck"] = MessageRole.Sends,
        ["ReleaseRequest"] = MessageRole.Sends,
        ["AwayStatus"] = MessageRole.Sends,
        ["DisplayTopology"] = MessageRole.Sends,
        ["CaptureScopeGap"] = MessageRole.Sends,
        ["AppListFull"] = MessageRole.Sends,
        ["AppListReduced"] = MessageRole.Sends,
        ["TabListFull"] = MessageRole.Sends,
        ["TabListReduced"] = MessageRole.Sends,
        ["ChatDelivered"] = MessageRole.Sends,
        ["StudentMessage"] = MessageRole.Sends,
        ["EvasionReport"] = MessageRole.Sends,
        ["ActivityEventFull"] = MessageRole.Sends,
        ["ActivityEventReduced"] = MessageRole.Sends,
        ["ExamStartAck"] = MessageRole.Sends,
        ["ExamGrantReport"] = MessageRole.Sends,
        ["ExamEndAck"] = MessageRole.Sends,
        ["ListenFailed"] = MessageRole.Sends,
        ["LiveVideoFailed"] = MessageRole.Sends,
        ["RecordingFailed"] = MessageRole.Sends,

        // Protocol 1.17 (ADR-0093, 2026-12-07): the exam camera stopping itself. The Windows agent sends it; the macOS agent's half is a Mac
        // session's.
        ["CameraStopped"] = MessageRole.Sends,

        // Protocol 1.20 (ADR-0116): why a teacher who listens hears nothing.
        ["ListenDiscarding"] = MessageRole.Sends,

        // Between the agent and the browser extension, never over the network.
        ["ExtensionHello"] = MessageRole.ExtensionChannel,
        ["LocalDirective"] = MessageRole.ExtensionChannel,
        ["PolicyDirective"] = MessageRole.ExtensionChannel,
        ["ClearDirective"] = MessageRole.ExtensionChannel,
        ["EgressCheckDirective"] = MessageRole.ExtensionChannel,
        ["ExtensionActivity"] = MessageRole.ExtensionChannel,
        ["ExtensionEgressResult"] = MessageRole.ExtensionChannel,
        ["ExtensionFinding"] = MessageRole.ExtensionChannel,
        ["ExtensionTabsFull"] = MessageRole.ExtensionChannel,
        ["ExtensionTabsReduced"] = MessageRole.ExtensionChannel,

        // Read over HTTPS: the release feed's answer (W35-S15).
        ["AgentRelease"] = MessageRole.ServerFeed,

        // The dashboard's and the server's own, or no longer sent: the agent sends its screens as binary frames, not as the JSON
        // thumbnail, which nothing sends now.
        ["AdmitStudent"] = MessageRole.NotTheAgents,
        ["ReleaseMembership"] = MessageRole.NotTheAgents,
        ["LiveVideoRequest"] = MessageRole.NotTheAgents,
        ["LiveVideoState"] = MessageRole.NotTheAgents,
        ["EvasionFinding"] = MessageRole.NotTheAgents,
        ["ThumbnailFrame"] = MessageRole.NotTheAgents,

        // Protocol 1.18 (ADR-0107, 2026-12-21): the live exam camera. Offered only by an agent whose hello declares the liveCamera
        // capability, which this agent never does (it has no live camera), so the relay never sends it the directives and it never sends
        // LiveCameraFailed; the request and the state pass between the dashboard and the server.
        ["LiveCameraStartDirective"] = MessageRole.NotTheAgents,
        ["LiveCameraStopDirective"] = MessageRole.NotTheAgents,
        ["LiveCameraKeyframeDirective"] = MessageRole.NotTheAgents,
        ["LiveCameraFailed"] = MessageRole.NotTheAgents,
        ["LiveCameraRequest"] = MessageRole.NotTheAgents,
        ["LiveCameraState"] = MessageRole.NotTheAgents,
    };
}
