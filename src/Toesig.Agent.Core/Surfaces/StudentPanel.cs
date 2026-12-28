using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Surfaces;

/// <summary>What the notification-area icon shows (W35-S6-AC4, as W15-S11-AC1 on macOS).</summary>
public enum PanelState
{
    /// <summary>The agent cannot reach the school: nothing can be watched over a connection that is not there.</summary>
    NotConnected,

    /// <summary>Connected, and not in a room: nothing is captured.</summary>
    NotInRoom,

    /// <summary>
    /// In a room: the indicator names it, and the screen, or the study windows, may be captured. Also while the connection is lost in a
    /// room, since capture goes on and resumes sending the moment it reconnects: the icon never says less than the bar.
    /// </summary>
    InRoom,
}

/// <summary>
/// Everything the agent knows right now, in one value, assembled by the caller from live state at the moment the icon or its menu is
/// drawn and never kept: a field that can go stale is a field that can tell a child nothing is watched while it is.
/// </summary>
/// <param name="Connected">The relay has greeted this agent on the connection open now.</param>
/// <param name="Membership">The admission whose indicator is on the screen, or null.</param>
/// <param name="CaptureGap">Why no picture of the student's screen is being taken in this membership, from the capture service, or null.</param>
/// <param name="Capturing">Capture is running, whatever the admission says: a stop that failed still counts as in a room.</param>
/// <param name="Teacher">The name of the teacher who last wrote in this room, or null until one has: never a name the agent invents.</param>
/// <param name="Away">The student declared a break that was sent; capture goes on.</param>
/// <param name="CameraOn">
/// The exam's camera is on, or the exam's notice says it is: the menu never says less than the notice does (the independent review before
/// the first release to a family, W35-S18-AC6, R7-1).
/// </param>
/// <param name="MayListen">
/// A teacher may listen: an exam is held and its notice says so, whether or not anybody is listening (W57-S4-AC2).
/// </param>
/// <param name="MicrophoneOn">The microphone is open now, or Windows has not let it go yet.</param>
/// <param name="Exam">An exam is held, whatever it opened (W60-S5-AC5, O26).</param>
/// <param name="LiveVideo">The bar says that enhanced screen view is on, and the menu says no less (W60-S5-AC5, O36).</param>
/// <param name="WithoutToesig">The supported browsers open for a minute with no Toesig extension in them, by the names a family knows.</param>
/// <param name="PrivateWindowsOff">The browsers with Toesig whose private windows it may not run in, by the names a family knows.</param>
public sealed record PanelSituation(bool Connected, Admission? Membership = null, string? CaptureGap = null, bool Capturing = false, string? Teacher = null, bool Away = false, bool CameraOn = false, IReadOnlyList<string>? WithoutToesig = null, IReadOnlyList<string>? PrivateWindowsOff = null, bool MayListen = false, bool MicrophoneOn = false, bool Exam = false, bool LiveVideo = false);

/// <summary>The icon's menu as words, built from the situation: one layout, three states.</summary>
public sealed record PanelContent(
    PanelState State,
    string SchoolName,
    string? Notice,
    string RoomLine,
    string Heading,
    string Body,
    string? GapLine,
    string? ConnectionLine,
    string? AwayLine,
    string? AlsoWatching,
    string? ChatNotice,
    string StatusLabel,
    int UnreadMessages)
{
    /// <summary>The line that says an exam is running, or null (W60-S5-AC5).</summary>
    public string? ExamLine { get; init; }

    /// <summary>The line that says enhanced screen view is on, in the bar's own words, or null (W60-S5-AC5).</summary>
    public string? LiveVideoLine { get; init; }

    /// <summary>The line about the browsers open without Toesig, or null (W50-S4-AC1).</summary>
    public string? BrowserLine { get; init; }

    /// <summary>The line about the browsers whose private windows Toesig may not run in, or null (W50-S3-AC3).</summary>
    public string? PrivateWindowsLine { get; init; }

    /// <summary>The whole menu as lines, in reading order: what it draws and what Narrator reads, item by item.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            List<string> lines = [SchoolName, RoomLine, Heading, Body];
            lines.AddRange(new[] { ExamLine, LiveVideoLine, ConnectionLine, AwayLine, GapLine, AlsoWatching, StudentPanelCopy.UnreadLine(UnreadMessages), ChatNotice, Notice, BrowserLine, PrivateWindowsLine }.OfType<string>());
            lines.Add(StudentPanelCopy.Attribution);
            return lines;
        }
    }
}

/// <summary>
/// The student's notification-area icon and its menu, as words (W35-S6-AC4, as W15-S11 on macOS): the counterpart of the Mac's menu bar
/// item, so that between events a student can always ask "am I being watched right now, and what can they see?" Every word is decided
/// from the agent's real state, read when it is drawn. The heading always describes what may be captured and never less: a room never
/// says nothing is watched, an exam's camera on is said as the Mac says it, a microphone that is open is said to be on, and one that a
/// teacher may open is said to be, whether or not anybody is listening (W57-S4).
/// _(Corrected 2026-12-15: this said the Windows agent had no exam, camera or teacher's name, which stopped being true when exam mode's
/// camera was built, so a student whose camera was on read that it was off; the independent review, W35-S18-AC6, R7-1.)_
/// </summary>
public static class StudentPanel
{
    /// <summary>
    /// Builds the menu from the school's branding kept and the live situation: synchronous, with no network and never blank. In a room
    /// wins over not connected, most-capturing first, so no branch says less than is happening.
    /// </summary>
    public static PanelContent Build(ThemeTokens? theme, PanelSituation situation, int unreadMessages = 0)
    {
        ArgumentNullException.ThrowIfNull(situation);
        // A camera on is a room too, whatever else is known, and so is a microphone a teacher may open: the menu never says everything is off
        // while it is on, or could be at any moment.
        PanelState state = situation.Membership is not null || situation.Capturing || situation.CameraOn || situation.MayListen || situation.MicrophoneOn ? PanelState.InRoom
            : !situation.Connected ? PanelState.NotConnected
            : PanelState.NotInRoom;
        Admission? membership = situation.Membership;
        string school = IndicatorContent.Clean(theme?.DisplayName) ?? IndicatorContent.DefaultDisplayName;
        string? notice = theme is null ? IndicatorContent.BrandingUnavailable : null;

        string teacher = state == PanelState.InRoom ? IndicatorContent.Clean(situation.Teacher) ?? StudentPanelCopy.YourTeacher : StudentPanelCopy.YourTeacher;
        bool study = membership?.Scope == CaptureScope.StudyWindows;
        bool camera = situation.CameraOn;
        bool mayListen = situation.MayListen || situation.MicrophoneOn;
        (string heading, string body) = state switch
        {
            PanelState.NotConnected => (StudentPanelCopy.NotConnectedHeading, StudentPanelCopy.NotConnectedBody),
            PanelState.NotInRoom => (StudentPanelCopy.NotInRoomHeading, StudentPanelCopy.NotInRoomBody),
            _ when situation.MicrophoneOn => (camera ? StudentPanelCopy.ListeningHeading : StudentPanelCopy.ListeningNoCameraHeading, StudentPanelCopy.ListeningBody(teacher)),
            _ when camera && study => (StudentPanelCopy.StudyExamHeading, StudentPanelCopy.StudyExamBody(teacher, mayListen)),
            _ when camera => (StudentPanelCopy.ExamHeading, StudentPanelCopy.ExamBody(teacher, mayListen)),
            _ when mayListen && study => (StudentPanelCopy.StudyHeading, StudentPanelCopy.StudyMicrophoneBody(teacher)),
            _ when mayListen => (StudentPanelCopy.AssessmentHeading, StudentPanelCopy.MicrophoneBody(teacher)),
            _ when study => (StudentPanelCopy.StudyHeading, StudentPanelCopy.StudyBody(teacher)),
            _ => (StudentPanelCopy.AssessmentHeading, StudentPanelCopy.AssessmentBody(teacher)),
        };

        string roomLine = state == PanelState.InRoom ? IndicatorContent.Clean(membership?.RoomName) ?? StudentPanelCopy.UnnamedRoom : StudentPanelCopy.NoRoom;
        string? gap = state == PanelState.InRoom && situation.CaptureGap is { } reason ? StudentPanelCopy.CaptureGapLine(reason) : null;
        string? watching = state == PanelState.InRoom && IndicatorContent.Clean(membership?.Watchers) is { } watchers ? StudentPanelCopy.AlsoWatching(watchers) : null;
        string? connection = state == PanelState.InRoom && !situation.Connected ? StudentPanelCopy.Reconnecting : null;
        string? away = state == PanelState.InRoom && situation.Away ? StudentPanelCopy.AwayLine(teacher) : null;
        string? chat = state == PanelState.InRoom ? null : StudentPanelCopy.NoChat;

        // The browsers' lines, in a room and out of one (W50-S4-AC1, W50-S3-AC3); the teacher's clause only where the teacher is shown it:
        // connected and in a room the server admitted, never on a lost connection or after a stop that failed with no room (D191).
        bool teacherSees = situation.Connected && membership is not null;
        string? browsers = situation.WithoutToesig is { Count: > 0 } missing ? StudentPanelCopy.BrowsersWithoutToesig(missing, teacherSees) : null;
        string? privately = situation.PrivateWindowsOff is { Count: > 0 } off ? StudentPanelCopy.PrivateWindowsNotAllowed(off, teacherSees) : null;
        return new PanelContent(state, Capped(school), notice, Capped(roomLine), heading, body, gap, connection, away is null ? null : Capped(away), watching is null ? null : Capped(watching), chat, StudentPanelCopy.StatusLabel(state, study, situation.Connected, camera, mayListen, situation.Exam), Math.Max(0, unreadMessages))
        {
            ExamLine = state == PanelState.InRoom && situation.Exam ? StudentPanelCopy.ExamRunning : null,
            LiveVideoLine = state == PanelState.InRoom && situation.LiveVideo ? $"{IndicatorContent.LiveVideoLine}." : null,
            BrowserLine = browsers,
            PrivateWindowsLine = privately,
        };
    }

    // A name from the server at most 120 characters, as the indicator draws it, so no menu item runs off the screen.
    private static string Capped(string text) => text.Length > 120 ? string.Concat(text.AsSpan(0, 119), "\u2026") : text;
}

/// <summary>
/// Everything the student reads in the icon and its menu, in one file so that nothing student-facing is written anywhere else, and the
/// honesty test walks it: the macOS agent's words (StudentPanelCopy), with Windows' names where they differ. Three rules run through
/// every line: say who is watching, not that "this screen is monitored"; say what is NOT being captured; and nothing reads as approval.
/// </summary>
public static class StudentPanelCopy
{
    /// <summary>The menu's own footer: the one place the product names itself.</summary>
    public const string Attribution = "Toesig - your school set this up";

    /// <summary>Who is watching, until the agent knows a teacher's name from a message they sent (chat, S9): never a name it invents.</summary>
    public const string YourTeacher = "Your teacher";

    public const string NotInRoomHeading = "Nothing is being watched";

    public const string NotInRoomBody =
        "Your screen, camera and microphone are all off. A teacher has to admit you to a room before anything is watched, and you will see it here when they do.";

    public const string AssessmentHeading = "Your screen is being watched";

    /// <summary>A study room sees the schoolwork, and not the whole desktop (ADR-0084): said as what someone can see on this computer.</summary>
    public const string StudyHeading = "Your schoolwork is being watched";

    public const string NotConnectedHeading = "Not connected to your school";

    public const string NotConnectedBody = "Toesig cannot reach your school right now. Nothing is being watched while it cannot.";

    /// <summary>Where the room's name goes when there is none.</summary>
    public const string NoRoom = "Not in a room";

    /// <summary>Where the room's name goes when the server sent none.</summary>
    public const string UnnamedRoom = "In a room";

    /// <summary>Why there is no one to message outside a room (ADR-0006).</summary>
    public const string NoChat = "There is no one to message while you are not in a room.";

    /// <summary>An exam held, whatever it opened: until W60-S5 the menu named one only while the camera was on or a teacher could listen (O26).</summary>
    public const string ExamRunning = "An exam is running.";

    /// <summary>An exam's camera on: the Mac's heading (StudentPanelCopy.examHeading).</summary>
    public const string ExamHeading = "Your screen and camera are being watched";

    /// <summary>An exam's camera on in a study room, which sees the schoolwork and not the whole desktop.</summary>
    public const string StudyExamHeading = "Your schoolwork and camera are being watched";

    /// <summary>
    /// An exam's camera on: the Mac's words (examBody) where a teacher may listen, and with the microphone's second sentence taken out
    /// where they may not, since it then never turns on.
    /// </summary>
    public static string ExamBody(string teacher, bool mayListen = false) =>
        $"{teacher} can see everything on this screen and the picture from your camera. {MicrophoneOff(mayListen)}";

    /// <summary>An exam's camera on in a study room: the schoolwork, the tabs and the camera, and what cannot be seen.</summary>
    public static string StudyExamBody(string teacher, bool mayListen = false) =>
        $"{teacher} can see your schoolwork, the browser tabs you have open and the picture from your camera. They cannot see the rest of your screen. {MicrophoneOff(mayListen)}";

    /// <summary>An exam that allows a microphone and no camera, while nobody listens (W57-S4-AC2).</summary>
    public static string MicrophoneBody(string teacher) =>
        $"{teacher} can see everything on this screen, including other apps. Your camera is off. {MicrophoneOff(mayListen: true)}";

    /// <summary>The same in a study room, which sees the schoolwork and not the whole desktop.</summary>
    public static string StudyMicrophoneBody(string teacher) =>
        $"{teacher} can see your schoolwork and the browser tabs you have open. They cannot see the rest of your screen. Your camera is off. {MicrophoneOff(mayListen: true)}";

    /// <summary>
    /// The microphone open, beside the camera: the Mac's words (listeningHeading). Said only while it is, from the device itself; the
    /// notice and the icon's label never say it, since they would then tell a child when nobody is listening (ADR-0028).
    /// </summary>
    public const string ListeningHeading = "Your screen, camera and microphone are on";

    /// <summary>The microphone open with no camera on.</summary>
    public const string ListeningNoCameraHeading = "Your screen and microphone are on";

    /// <summary>The Mac's words (listeningBody).</summary>
    public static string ListeningBody(string teacher) => $"{teacher} can hear this room right now.";

    private static string MicrophoneOff(bool mayListen) => mayListen ? "Your microphone is off. It turns on only while they are listening, and this will say so." : "Your microphone is off.";

    /// <summary>
    /// What Narrator reads from the icon, and its tooltip, per state: in a study room, the schoolwork, as the menu says; and for the whole
    /// of an exam that allows it, that a teacher can listen, the same whether or not anybody is (W57-S4-AC1).
    /// </summary>
    public static string StatusLabel(PanelState state, bool study = false, bool connected = true, bool camera = false, bool mayListen = false, bool exam = false) => state switch
    {
        PanelState.NotInRoom => "Toesig - connected, not in a room",
        PanelState.InRoom when !connected => "Toesig - in a room, reconnecting to your school",
        PanelState.InRoom when camera && study => $"Toesig - in an exam, your schoolwork and camera are being watched{CanListen(mayListen)}",
        PanelState.InRoom when camera => $"Toesig - in an exam, your screen and camera are being watched{CanListen(mayListen)}",
        PanelState.InRoom when mayListen && study => $"Toesig - in an exam, your schoolwork is being watched{CanListen(mayListen)}",
        PanelState.InRoom when mayListen => $"Toesig - in an exam, your screen is being watched{CanListen(mayListen)}",
        PanelState.InRoom when exam && study => "Toesig - in an exam, your schoolwork is being watched",
        PanelState.InRoom when exam => "Toesig - in an exam, your screen is being watched",
        PanelState.InRoom when study => "Toesig - in a room, your schoolwork is being watched",
        PanelState.InRoom => "Toesig - in a room, your screen is being watched",
        _ => "Toesig - not connected to your school",
    };

    private static string CanListen(bool mayListen) => mayListen ? " and your teacher can listen" : "";

    /// <summary>In a room with the connection lost: capture goes on, nothing is sent, and sending resumes by itself when it reconnects.</summary>
    public const string Reconnecting =
        "Toesig has lost its connection to your school. Nothing is sent while it is gone, and your teacher sees your screen again as soon as it reconnects.";

    /// <summary>What the menu says when the agent could not read its own state: the bar is the one to trust.</summary>
    public const string Unreadable = "Toesig could not read what it is doing just now. The bar at the top of your screen shows whenever your screen is watched.";

    public static string AssessmentBody(string teacher) =>
        $"{teacher} can see everything on this screen, including other apps. Your camera and microphone are off.";

    public static string StudyBody(string teacher) =>
        $"{teacher} can see your schoolwork and the browser tabs you have open. They cannot see the rest of your screen. Your camera and microphone are off.";

    /// <summary>
    /// What the student is told when no picture of their screen can be taken (as W22-S3-AC4): what is not happening and what still is,
    /// claiming nothing is protected and not suggesting the student did anything wrong.
    /// </summary>
    public static string CaptureGapLine(string reason)
    {
        // What the teacher still sees with no picture, as the Mac's "They can still see which applications and browser tabs are open.": this
        // agent sends its list of applications in every room, picture or not (AgentSession's SampleApps), and the tabs come from Toesig's
        // browser extension, so only where it is installed. Until W52-S13 this named the tabs alone, on the word of a comment that said the
        // agent sent no list of applications, which it has since W35-S13.
        const string StillSeen = "They can still see which applications are open, and which browser tabs where Toesig's browser extension is installed.";
        return reason switch
        {
            "window_minimised" => $"Your study window is minimised, so your teacher is not seeing a picture of your screen right now. {StillSeen} When you bring it back, only that window is seen.",
            "window_unreadable" => $"Toesig cannot read your study window right now, so your teacher is not seeing a picture of your screen. {StillSeen} When it can, only that window is seen.",
            "permission_lost" => $"Windows is not letting Toesig see your screen right now, so your teacher is not seeing a picture of it. {StillSeen} Ask your teacher if you need help.",
            _ => $"Your study window is not open, so your teacher is not seeing a picture of your screen right now. {StillSeen} When you open it, only that window is seen.",
        };
    }

    /// <summary>The icon's tooltip, which Narrator reads: the state's label, and how many of the teacher's messages are waiting.</summary>
    public static string Tooltip(string label, int unread) => unread switch
    {
        <= 0 => label,
        1 => $"{label}, 1 message from your teacher waiting",
        _ => $"{label}, {unread} messages from your teacher waiting",
    };

    /// <summary>The menu's line for the teacher's messages waiting, or null when none are.</summary>
    public static string? UnreadLine(int unread) => unread switch
    {
        <= 0 => null,
        1 => "1 message from your teacher is waiting",
        _ => $"{unread} messages from your teacher are waiting",
    };

    /// <summary>
    /// A break the student declared (D48, ADR-0035): the bluntest line, deliberately, since capture does not stop and a student who read
    /// a break as a privacy pause would walk away from a screen they believe is no longer watched.
    /// </summary>
    public static string AwayLine(string teacher) => $"You told {teacher} you are stepping away. Your screen is still being watched while you are gone.";

    /// <summary>
    /// A supported browser open for a minute with no Toesig extension running in it (W50-S4-AC1): the Mac's own words
    /// (browsersWithoutToesig, W54-S8-AC1), a statement and never a button. It cannot tell a browser Toesig was never added to from one
    /// where it is switched off, so it says what to do about each (the owner's D242, W55-S1-AC1). During a room it also says the teacher
    /// can see it (the owner's D191), which is true: the proctor's card lists that browser as running without the extension.
    /// While Toesig is added by hand, a browser lets go of it when its Developer mode is switched off, and it cannot be switched on again
    /// until that is (F46, W60-S5-AC7); not so in Firefox, whose copy Mozilla signed.
    /// </summary>
    public static string BrowsersWithoutToesig(IReadOnlyList<string> browsers, bool inRoom)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string either = Listed(browsers, "or");
        bool one = browsers.Count == 1;
        return $"Toesig is not running in {either}, so your school's website rules do not apply in {(one ? "it" : "them")}{TeacherCanSee(inRoom)}. "
            + $"If Toesig is switched off in {(one ? either : "one of them")}, switch it on again. {(browsers.All(name => name == "Firefox") ? "" : $"{DeveloperMode} ")}If it was never added, ask your school: they add it in person.";
    }

    /// <summary>What works when a browser let go of Toesig because its Developer mode was switched off (F46, W60-S5-AC7).</summary>
    public const string DeveloperMode = "If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school.";

    /// <summary>
    /// A browser with Toesig in it whose private windows Toesig may not run in (W50-S3-AC3): the Mac's own words
    /// (privateWindowsNotAllowed, W48-S11-AC2), with the teacher's clause during a room (D191).
    /// </summary>
    public static string PrivateWindowsNotAllowed(IReadOnlyList<string> browsers, bool inRoom)
    {
        ArgumentNullException.ThrowIfNull(browsers);
        string[] whose = [.. browsers.Select(browser => $"{browser}'s")];
        return $"Toesig is not allowed in {Listed(whose, "or")} private windows, so your school's website rules do not apply in them{TeacherCanSee(inRoom)}. "
            + $"Your school sets this in person: ask them to allow Toesig in {Listed(whose, "and")} private windows.";
    }

    // Only while the teacher is shown it: connected, in a room the server admitted (D191).
    private static string TeacherCanSee(bool inRoom) => inRoom ? ", and your teacher can see that" : "";

    // "A", "A or B", "A, B or C": no serial comma (CLAUDE.md section 5.1).
    private static string Listed(IReadOnlyList<string> names, string conjunction) =>
        names.Count <= 1 ? string.Concat(names) : $"{string.Join(", ", names.Take(names.Count - 1))} {conjunction} {names[^1]}";

    /// <summary>Everyone else who can see it, named by the server rather than counted.</summary>
    public static string AlsoWatching(string watchers) => $"Also watching: {watchers}";
}
