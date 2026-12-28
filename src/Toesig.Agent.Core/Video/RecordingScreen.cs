using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;

namespace Toesig.Agent.Core.Video;

/// <summary>
/// The main display as the recording takes it (W59, ADR-0120): from the same duplication as the stills and live video, with an account of its
/// own, so none of the three takes a change another saw as no change.
/// </summary>
public interface IRecordingScreen
{
    /// <summary>The size the recording is made at, no wider than <paramref name="maximumWidth"/>; null when no display is attached.</summary>
    (int Width, int Height)? SizeFor(int maximumWidth);

    /// <summary>
    /// The main display, no wider than <paramref name="maximumWidth"/>, when it changed since the recording last took it; null when it has
    /// not. On the graphics card when <paramref name="onCard"/>, and then the caller's to dispose; else in memory that the next call uses again.
    /// Throws as <see cref="ILiveVideoScreen.Take"/> does, and <see cref="CardFailedException"/> where the display was captured and the card would
    /// not make the picture.
    /// </summary>
    IVideoFrame? TakeRecording(int maximumWidth, bool onCard);

    /// <summary>Forgets what the recording last took, so the next call gives a picture whatever changed, and what was kept to take it with.</summary>
    void RestartRecording();

    /// <summary>Which of the card's devices the pictures are made on: another number once Windows has taken the last one away. An encoder reads one device's pictures only.</summary>
    long Card { get; }

    /// <summary>Which display is the main one and at what size, in words that change when either does; empty when there is none to speak of.</summary>
    string MainDisplay();
}

/// <summary>The recording's encoder: takes pictures from memory or, when it was opened on the display's card, from there.</summary>
public interface IRecordingEncoding : IDisposable
{
    /// <summary>Whether it reads its pictures on the card.</summary>
    bool OnCard { get; }

    /// <summary>A picture to encode at <paramref name="time"/> (100-nanosecond units, each later than the last), a keyframe when asked. It keeps what it needs of it.</summary>
    void Encode(IVideoFrame frame, long time, bool keyframe);
}
