using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Video;

/// <summary>This computer's displays as live video takes them (W60-S7, ADR-0117): Desktop Duplication on Windows, a stand-in in the tests.</summary>
public interface ILiveVideoScreens
{
    /// <summary>
    /// Which displays are attached and in which order they are numbered, in words that change when either does and not with a display's size,
    /// which its own stream follows; empty when Windows does not say.
    /// </summary>
    string Arrangement();

    /// <summary>Lists the displays again: how many there are to show, numbered from 0 as the stills number them, four at the most.</summary>
    int Count();

    /// <summary>The display of that number, whichever it is at each call.</summary>
    ILiveVideoScreen Display(int index);
}

/// <summary>One display as live video takes it (ADR-0089 decision 1): Desktop Duplication on Windows, a stand-in in the tests.</summary>
public interface ILiveVideoScreen
{
    /// <summary>The size live video would send the display at, no wider than <paramref name="maximumWidth"/>; null when none is attached.</summary>
    (int Width, int Height)? SizeFor(int maximumWidth);

    /// <summary>
    /// The display as NV12, no wider than <paramref name="maximumWidth"/>, when it changed since live video last took it; null when it
    /// has not. Throws <see cref="CaptureInterruptedException"/> while Windows shows what cannot be captured, and
    /// <see cref="NoPictureYetException"/> before anything is drawn. The frame given back is the screen's to reuse at the next call.
    /// </summary>
    Nv12Frame? Take(int maximumWidth);

    /// <summary>Forgets what live video last took, so the next call gives a picture whatever changed.</summary>
    void Restart();
}

/// <summary>The hardware encoder as the pump drives it: Media Foundation's on Windows (MediaFoundationH264), a stand-in in the tests.</summary>
public interface ILiveVideoEncoding : IDisposable
{
    /// <summary>A frame to encode at <paramref name="time"/> (100-nanosecond units, each later than the last), a keyframe when asked.</summary>
    void Encode(Nv12Frame frame, long time, bool keyframe);
}

/// <summary>
/// Live video's frames, taken from the screen at the span's frame rate and given to the encoder (ADR-0070, ADR-0089 decisions 1 and 6), as
/// the macOS agent's source gives them: a frame whenever the screen changed; on a still screen its last picture again once a second, so the
/// proctor's view does not read a quiet screen as a dead stream; nothing while Windows shows what cannot be captured, so the view says there
/// is no live picture rather than show a frozen one. While the screen's lock says locked (W50-S7, D156) the screen is not taken and nothing
/// is encoded, asked at every turn and again once the frame is taken, and the first turn after the unlock takes a fresh picture as a
/// keyframe, as the Mac's live video asks its encoder for one. A display that changes size is encoded again from a keyframe at its new size,
/// by a new encoder. Three failures in a row, of the screen or of the encoder, end the span as a failure, said by which. Nothing is kept:
/// each frame is the screen's own memory, reused.
/// </summary>
public sealed class LiveVideoPump : IDisposable
{
    /// <summary>How long a still screen waits before its last picture is sent again.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromSeconds(1);

    /// <summary>How many failures in a row end the span.</summary>
    public const int MostFailures = 3;

    private readonly ILiveVideoScreen _screen;
    private readonly Func<int, int, (ILiveVideoEncoding? Encoder, string? Why)> _open;
    private readonly int _maximumWidth;
    private readonly Action<string> _failed;
    private readonly TimeProvider _time;
    private readonly long _started;
    private readonly Lock _gate = new();
    private ILiveVideoEncoding? _encoder;
    private (int Width, int Height) _size;
    private Nv12Frame? _last;
    private long _lastTime = -1;
    private long _encodedAt;
    private int _keyframe;
    private int _failures;
    private bool _ended;

    // The screen's lock (W50-S7), and whether a turn found it locked, so the first turn after the unlock takes a fresh keyframe. Under the gate.
    private readonly IScreenLock? _screenLock;
    private bool _heldForLock;

    private LiveVideoPump(ILiveVideoScreen screen, Func<int, int, (ILiveVideoEncoding?, string?)> open, int maximumWidth, Action<string> failed, TimeProvider time, IScreenLock? screenLock)
    {
        (_screen, _open, _maximumWidth, _failed, _time, _screenLock) = (screen, open, maximumWidth, failed, time, screenLock);
        _started = time.GetTimestamp();
    }

    /// <summary>
    /// A pump for one display no wider than <paramref name="maximumWidth"/>, its encoder opened now at the display's size by
    /// <paramref name="open"/> (the width and height given), or null with why. Nothing is taken or encoded while <paramref name="screenLock"/>
    /// says locked (none in a test that has none).
    /// </summary>
    public static LiveVideoPump? Start(ILiveVideoScreen screen, Func<int, int, (ILiveVideoEncoding? Encoder, string? Why)> open, int maximumWidth, Action<string> failed, TimeProvider time, out string? why, IScreenLock? screenLock = null)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(open);
        if (screen.SizeFor(maximumWidth) is not { } size)
        {
            why = "no display is attached to capture";
            return null;
        }

        (ILiveVideoEncoding? encoder, why) = open(size.Width, size.Height);
        if (encoder is null)
        {
            return null;
        }

        screen.Restart();
        return new LiveVideoPump(screen, open, maximumWidth, failed, time, screenLock) { _encoder = encoder, _size = size };
    }

    /// <summary>Whether its encoder is open: from its start until it is closed or fails.</summary>
    public bool IsOn
    {
        get
        {
            lock (_gate)
            {
                return _encoder is not null;
            }
        }
    }

    /// <summary>The next frame given is encoded as a keyframe. Never waits: the encoder's own thread asks it, and a stop may be waiting on that thread.</summary>
    public void Keyframe() => Volatile.Write(ref _keyframe, 1);

    /// <summary>One turn: the screen asked once, and what it gives (or its last picture, once a second) encoded.</summary>
    public void Tick()
    {
        string? failure = null;
        lock (_gate)
        {
            if (_ended || _encoder is null)
            {
                return;
            }

            // Locked (W50-S7-AC1, D156): the screen is not taken and nothing is encoded, not even its last picture again.
            if (Locked())
            {
                return;
            }

            if (_heldForLock)
            {
                // The first turn after the unlock (W50-S7-AC2): what live video last took is forgotten, so a still screen gives a picture at
                // once, and that picture is a keyframe, so the stream starts again from it.
                _heldForLock = false;
                _screen.Restart();
                Keyframe();
            }

            // What failed this turn, if anything: taking the screen, or the encoder taking the frame.
            string? what = "the screen could not be captured";
            try
            {
                Nv12Frame? frame = _screen.Take(_maximumWidth);

                // Taken as the screen locked: not encoded, and the unlock takes a fresh one in its place.
                if (Locked())
                {
                    return;
                }

                long now = _time.GetTimestamp();
                what = "the encoder refused a frame";
                if (frame is not null)
                {
                    if ((frame.Width, frame.Height) != _size)
                    {
                        failure = Reopen(frame.Width, frame.Height);
                    }

                    if (failure is null)
                    {
                        Encode(frame, now);
                    }
                }
                else if (_last is not null && _time.GetElapsedTime(_encodedAt, now) >= Again)
                {
                    Encode(_last, now);
                }

                // Only a whole turn that worked resets the count: an encoder that refuses every frame ends the span too.
                _failures = 0;
            }
            catch (CaptureInterruptedException)
            {
                // Nothing is sent while it lasts, not even the last picture: it is no longer what is on the screen.
                _last = null;
            }
            catch (NoPictureYetException)
            {
                _last = null;
            }
            catch (ComFailedException problem)
            {
                _last = null;
                if (++_failures >= MostFailures)
                {
                    failure = $"{what} ({problem.GetType().Name})";
                }
            }

            if (failure is not null)
            {
                _ended = true;
                Close();
            }
        }

        if (failure is not null)
        {
            _failed(failure);
        }
    }

    /// <summary>Stops it: the encoder closed, nothing encoded after.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _ended = true;
            Close();
        }
    }

    // Under the gate: whether the screen is locked now; if so, held for the unlock.
    private bool Locked()
    {
        if (!ScreenLock.Read(_screenLock))
        {
            return false;
        }

        _heldForLock = true;
        return true;
    }

    // Under the gate: the frame encoded at a time later than the last, as the encoder requires.
    private void Encode(Nv12Frame frame, long now)
    {
        long time = Math.Max(_time.GetElapsedTime(_started, now).Ticks, _lastTime + 1);
        _lastTime = time;
        _encoder!.Encode(frame, time, Interlocked.Exchange(ref _keyframe, 0) == 1);
        _last = frame;
        _encodedAt = now;
    }

    // Under the gate: a new encoder at the display's new size, which begins with a keyframe; null when it opened, else why not.
    private string? Reopen(int width, int height)
    {
        Close();
        (ILiveVideoEncoding? encoder, string? why) = _open(width, height);
        if (encoder is null)
        {
            return why ?? "the encoder would not start again at the display's new size";
        }

        _encoder = encoder;
        _size = (width, height);
        return null;
    }

    private void Close()
    {
        _last = null;
        ILiveVideoEncoding? encoder = _encoder;
        _encoder = null;
        encoder?.Dispose();
    }
}
