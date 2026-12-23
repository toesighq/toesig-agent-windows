namespace Toesig.Agent.Core.Capture;

/// <summary>
/// Whether the student's screen is locked now (W50-S7, the owner's D156 and D168; ADR-0095 as amended): asked at every use and never
/// kept, so a lock is seen at the next look and an unlock too. It is the agent's own reading, which capture, live video, the exam camera
/// and the beat all ask, so nothing of the screen or the camera is sent while it says locked, whatever Desktop Duplication gives and
/// whatever the relay would hold. The reader on Windows is <see cref="Windows.WindowsScreenLock"/>; a test gives its own.
/// </summary>
public interface IScreenLock
{
    /// <summary>True while the screen is locked, and while that cannot be told.</summary>
    bool IsLocked { get; }
}

/// <summary>How a reader is asked.</summary>
public static class ScreenLock
{
    /// <summary>
    /// What <paramref name="reader"/> says now. A reader that throws is taken as locked, so nothing is sent while it cannot be asked, as
    /// the exam notice's own checks fail closed; with no reader given, never locked.
    /// </summary>
    public static bool Read(IScreenLock? reader)
    {
        if (reader is null)
        {
            return false;
        }

        try
        {
            return reader.IsLocked;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return true;
        }
    }
}
