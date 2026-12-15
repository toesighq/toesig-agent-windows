namespace Toesig.Agent.Core.Chat;

/// <summary>Who wrote a line of the conversation.</summary>
public enum ChatAuthor
{
    /// <summary>A teacher, named by the server.</summary>
    Teacher,

    /// <summary>The student, on this computer.</summary>
    Student,
}

/// <summary>A line of the conversation as the panel draws it.</summary>
/// <param name="Id">The server's message id, or the student's own reference until the server has acknowledged it.</param>
/// <param name="From">The teacher's name, or null for the student's own line.</param>
/// <param name="ToWholeRoom">A teacher's message to everyone in the room, not to this student alone.</param>
/// <param name="Confirmed">A teacher's message, or the student's own once the server has it; a student's line not yet acknowledged says "sending".</param>
public sealed record ChatEntry(string Id, ChatAuthor Author, string? From, string Body, bool ToWholeRoom, bool Confirmed);

/// <summary>What the chat panel on the student's screen can do, as the controller asks it.</summary>
public interface IChatSurface
{
    /// <summary>The student pressed Send with these words.</summary>
    event Action<string>? Sent;

    /// <summary>The student pressed "I'm stepping away" (true) or "I'm back" (false).</summary>
    event Action<bool>? AwayPressed;

    /// <summary>The student pressed "Tell my teacher I've finished".</summary>
    event Action? FinishPressed;

    /// <summary>The student closed the panel.</summary>
    event Action? Closed;

    /// <summary>
    /// Draws the conversation and shows the panel, unless the student has closed it and this is not <paramref name="reopening"/> it:
    /// true when it was drawn on the screen, false when the student's close stands; throws <see cref="ChatSurfaceException"/> when it
    /// could not be drawn.
    /// </summary>
    bool Present(IReadOnlyList<ChatEntry> entries, string? notice, bool away, bool reopening = false);

    /// <summary>Takes the panel off the screen; throws <see cref="ChatSurfaceException"/> when it could not.</summary>
    void Hide();

    /// <summary>Whether the panel is on the screen now.</summary>
    bool IsShowing { get; }
}

/// <summary>The chat panel could not be drawn or taken away.</summary>
public sealed class ChatSurfaceException : Exception
{
    public ChatSurfaceException()
    {
    }

    public ChatSurfaceException(string message)
        : base(message)
    {
    }

    public ChatSurfaceException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// What the agent does with the teacher's messages and the student's replies (W35-S9, as the macOS agent's ChatController, W6 and
/// ADR-0039). One rule above all: <b>the delivery acknowledgement follows the drawing and never precedes it</b>. A teacher is shown
/// "delivered" on the strength of it, so a message the panel could not draw, or one that waits because the student closed the panel,
/// is never acknowledged: the teacher goes on seeing "sent", which is what happened. A message sent again after a reconnect is drawn
/// once and acknowledged again. The student's own line is drawn at once as "sending" until the server acknowledges it. Their two
/// statements, stepping away and finishing, are believed only once they have actually been sent: a button that flipped on the click
/// would tell a child they are marked away while the message sat in a dead socket. A release clears it all and takes the panel away;
/// it never draws an empty one.
/// </summary>
public sealed class ChatController
{
    /// <summary>How many lines the panel keeps: it is a panel, not an archive, and the transcript lives on the server.</summary>
    public const int MaximumEntries = 50;

    private readonly IChatSurface _surface;
    private readonly Lock _lock = new();
    private readonly List<ChatEntry> _entries = [];
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);
    private readonly List<string> _unread = [];
    private readonly List<(string Reference, string Body)> _unsent = [];
    private int _generation;
    // Whether a room's conversation may be drawn: shut by a release's clear, and opened again by the next room's admission or a teacher's
    // message for it, so nothing the student pressed just before a release draws the panel after it (the independent review, W35-S18-AC6, R7-3).
    private bool _open = true;
    private string? _notice;
    private bool _away;
    private bool _closedByStudent;
    private string? _teacher;

    public ChatController(IChatSurface surface)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        _surface.Sent += StudentTyped;
        _surface.AwayPressed += away =>
        {
            if (DeclareAway?.Invoke(away) == true)
            {
                AwayAccepted(away);
            }
            else
            {
                ShowNotice(StudentChatCopy.NotSent);
            }
        };
        _surface.FinishPressed += () => ShowNotice(RequestRelease?.Invoke() == true ? StudentChatCopy.FinishSent : StudentChatCopy.NotSent);

        // The student closed it: their choice, and it tells nobody anything. Messages that arrive now wait, unacknowledged.
        _surface.Closed += () =>
        {
            lock (_lock)
            {
                _closedByStudent = true;
            }
        };
    }

    /// <summary>Sends the student's words with their reference; true when the message was handed to the connection.</summary>
    public Func<string, string, bool>? Send { get; set; }

    /// <summary>Acknowledges these messages as drawn on the student's screen; called only after a draw that succeeded.</summary>
    public Action<IReadOnlyList<string>>? Confirm { get; set; }

    /// <summary>Says the student is stepping away (true) or back (false); true when it was sent. Capture goes on either way.</summary>
    public Func<bool, bool>? DeclareAway { get; set; }

    /// <summary>Asks the teacher for a release; true when it was sent. A request to a person, never a release.</summary>
    public Func<bool>? RequestRelease { get; set; }

    /// <summary>Raised with the count of messages waiting whenever a new one starts to wait, outside the controller's lock.</summary>
    public event Action<int>? Waiting;

    /// <summary>The school's name, read when a student steps away, for the words they read then.</summary>
    public Func<string> SchoolName { get; set; } = () => Surfaces.IndicatorContent.DefaultDisplayName;

    /// <summary>How many of the teacher's messages wait because the student closed the panel, read live by the notification-area icon.</summary>
    public int UnreadCount
    {
        get
        {
            lock (_lock)
            {
                return _unread.Count;
            }
        }
    }

    /// <summary>The name of the teacher who last wrote, or null until one has: the icon names no one it was not told of.</summary>
    public string? Teacher
    {
        get
        {
            lock (_lock)
            {
                return _teacher;
            }
        }
    }

    /// <summary>Whether the student has declared a break that was sent.</summary>
    public bool Away
    {
        get
        {
            lock (_lock)
            {
                return _away;
            }
        }
    }

    /// <summary>A teacher's message: drawn and then acknowledged, held unacknowledged while the panel is closed, never drawn twice.</summary>
    public void Received(string messageId, string from, string body, bool toWholeRoom)
    {
        bool isNew, closed;
        int waiting, generation;
        List<ChatEntry> snapshot;
        string? notice;
        bool away;
        lock (_lock)
        {
            // A teacher's message is for the room the session holds now (it checks the membership), so the conversation is that room's.
            _open = true;
            generation = _generation;
            _teacher = from;
            isNew = _shown.Add(messageId);
            if (isNew)
            {
                _entries.Add(new ChatEntry(messageId, ChatAuthor.Teacher, from, body, toWholeRoom, Confirmed: true));
                Trim();
            }

            if (_closedByStudent)
            {
                if (isNew)
                {
                    _unread.Add(messageId);
                }

                waiting = isNew ? _unread.Count : 0;
                closed = true;
            }
            else
            {
                waiting = 0;
                closed = false;
            }


            snapshot = [.. _entries];
            notice = _notice;
            away = _away;
        }

        if (closed)
        {
            if (waiting > 0)
            {
                Waiting?.Invoke(waiting);
            }

            return;
        }

        bool drawn;
        try
        {
            drawn = _surface.Present(snapshot, notice, away);
        }
        catch (ChatSurfaceException)
        {
            // Nothing is acknowledged: the teacher goes on seeing "sent", and the relay sends it again on the next connection. A line
            // drawn before is left where it is.
            if (isNew)
            {
                lock (_lock)
                {
                    _shown.Remove(messageId);
                    _entries.RemoveAll(entry => entry.Id == messageId);
                }
            }

            return;
        }

        if (!drawn)
        {
            // The student closed the panel as this arrived: it waits, as any message does while the panel is closed.
            int count = 0;
            lock (_lock)
            {
                _closedByStudent = true;
                if (!_unread.Contains(messageId))
                {
                    _unread.Add(messageId);
                    count = _unread.Count;
                }
            }

            if (count > 0)
            {
                Waiting?.Invoke(count);
            }

            return;
        }

        if (Released(generation))
        {
            return;
        }

        Confirm?.Invoke([messageId]);
    }

    /// <summary>The student pressed Send: drawn at once as "sending", and sent.</summary>
    public void StudentTyped(string body)
    {
        string trimmed = (body ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (trimmed.Length > 2000)
        {
            trimmed = trimmed[..2000];
        }

        string reference = Guid.NewGuid().ToString("N");
        lock (_lock)
        {
            // Typed into a panel a release has just taken away: nothing of it is kept, drawn or sent.
            if (!_open)
            {
                return;
            }

            _entries.Add(new ChatEntry(reference, ChatAuthor.Student, null, trimmed, ToWholeRoom: false, Confirmed: false));
            Trim();
        }

        PresentIfOpen();
        bool behind;
        lock (_lock)
        {
            behind = _unsent.Count > 0;
        }

        if (behind || Send?.Invoke(reference, trimmed) != true)
        {
            Keep(reference, trimmed);
        }
    }

    /// <summary>A line handed to the connection that could not be written after all: kept, to go with the others when it can.</summary>
    public void Unsent(string reference, string body) => Keep(reference, body);

    private void Keep(string reference, string body)
    {
        lock (_lock)
        {
            // A line of a room a release has ended: it is not kept for the next room, and nothing is drawn for it.
            if (!_open)
            {
                return;
            }

            if (!_unsent.Contains((reference, body)))
            {
                _unsent.Add((reference, body));
                if (_unsent.Count > MaximumEntries)
                {
                    _unsent.RemoveAt(0);
                }
            }
        }

        ShowNotice(StudentChatCopy.Offline);
    }

    // Whether a release came since <paramref name="generation"/>: if so, whatever was drawn for the room before it is taken away again.
    private bool Released(int generation)
    {
        lock (_lock)
        {
            if (_generation == generation)
            {
                return false;
            }
        }

        try
        {
            _surface.Hide();
        }
        catch (ChatSurfaceException)
        {
            // The release that came has reported its own clearing; nothing more can be done here.
        }

        return true;
    }

    /// <summary>
    /// Sends again each line the student wrote while nothing could be sent, oldest first, as the Offline notice promised: called when
    /// a connection is greeted and the room admitted again. A line that still cannot go stays kept.
    /// </summary>
    public void SendKept()
    {
        List<(string Reference, string Body)> kept;
        lock (_lock)
        {
            kept = [.. _unsent];
        }

        bool any = false;
        foreach ((string reference, string body) in kept)
        {
            if (Send?.Invoke(reference, body) != true)
            {
                break;
            }

            any = true;
            lock (_lock)
            {
                _unsent.Remove((reference, body));
            }
        }

        if (any)
        {
            lock (_lock)
            {
                if (_notice == StudentChatCopy.Offline && _unsent.Count == 0)
                {
                    _notice = null;
                }
            }

            PresentIfOpen();
        }
    }

    /// <summary>The server has the student's line: it stops saying "sending".</summary>
    public void Acknowledged(string reference, string messageId)
    {
        lock (_lock)
        {
            int index = _entries.FindIndex(entry => entry.Id == reference && entry.Author == ChatAuthor.Student);
            if (index < 0)
            {
                return;
            }

            _entries[index] = _entries[index] with { Id = messageId, Confirmed = true };
        }

        PresentIfOpen();
    }

    /// <summary>A break the student declared was sent: the button follows it, and the words say capture goes on.</summary>
    public void AwayAccepted(bool away)
    {
        // The school's name read before the lock: it may read the disk.
        string? notice = away ? StudentChatCopy.AwayNotice(SchoolName()) : null;
        lock (_lock)
        {
            // Answered after a release: the break was the ended room's, and nothing of it carries into the next.
            if (!_open)
            {
                return;
            }

            _away = away;
            _notice = notice;
        }

        PresentIfOpen();
    }

    /// <summary>A line under the conversation, not part of it; nothing once a release has ended the room's conversation.</summary>
    public void ShowNotice(string text)
    {
        lock (_lock)
        {
            if (!_open)
            {
                return;
            }

            _notice = text;
        }

        PresentIfOpen();
    }

    /// <summary>
    /// The student asked to see the conversation, from the notification-area icon: drawn even when nothing has been said, and only
    /// then are the messages that waited acknowledged, since only then were they drawn.
    /// </summary>
    public bool Reopen()
    {
        List<ChatEntry> snapshot;
        List<string> waiting;
        string? notice;
        bool away, wasClosed;
        int generation;
        lock (_lock)
        {
            // Asked for after a release, before the icon knew of it: there is no room's conversation to draw.
            if (!_open)
            {
                return false;
            }

            generation = _generation;
            wasClosed = _closedByStudent;
            _closedByStudent = false;
            snapshot = [.. _entries];
            waiting = [.. _unread];
            notice = _notice;
            away = _away;
        }

        try
        {
            _surface.Present(snapshot, notice, away, reopening: true);
        }
        catch (ChatSurfaceException)
        {
            lock (_lock)
            {
                _closedByStudent = wasClosed;
            }

            return false;
        }

        if (waiting.Count > 0)
        {
            lock (_lock)
            {
                _unread.RemoveAll(waiting.Contains);
            }
        }

        // A release between the draw and now cleared these: they belonged to that room, are acknowledged under no other, and the panel
        // it drew goes again.
        if (Released(generation))
        {
            return true;
        }

        if (waiting.Count > 0)
        {
            Confirm?.Invoke(waiting);
        }

        return true;
    }

    /// <summary>A room was admitted and the indicator names it: its conversation may be drawn, as the student may open it from the icon.</summary>
    public void Begin()
    {
        lock (_lock)
        {
            _open = true;
        }
    }

    /// <summary>
    /// The membership ended: everything of the conversation goes with it, and so does the panel. Returns why the panel could not be
    /// taken off the screen, or null when nothing of it remains; the release says so rather than look complete (ADR-0015).
    /// </summary>
    public string? Clear()
    {
        lock (_lock)
        {
            _open = false;
            _generation++;
            _entries.Clear();
            _shown.Clear();
            _unread.Clear();
            _unsent.Clear();
            _notice = null;
            _away = false;
            _closedByStudent = false;
            _teacher = null;
        }

        try
        {
            _surface.Hide();
            return _surface.IsShowing ? "the chat panel is still on the student's screen" : null;
        }
        catch (ChatSurfaceException problem)
        {
            return $"the chat panel is still on the student's screen: {problem.Message}";
        }
    }

    // Redraws for anything that is not a teacher's new message, and only while the student has not closed the panel: a notice never
    // brings back a panel somebody chose to close.
    private void PresentIfOpen()
    {
        List<ChatEntry> snapshot;
        string? notice;
        bool away;
        int generation;
        bool showing = _surface.IsShowing;
        lock (_lock)
        {
            if (!_open || _closedByStudent || (!showing && _entries.Count == 0 && _notice is null))
            {
                return;
            }

            generation = _generation;
            snapshot = [.. _entries];
            notice = _notice;
            away = _away;
        }

        try
        {
            _ = _surface.Present(snapshot, notice, away);
        }
        catch (ChatSurfaceException)
        {
            // Nothing to acknowledge here; the next draw tries again.
            return;
        }

        _ = Released(generation);
    }

    // The oldest lines dropped, and everything that referred to them, so a message sent again after a long day is still drawn.
    private void Trim()
    {
        while (_entries.Count > MaximumEntries)
        {
            _shown.Remove(_entries[0].Id);
            _unread.Remove(_entries[0].Id);
            _entries.RemoveAt(0);
        }
    }
}
