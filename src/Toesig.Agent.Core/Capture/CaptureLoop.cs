namespace Toesig.Agent.Core.Capture;

/// <summary>A captured display, at no more than the width it will be sent at, for the loop to judge and encode.</summary>
public interface ICaptureSurface : IDisposable
{
    /// <summary>
    /// Whether Windows confirmed that nothing on the display changed since the source last made a picture of it, so this is that kept
    /// picture (ADR-0082 decision 2). A pointer that only moved counts as no change. Never true for the first picture after a start, a
    /// discard or an interruption.
    /// </summary>
    bool Unchanged { get; }

    /// <summary>The picture as a greyscale plane of the given size, for change detection.</summary>
    byte[] Greyscale(int width, int height);

    /// <summary>The picture as a JPEG no wider than <paramref name="maximumWidth"/>, at a quality from 1 to 100.</summary>
    byte[] Jpeg(int maximumWidth, int quality);
}

/// <summary>
/// Where pictures come from: one display, captured now. A kept picture is handed back only when Windows confirms nothing changed since
/// it was made, for the same display, scope and width, and never after <see cref="Discard"/> or an interruption.
/// </summary>
public interface ICaptureSource
{
    /// <summary>
    /// The display now, no wider than <paramref name="maximumWidth"/>, which the loop has already held to the display's width. Throws
    /// <see cref="NoStudyWindowException"/> when a study room's windows are not on it, and <see cref="CaptureInterruptedException"/> when
    /// Windows is showing something the agent cannot capture (the lock screen, the secure desktop, another user's session, a Remote
    /// Desktop session).
    /// </summary>
    ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth);

    /// <summary>Forgets every kept picture, so nothing made before is handed back: called at every start, stop and change of what is captured.</summary>
    void Discard();
}

/// <summary>A study room's windows are not on the display; the rest of the desktop is never captured instead (ADR-0020).</summary>
public sealed class NoStudyWindowException : Exception
{
    public NoStudyWindowException()
        : base("no study window on this display")
    {
    }

    /// <summary>A gap with its reason as the schema names it: <c>window_minimised</c> when every study window is minimised, else <c>no_study_window</c>.</summary>
    public NoStudyWindowException(bool minimised)
        : base(minimised ? "every study window is minimised" : "no study window on this display")
    {
        Reason = minimised ? "window_minimised" : "no_study_window";
    }

    /// <summary>The gap's reason as the schema names it.</summary>
    public string Reason { get; } = "no_study_window";

    public NoStudyWindowException(string message)
        : base(message)
    {
    }

    public NoStudyWindowException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Windows is showing something the agent cannot capture, for as long as it lasts (W35-S5-AC8).</summary>
public sealed class CaptureInterruptedException : Exception
{
    public CaptureInterruptedException()
        : base("capture is interrupted")
    {
    }

    public CaptureInterruptedException(string message)
        : base(message)
    {
    }

    public CaptureInterruptedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>A frame ready for its envelope, bound to the membership it was captured under, which the envelope checks again.</summary>
public sealed record OutgoingFrame(HeldMembership Membership, int DisplayIndex, bool IsKeyframe, byte ChangeScore, byte[] Picture);

/// <summary>What one display's tick came to.</summary>
public abstract record CaptureTick(int DisplayIndex);

public sealed record FrameReady(OutgoingFrame Frame) : CaptureTick(Frame.DisplayIndex);

public sealed record NothingToSend(int Display) : CaptureTick(Display);

public sealed record ScopeGap(int Display, string Reason) : CaptureTick(Display);

public sealed record Interrupted(int Display) : CaptureTick(Display);

public sealed record CaptureFailed(int Display, string Reason) : CaptureTick(Display);

/// <summary>Windows has drawn nothing on the display since capture began, so there is no picture of it yet: nothing failed (W60-S5-AC4, O25).</summary>
public sealed record NoPictureYet(int Display) : CaptureTick(Display);

/// <summary>Why a capture did or did not start.</summary>
public enum StartOutcome
{
    Started,

    /// <summary>The membership was released before capture could start under it.</summary>
    MembershipNotActive,

    /// <summary>The configuration names a membership other than the one held, so nothing starts (W35-S5-AC2).</summary>
    WrongMembership,

    /// <summary>The configuration breaks a rule <see cref="CaptureConfiguration.Problem"/> names.</summary>
    InvalidConfiguration,
}

/// <summary>Why a new configuration was or was not applied.</summary>
public enum ReconfigureOutcome
{
    Applied,
    NotCapturing,
    WrongMembership,
    WrongScope,
    InvalidConfiguration,
}

/// <summary>
/// Change-driven capture (ADR-0016), the macOS agent's loop on Windows: on each tick, each display that is due is captured at the width
/// it will be sent at, never wider than the display (ADR-0067), judged on a downscaled plane, and sent only when it changed materially
/// or the keyframe floor came round, never faster than the ceiling, and never faster than every two seconds unless focused. A hidden tile
/// captures nothing between floors. It captures only while it holds an active membership whose id its configuration names (ADR-0006),
/// checked before each display and again before each frame is handed on: released, it stops, and a configuration or request naming
/// another membership starts nothing and changes nothing. Not thread-safe, its properties included: one caller ticks and reads it; only
/// a release may come from elsewhere.
/// </summary>
public sealed class CaptureLoop(ICaptureSource source)
{
    public const int NormalWidth = 800;
    public const int FocusedWidth = 1600;
    public const int KeyframeRequestFloorMs = 5000;
    public const int Quality = 60;
    public const int ReducedQuality = 35;

    private const long Never = long.MinValue / 4;

    private readonly ICaptureSource _source = source;
    private readonly Dictionary<int, ChangeDetector> _detectors = [];
    private readonly Dictionary<int, long> _lastSentMs = [];
    private readonly Dictionary<int, int> _widths = [];
    private readonly HashSet<int> _interrupted = [];
    private readonly HashSet<int> _settled = [];
    private HeldMembership? _held;
    private CaptureConfiguration? _configuration;
    private long _lastForcedMs = Never;

    /// <summary>Whether it is capturing: started, and its membership still held.</summary>
    public bool IsCapturing => _configuration is not null && _held is { IsActive: true };

    /// <summary>Whether any display was interrupted at its last tick, which the beat reports as <c>locked</c> (W35-S5-AC8).</summary>
    public bool IsInterrupted => IsCapturing && _interrupted.Count > 0;

    public IReadOnlyList<int> Displays { get; private set; } = [];

    /// <summary>The width a display is sent at in this mode: the server's when it names one, or 800 for a tile and 1,600 focused.</summary>
    public static int MaximumWidth(DisplayMode mode, int? named) => named ?? (mode == DisplayMode.Focused ? FocusedWidth : NormalWidth);

    /// <summary>The width a picture is made at: never wider than it is sent, and never wider than the display (ADR-0067).</summary>
    public static int SendWidth(int maximumWidth, int displayWidth) => Math.Max(1, Math.Min(maximumWidth, displayWidth));

    /// <summary>Starts capture for <paramref name="held"/> on the given displays (those numbered 0 to 3), if the configuration names it.</summary>
    public StartOutcome Start(HeldMembership held, CaptureConfiguration configuration, IEnumerable<DisplayInfo> displays)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(displays);
        if (!held.IsActive)
        {
            return StartOutcome.MembershipNotActive;
        }

        if (configuration.Membership != held.Id)
        {
            return StartOutcome.WrongMembership;
        }

        if (CaptureConfiguration.Problem(configuration) is not null)
        {
            return StartOutcome.InvalidConfiguration;
        }

        Stop();
        _held = held;
        _configuration = configuration;
        Take(displays);
        return StartOutcome.Started;
    }

    public void Stop()
    {
        _held = null;
        _configuration = null;
        Displays = [];
        _detectors.Clear();
        _lastSentMs.Clear();
        _widths.Clear();
        _interrupted.Clear();
        _settled.Clear();
        _lastForcedMs = Never;
        _source.Discard();
    }

    /// <summary>A new configuration for the membership being captured, in the same scope; anything else is refused and changes nothing.</summary>
    public ReconfigureOutcome Reconfigure(CaptureConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!IsCapturing || _configuration is null)
        {
            return ReconfigureOutcome.NotCapturing;
        }

        if (configuration.Membership != _configuration.Membership)
        {
            return ReconfigureOutcome.WrongMembership;
        }

        if (configuration.Scope != _configuration.Scope)
        {
            return ReconfigureOutcome.WrongScope;
        }

        if (CaptureConfiguration.Problem(configuration) is not null)
        {
            return ReconfigureOutcome.InvalidConfiguration;
        }

        _configuration = configuration;
        _settled.Clear();
        _source.Discard();
        return ReconfigureOutcome.Applied;
    }

    /// <summary>
    /// A proctor asked for a picture now (ADR-0071): honoured only while capturing for the membership it names, and at most once every
    /// five seconds; every display is then captured afresh and sent at its next tick, whatever changed.
    /// </summary>
    public bool ForceKeyframe(Guid membership, long nowMs)
    {
        if (!IsCapturing || _configuration?.Membership != membership || nowMs - _lastForcedMs < KeyframeRequestFloorMs)
        {
            return false;
        }

        _lastForcedMs = nowMs;
        Afresh();
        return true;
    }

    /// <summary>
    /// Every display captured afresh and sent at its next tick, whatever changed, as the screen's unlock asks (W50-S7-AC2, as the Mac's
    /// forced keyframe past its floor): neither held to the five seconds a proctor's requests are, nor starting them, so the request the relay
    /// sends after a stretch it held is honoured too.
    /// </summary>
    public void Afresh()
    {
        if (!IsCapturing)
        {
            return;
        }

        foreach (int display in Displays)
        {
            _lastSentMs[display] = Never;
            _detectors[display] = new ChangeDetector();
        }

        _settled.Clear();
        _source.Discard();
    }

    /// <summary>The displays changed: a new one starts fresh, a gone one is forgotten, and nothing kept from before is reused.</summary>
    public void DisplaysChanged(IEnumerable<DisplayInfo> displays)
    {
        ArgumentNullException.ThrowIfNull(displays);
        if (!IsCapturing)
        {
            return;
        }

        int[] before = [.. Displays];
        Take(displays);
        foreach (int gone in before.Except(Displays))
        {
            _lastSentMs.Remove(gone);
            _interrupted.Remove(gone);
        }

        _source.Discard();
    }

    /// <summary>One tick: what each display came to. Nothing at all once the membership is released, which also stops the loop.</summary>
    public IReadOnlyList<CaptureTick> Tick(long nowMs)
    {
        var ticks = new List<CaptureTick>(Displays.Count);
        foreach (int display in Displays.ToArray())
        {
            if (_held is not { IsActive: true } || _configuration is not { } configuration)
            {
                break;
            }

            ticks.Add(Tick(display, nowMs, configuration, _held));
        }

        // Released while the tick was under way: nothing it made is handed on.
        if (_held is not { IsActive: true })
        {
            if (_held is not null || _configuration is not null)
            {
                Stop();
            }

            return [];
        }

        return ticks;
    }

    private void Take(IEnumerable<DisplayInfo> displays)
    {
        var usable = displays.Where(d => d.Index is >= 0 and < FrameEnvelope.MaximumDisplays && d.WidthPx > 0)
            .GroupBy(d => d.Index).Select(g => g.First()).OrderBy(d => d.Index).ToArray();
        _widths.Clear();
        foreach (DisplayInfo display in usable)
        {
            _widths[display.Index] = display.WidthPx;
            if (!Displays.Contains(display.Index) || !_detectors.ContainsKey(display.Index))
            {
                _detectors[display.Index] = new ChangeDetector();
            }
        }

        foreach (int gone in _detectors.Keys.Except(_widths.Keys).ToArray())
        {
            _detectors.Remove(gone);
        }

        _settled.Clear();
        Displays = [.. usable.Select(d => d.Index)];
    }

    private CaptureTick Tick(int display, long nowMs, CaptureConfiguration configuration, HeldMembership held)
    {
        DisplayMode mode = configuration.Modes.TryGetValue(display, out DisplayMode named) ? named : DisplayMode.Normal;
        long since = nowMs - _lastSentMs.GetValueOrDefault(display, Never);

        // Only a focused display may go faster than every two seconds (ADR-0016), whatever ceiling the configuration names; and the floor is
        // never shorter than that ceiling, so a floor the relay set lower cannot send a display, or a hidden tile, at every tick (the
        // independent review, W35-S18-AC6, R3-4). A relay that sets the ceiling above the floor so makes the ceiling the floor, its own
        // choice of both (the senior review of W44's diff).
        int ceiling = mode == DisplayMode.Focused ? configuration.CeilingMs : Math.Max(configuration.CeilingMs, CaptureConfiguration.UnfocusedCeilingFloorMs);
        bool floor = since >= Math.Max(configuration.KeyframeMs, ceiling);
        if (mode == DisplayMode.Keyframe && !floor)
        {
            return new NothingToSend(display);
        }

        if (since < ceiling && !floor)
        {
            return new NothingToSend(display);
        }

        int width = SendWidth(MaximumWidth(mode, configuration.MaximumWidths.TryGetValue(display, out int w) ? w : null), _widths.GetValueOrDefault(display, 1));
        ChangeDetector detector = _detectors.TryGetValue(display, out ChangeDetector? known) ? known : _detectors[display] = new ChangeDetector();
        try
        {
            using ICaptureSurface surface = _source.Capture(display, configuration.Scope, width);
            _interrupted.Remove(display);
            return Judge(display, nowMs, held, floor, width, detector, surface);
        }
        catch (NoStudyWindowException gap)
        {
            // When the window comes back it is sent at once, though it may look as it did, since what happened meanwhile is unknown.
            Unsettle(display, detector);
            return new ScopeGap(display, gap.Reason);
        }
        catch (CaptureInterruptedException)
        {
            // Whatever comes back is compared with nothing from before, so the first picture after the gap is sent as soon as the
            // ceiling allows.
            Unsettle(display, detector);
            _interrupted.Add(display);
            return new Interrupted(display);
        }
        catch (Windows.NoPictureYetException)
        {
            Unsettle(display, detector);
            return new NoPictureYet(display);
        }
#pragma warning disable CA1031 // A source or surface failing in a way nobody foresaw is reported for this display, and the loop goes on.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            Unsettle(display, detector);
            return new CaptureFailed(display, problem.GetType().Name);
        }
    }

    private void Unsettle(int display, ChangeDetector detector)
    {
        _interrupted.Remove(display);
        _settled.Remove(display);
        detector.Reset();
    }

    private CaptureTick Judge(int display, long nowMs, HeldMembership held, bool floor, int width, ChangeDetector detector, ICaptureSurface surface)
    {
        // Windows says nothing changed since the last picture, which was judged and either sent or found not material: nothing to do
        // before the floor, not even the comparison.
        if (surface.Unchanged && _settled.Contains(display) && !floor)
        {
            return new NothingToSend(display);
        }

        byte[] plane = surface.Greyscale(ChangeDetector.PlaneWidth, ChangeDetector.PlaneHeight);
        double score = detector.Score(plane);
        bool material = ChangeDetector.IsMaterial(score);
        if (!material && !floor)
        {
            _settled.Add(display);
            return new NothingToSend(display);
        }

        // Never more than the envelope carries (as on macOS, W27-S2-AC5): a lower quality, then half the width, and otherwise a
        // failure that is not counted as sent, so the next tick tries again.
        byte[] picture = surface.Jpeg(width, Quality);
        if (picture.Length > FrameEnvelope.MaximumPayloadBytes)
        {
            picture = surface.Jpeg(width, ReducedQuality);
        }

        if (picture.Length > FrameEnvelope.MaximumPayloadBytes)
        {
            picture = surface.Jpeg(Math.Max(1, width / 2), ReducedQuality);
        }

        if (picture.Length > FrameEnvelope.MaximumPayloadBytes || picture.Length == 0)
        {
            _settled.Remove(display);
            return new CaptureFailed(display, "the picture is too large to send, even reduced");
        }

        detector.Sent(plane);
        _lastSentMs[display] = nowMs;
        _settled.Add(display);

        // A frame sent because the floor came round, not because something changed, is the keyframe: it tells "nothing is happening"
        // apart from "the feed died".
        return new FrameReady(new OutgoingFrame(held, display, !material || floor, ChangeDetector.HeaderScore(score), picture));
    }
}

/// <summary>
/// Frames in flight, bounded (as on macOS, W28-S2): at most three sent and not yet written. A clear (a stop, a release, a reconnect)
/// starts a new generation, so a frame of the old one is never admitted afterwards.
/// </summary>
public sealed class FrameGate(int limit = 3)
{
    private readonly Lock _lock = new();
    private int _inFlight;
    private int _generation;

    public int Limit { get; } = limit;

    public int Generation
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    public int InFlight
    {
        get
        {
            lock (_lock)
            {
                return _inFlight;
            }
        }
    }

    /// <summary>Starts a new generation: nothing of the old one is admitted again.</summary>
    public int Clear()
    {
        lock (_lock)
        {
            _inFlight = 0;
            return ++_generation;
        }
    }

    /// <summary>Whether a frame of <paramref name="generation"/> may go now.</summary>
    public bool Admit(int generation)
    {
        lock (_lock)
        {
            if (generation != _generation || _inFlight >= Limit)
            {
                return false;
            }

            _inFlight++;
            return true;
        }
    }

    public void Done(int generation)
    {
        lock (_lock)
        {
            if (generation == _generation && _inFlight > 0)
            {
                _inFlight--;
            }
        }
    }
}
