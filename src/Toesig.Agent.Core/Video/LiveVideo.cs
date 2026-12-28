using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Connection;

namespace Toesig.Agent.Core.Video;

/// <summary>The hardware encoders that send every display as H.264 (W35-S12-AC1, W60-S7, ADR-0089): ScreenLiveVideo, or a stand-in in the tests.</summary>
public interface ILiveVideoEncoder
{
    bool IsOn { get; }

    /// <summary>Why this computer cannot encode live video at all, asked before the indicator is changed; null when it can try.</summary>
    string? Unavailable { get; }

    /// <summary>
    /// Starts encoding every display, all of them together within the limits given, its frames under <paramref name="membership"/> (none once it is
    /// released): null when it runs, else why not. <paramref name="failed"/> is told, once, from any thread, if it stops working.
    /// </summary>
    string? Open(HeldMembership membership, int maxWidth, int maxFps, int maxBitsPerSecond, Action<string> failed);

    /// <summary>Stops it; safe from any thread and when it is already stopped.</summary>
    void Close();

    /// <summary>Asks for a keyframe now.</summary>
    void Keyframe();
}

/// <summary>A span of live video the relay started.</summary>
public sealed record LiveVideoSpan(Guid Membership, string Span, int MaxWidth, int MaxFps, int MaxBitsPerSecond);

/// <summary>
/// Live video of the student's displays, one span for all of them (W35-S12, W60-S7, ADR-0070, as the macOS agent's): started only for the membership this computer holds, at
/// most 3,840 pixels wide, 15 frames and 2,000,000 bits a second whatever the relay asks; stopped on the proctor's stop, on a release
/// (before it is confirmed), on a lost connection (and never resumed: a span so ended is never started again) and at its own limit of ten
/// and a half minutes, which it says to the relay as the Mac does. A start it cannot make is said to the relay as liveVideoFailed with
/// why; nothing is recorded on the computer. Its state is guarded, so a release or a lost connection stops it at once from any thread,
/// and nothing the encoder or the indicator throws escapes a stop. The indicator says so while it runs: its line is put on before the
/// encoder starts (a span it cannot be put on for never starts) and taken off only once the encoder has stopped. An encoder that stops
/// working mid-span is stopped and said to the relay as liveVideoFailed, as the Mac's source failure is.
/// </summary>
public sealed class LiveVideoController(ILiveVideoEncoder encoder, TimeProvider time, Action<string, string> failed, Func<Guid, bool, string?> indicate) : IDisposable
{
    /// <summary>The longest a span runs before the agent stops it itself.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(630);

    /// <summary>The widest live video is ever sent.</summary>
    public const int WidestPixels = 3840;

    /// <summary>The most frames a second live video is ever sent at.</summary>
    public const int MostFramesPerSecond = 15;

    /// <summary>The most bits a second live video is ever sent at, the protocol's own ceiling.</summary>
    public const int MostBitsPerSecond = 2_000_000;

    /// <summary>What the relay is told when a span reaches the agent's own limit, as the Mac tells it.</summary>
    public const string PastLimit = "it ran past its time limit on this computer";

    private const int MostEnded = 1000;

    private readonly Lock _gate = new();
    private readonly HashSet<string> _ended = new(StringComparer.Ordinal);
    private readonly Queue<string> _endedOrder = new();
    private LiveVideoSpan? _running;
    private bool _stuckSaid;
    private ITimer? _limit;

    /// <summary>The span running, if any.</summary>
    public string? Running
    {
        get
        {
            lock (_gate)
            {
                return _running?.Span;
            }
        }
    }

    /// <summary>A span the relay started, under <paramref name="held"/>, the membership this computer holds now (none when not given).</summary>
    public void Start(LiveVideoSpan span, HeldMembership? held)
    {
        ArgumentNullException.ThrowIfNull(span);
        string? why;
        lock (_gate)
        {
            why = held is not { IsActive: true } || held.Id != span.Membership ? "this computer holds no such membership"
                : _ended.Contains(span.Span) ? "this span was ended by a release or a lost connection and is never resumed"
                : encoder.Unavailable;
            if (why is null)
            {
                why = StopHolding();
                why ??= Open(span, held!);
            }
        }

        if (why is not null)
        {
            failed(span.Span, why);
        }
    }

    /// <summary>The proctor's stop for <paramref name="span"/>: the encoder stopped. A stop for another span changes nothing.</summary>
    public void Stop(string span)
    {
        lock (_gate)
        {
            if (_running?.Span == span)
            {
                _ = StopHolding();
            }
        }
    }

    /// <summary>A keyframe asked for <paramref name="span"/>, if it is the one running.</summary>
    public void Keyframe(string span)
    {
        lock (_gate)
        {
            if (_running?.Span == span)
            {
                Quietly(encoder.Keyframe);
            }
        }
    }

    /// <summary>
    /// A release, or a lost connection: whatever runs stops at once, is never resumed, and the span it was is never started again. Null
    /// when nothing runs afterwards, else why not. Never throws, so what follows it (a release's own effects) always happens.
    /// </summary>
    public string? StopAll()
    {
        lock (_gate)
        {
            if (_running is { } running)
            {
                if (_ended.Add(running.Span))
                {
                    _endedOrder.Enqueue(running.Span);
                    if (_endedOrder.Count > MostEnded)
                    {
                        _ = _ended.Remove(_endedOrder.Dequeue());
                    }
                }
            }

            return StopHolding();
        }
    }

    public void Dispose() => _ = StopAll();

    private string? Open(LiveVideoSpan span, HeldMembership held)
    {
        int width = Math.Clamp(span.MaxWidth, 1, WidestPixels), fps = Math.Clamp(span.MaxFps, 1, MostFramesPerSecond);
        string? why = Indicate(span.Membership, true);
        if (why is not null)
        {
            _ = Indicate(span.Membership, false);
            return why;
        }

        try
        {
            why = encoder.Open(held, width, fps, Math.Clamp(span.MaxBitsPerSecond, 1, MostBitsPerSecond), detail => SourceFailed(span, detail));
        }
#pragma warning disable CA1031 // An encoder that throws is one that did not start: said to the relay by its kind, never its message.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            why = $"the encoder failed to start: {problem.GetType().Name}";
        }

        if (why is null)
        {
            _running = span;
            _stuckSaid = false;
            _limit = time.CreateTimer(_ => AtLimit(span), null, Limit, Timeout.InfiniteTimeSpan);
            return null;
        }

        // A start that failed part of the way: whatever the encoder began is stopped, and the line comes off only if it has.
        Quietly(encoder.Close);
        if (!IsOn())
        {
            _ = Indicate(span.Membership, false);
        }

        return why;
    }

    // The encoder stopped working, on whatever thread it was: the span is stopped, if it is still the one running, and the relay told why
    // in the encoder's words, as the Mac tells it.
    private void SourceFailed(LiveVideoSpan span, string detail)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_running, span))
            {
                return;
            }

            _ = StopHolding();
        }

        Quietly(() => failed(span.Span, detail));
    }

    /// <summary>How soon a span that would not stop at its limit is tried again.</summary>
    public static readonly TimeSpan RetryStop = TimeSpan.FromSeconds(5);

    /// <summary>What the relay is told, once, when a span reached the limit and would not stop; tried again until it does.</summary>
    public const string PastLimitStuck = "it ran past its time limit on this computer and would not stop";

    // The agent's own limit, on a timer's thread: stopped, and said to the relay, as the Mac says it. A span that would not stop is kept,
    // and tried again shortly, never said ended while it still runs.
    private void AtLimit(LiveVideoSpan span)
    {
        string? said = null;
        lock (_gate)
        {
            if (ReferenceEquals(_running, span))
            {
                if (StopHolding() is null)
                {
                    said = PastLimit;
                }
                else
                {
                    // Said once, then tried again quietly until it stops, when the relay is told it ended.
                    said = _stuckSaid ? null : PastLimitStuck;
                    _stuckSaid = true;
                    _limit = time.CreateTimer(_ => AtLimit(span), null, RetryStop, Timeout.InfiniteTimeSpan);
                }
            }
        }

        if (said is not null)
        {
            Quietly(() => failed(span.Span, said));
        }
    }

    private string? StopHolding()
    {
        _limit?.Dispose();
        _limit = null;
        LiveVideoSpan? was = _running;
        Quietly(encoder.Close);

        // The indicator's line comes off only once the encoder has stopped, so it never says less than is happening; a span that would not
        // stop is kept, so the next stop tries again and takes the line off when it works.
        if (IsOn())
        {
            return "live video did not stop";
        }

        _running = null;
        if (was is not null)
        {
            _ = Indicate(was.Membership, false);
        }

        return null;
    }

    private bool IsOn()
    {
        try
        {
            return encoder.IsOn;
        }
#pragma warning disable CA1031 // An encoder that cannot say is taken as still on: the indicator never says less than is happening.
        catch (Exception)
#pragma warning restore CA1031
        {
            return true;
        }
    }

    private string? Indicate(Guid membership, bool on)
    {
        try
        {
            return indicate(membership, on);
        }
#pragma warning disable CA1031 // An indicator that throws is one that does not say so: refused, by its kind.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            return $"the indicator could not be changed: {problem.GetType().Name}";
        }
    }

    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
#pragma warning disable CA1031 // Nothing the encoder or a listener throws may escape a stop, a release or a timer's thread.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>A span the relay asked for that could not be made, as the relay takes it.</summary>
    public static byte[] Failed(Guid tenant, Guid device, string span, string detail)
    {
        ArgumentNullException.ThrowIfNull(span);
        ArgumentNullException.ThrowIfNull(detail);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "liveVideoFailed");
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("deviceId", device.ToString("D"));
            writer.WriteString("protocolVersion", ProtocolVersion.Current);
            writer.WriteString("spanId", span);
            writer.WriteString("detail", Cut(detail, 200));
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    // Held to its length without parting a surrogate pair, which the writer would refuse.
    private static string Cut(string text, int length) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
