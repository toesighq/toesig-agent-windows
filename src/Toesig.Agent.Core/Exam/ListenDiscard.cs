namespace Toesig.Agent.Core.Exam;

/// <summary>Why what the exam's microphone hears is thrown away while a teacher listens (W60-S2, ADR-0116), or that it is not.</summary>
public enum ListenDiscard
{
    /// <summary>It is sent.</summary>
    None,

    /// <summary>The screen is locked: said also when the notice is out of sight, which it is behind a lock because of the lock.</summary>
    ScreenLocked,

    /// <summary>Something lies over the exam's notice. Never said which window, nor whose.</summary>
    NoticeOutOfSight,
}

/// <summary>
/// What the teacher who listens is told of it, for one listening (ADR-0116, as the Mac's): the reason at the first sound thrown away; the same
/// again every five seconds while it lasts, since the server forgets it after fifteen; and that it is over, once. A change is said no sooner
/// than two seconds after the last thing said, so a window that flickers over the notice does not use up what the server takes of this
/// computer's messages. A listening that throws nothing away says nothing. Used by one thread at a time, holding the controller's gate.
/// </summary>
internal sealed class ListenReport
{
    /// <summary>How soon the same reason is said again.</summary>
    public static readonly TimeSpan AgainAfter = TimeSpan.FromSeconds(5);

    /// <summary>How soon after the last thing said a change may be.</summary>
    public static readonly TimeSpan ChangeAfter = TimeSpan.FromSeconds(2);

    private (ListenDiscard Reason, TimeSpan At)? _said;

    /// <summary>Whether <paramref name="now"/>, at <paramref name="at"/> on the microphone's own clock, is to be said.</summary>
    public bool Says(ListenDiscard now, TimeSpan at)
    {
        bool due = _said is not { } said ? now != ListenDiscard.None
            : said.Reason != now ? at - said.At >= ChangeAfter
            : now != ListenDiscard.None && at - said.At >= AgainAfter;
        if (due)
        {
            _said = (now, at);
        }

        return due;
    }
}
