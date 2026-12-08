using System.Text.Json;

namespace Toesig.Agent.Core.Capture;

/// <summary>What a room asks to be captured: the whole desktop, or only the study browsers' windows (ADR-0020).</summary>
public enum CaptureScope
{
    FullDesktop,
    StudyWindows,
}

/// <summary>How one display is captured: as a tile, keyframes only (a tile out of sight) or focused by a proctor (ADR-0016).</summary>
public enum DisplayMode
{
    Normal,
    Keyframe,
    Focused,
}

/// <summary>
/// A capture configuration (the relay's <c>captureConfig</c>, or the one an admission carries): for whom, how much, how often. Read from
/// a message that has already passed the schema copy (ADR-0077), and refused here for what the copy cannot say: a ceiling under two
/// seconds with no display focused, which the relay's own schema refuses (ADR-0077 decision 6), and a display named twice.
/// </summary>
public sealed record CaptureConfiguration(
    Guid Membership,
    CaptureScope Scope,
    int CeilingMs,
    int KeyframeMs,
    IReadOnlyDictionary<int, DisplayMode> Modes,
    IReadOnlyDictionary<int, int> MaximumWidths)
{
    /// <summary>The fastest a display that is not focused may be captured (ADR-0016): one frame every two seconds.</summary>
    public const int UnfocusedCeilingFloorMs = 2000;

    /// <summary>
    /// The configuration in one line for the agent's log (W22-S7-AC1, W26-S1-AC7, W35-S22-AC9), as the Mac's describeCaptureConfig writes it:
    /// its membership, scope, ceiling and keyframe floor, and each display's mode and width.
    /// </summary>
    public string Describe() =>
        $"membership {Membership:D}, scope {Scope}, at most one frame every {CeilingMs} ms, a keyframe at least every {KeyframeMs} ms, displays " +
        (Modes.Count == 0
            ? "none named"
            : string.Join(", ", Modes.OrderBy(mode => mode.Key).Select(mode => $"{mode.Key} {mode.Value}{(MaximumWidths.TryGetValue(mode.Key, out int width) ? $" at {width} pixels" : "")}")));

    private const int MinimumCeilingMs = 1000;
    private const int MaximumKeyframeMs = 30000;
    private const int MaximumWidthPx = 15360;

    /// <summary>The configuration a <c>captureConfig</c> body names, or why it is refused (naming no value from it).</summary>
    public static (CaptureConfiguration? Configuration, string? Refusal) Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("membershipId", out JsonElement membershipValue) || !Guid.TryParse(membershipValue.GetString(), out Guid membership)
            || !body.TryGetProperty("captureScope", out JsonElement scopeValue)
            || !body.TryGetProperty("ceilingMs", out JsonElement ceilingValue) || !ceilingValue.TryGetInt64(out long ceiling)
            || !body.TryGetProperty("keyframeMs", out JsonElement keyframeValue) || !keyframeValue.TryGetInt64(out long keyframe)
            || !body.TryGetProperty("displays", out JsonElement displays) || displays.ValueKind != JsonValueKind.Array)
        {
            return (null, "the configuration lacks a field the schema requires");
        }

        CaptureScope? scope = scopeValue.GetString() switch
        {
            "FULL_DESKTOP" => CaptureScope.FullDesktop,
            "STUDY_WINDOWS" => CaptureScope.StudyWindows,
            _ => null,
        };
        if (scope is null || ceiling < 1000 || keyframe <= 0 || keyframe > 30000)
        {
            return (null, "the configuration's scope, ceiling or keyframe interval is out of the schema's range");
        }

        var modes = new Dictionary<int, DisplayMode>();
        var widths = new Dictionary<int, int>();
        foreach (JsonElement display in displays.EnumerateArray())
        {
            if (!display.TryGetProperty("displayIndex", out JsonElement indexValue) || !indexValue.TryGetInt32(out int index) || index is < 0 or >= FrameEnvelope.MaximumDisplays
                || !display.TryGetProperty("mode", out JsonElement modeValue))
            {
                return (null, "a display in the configuration lacks its index or mode");
            }

            DisplayMode? mode = modeValue.GetString() switch
            {
                "normal" => DisplayMode.Normal,
                "keyframe" => DisplayMode.Keyframe,
                "focused" => DisplayMode.Focused,
                _ => null,
            };
            if (mode is null || !modes.TryAdd(index, mode.Value))
            {
                return (null, "a display in the configuration has a mode the schema does not know, or is named twice");
            }

            if (display.TryGetProperty("maxWidthPx", out JsonElement widthValue))
            {
                if (!widthValue.TryGetInt32(out int width) || width <= 0)
                {
                    return (null, "a display's maximum width is out of the schema's range");
                }

                widths[index] = width;
            }
        }

        var configuration = new CaptureConfiguration(membership, scope.Value, (int)Math.Min(ceiling, int.MaxValue), (int)keyframe, modes, widths);
        return Problem(configuration) is { } problem ? (null, problem) : (configuration, null);
    }

    /// <summary>
    /// What is wrong with a configuration however it was made, or null: the schema's ranges, at least one display and each numbered 0 to
    /// 3, and a ceiling under two seconds only with a display focused. The loop asks this before it starts or applies one.
    /// </summary>
    public static string? Problem(CaptureConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.CeilingMs < MinimumCeilingMs || configuration.KeyframeMs is <= 0 or > MaximumKeyframeMs)
        {
            return "the configuration's ceiling or keyframe interval is out of the schema's range";
        }

        if (configuration.Modes.Count == 0 || configuration.Modes.Keys.Any(i => i is < 0 or >= FrameEnvelope.MaximumDisplays)
            || configuration.MaximumWidths.Keys.Any(i => !configuration.Modes.ContainsKey(i))
            || configuration.MaximumWidths.Values.Any(w => w is <= 0 or > MaximumWidthPx))
        {
            return "the configuration names no display, a display out of range, or a width out of the schema's range";
        }

        if (configuration.CeilingMs < UnfocusedCeilingFloorMs && !configuration.Modes.Values.Contains(DisplayMode.Focused))
        {
            return "a ceiling under two seconds is only for a focused display, and none is focused (ADR-0077 decision 6)";
        }

        return null;
    }
}
