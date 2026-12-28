using System.Drawing;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S6-AC4) The student's notification-area icon (as W15-S11 and W33-S1 on macOS): what it says decided from the agent's real state
/// and nothing else, never less than is captured (a room never says nothing is watched) and never more (a study room says what it cannot
/// see, and the camera and microphone are said to be off); a shape of its own for each state; the count of waiting messages drawn on it
/// and said; and the real icon on this computer, present from the start, its menu built live when it opens. Every student-facing string
/// is walked against the monorepo's overclaim pattern (honesty.ts), so nothing claims protection, approval or that it cannot be closed.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StudentPanelTests
{

    private static readonly string[] _gaps = ["window_minimised", "window_unreadable", "permission_lost", "no_study_window"];

    private static readonly ThemeTokens _school = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    public static void Run(Harness h)
    {
        Words(h);
        BrowserLines(h);
        Admitted(h);
        Honesty(h);
        Listening(h);
        Icon(h);
        FirstClick(h);
    }

    private static void Words(Harness h)
    {
        h.Section("what the icon and its menu say, from the agent's real state and nothing else (W35-S6-AC4)");

        PanelContent away = StudentPanel.Build(_school, new PanelSituation(false));
        h.Expect(away is { State: PanelState.NotConnected, Heading: "Not connected to your school", RoomLine: "Not in a room" }, "not connected: says so, and that nothing is watched while it cannot reach the school");
        PanelContent idle = StudentPanel.Build(_school, new PanelSituation(true));
        h.Expect(idle is { State: PanelState.NotInRoom, Heading: "Nothing is being watched", SchoolName: "Ridge High" } && idle.Body.Contains("camera and microphone are all off", StringComparison.Ordinal), "connected and not in a room: nothing is watched, and what a teacher must do first");
        h.Expect(idle.ChatNotice == StudentPanelCopy.NoChat, "and that there is no one to message outside a room, rather than a field whose messages go nowhere");

        var assessment = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", "Ms Dube and Mr Naidoo");
        PanelContent watched = StudentPanel.Build(_school, new PanelSituation(true, assessment));
        h.Expect(watched is { State: PanelState.InRoom, Heading: "Your screen is being watched", RoomLine: "Grade 9 Mathematics", ChatNotice: null }, "in a room: the room's name and that the screen is watched");
        h.Expect(watched.Body.Contains("everything on this screen, including other apps", StringComparison.Ordinal) && watched.Body.Contains("camera and microphone are off", StringComparison.Ordinal), "a whole-screen room says everything on it can be seen, and that the camera and microphone are off");
        h.Expect(watched.AlsoWatching == "Also watching: Ms Dube and Mr Naidoo", "everyone the server names as watching, named rather than counted");
        h.Expect(watched.Body.StartsWith("Your teacher", StringComparison.Ordinal), "and 'Your teacher', never a name the agent was not told");
        PanelContent named = StudentPanel.Build(_school, new PanelSituation(true, assessment, Teacher: "Ms Dube", Away: true));
        h.Expect(named.Body.StartsWith("Ms Dube can see", StringComparison.Ordinal) && named.AwayLine is { } awayLine && awayLine.Contains("still being watched", StringComparison.Ordinal), "once a teacher has written, they are named; and a break the student declared says the screen is still watched");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(true, null, Teacher: "Ms Dube", Away: true)) is { AwayLine: null } idleNamed && !idleNamed.Body.Contains("Ms Dube", StringComparison.Ordinal), "and outside a room neither is said");

        var study = assessment with { Scope = CaptureScope.StudyWindows, Watchers = null };
        PanelContent studying = StudentPanel.Build(_school, new PanelSituation(true, study));
        h.Expect(studying.Heading == "Your schoolwork is being watched" && studying.Body.Contains("cannot see the rest of your screen", StringComparison.Ordinal) && studying.AlsoWatching is null, "a study room says only the schoolwork is seen, and what cannot be seen");
        PanelContent gap = StudentPanel.Build(_school, new PanelSituation(true, study, "window_minimised"));
        h.Expect(gap.GapLine is { } line && line.Contains("minimised", StringComparison.Ordinal) && line.Contains("not seeing a picture", StringComparison.Ordinal) && gap.Heading == studying.Heading, "with the study window minimised: says no picture is being taken, and the heading still says what may be");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(true, null, "window_minimised")).GapLine is null, "and a gap is never said outside a room");

        // @ac(W52-S13-AC1) The agent sends its list of applications in every room, whether or not a picture can be taken (AgentSession's
        // SampleApps), so where no picture can be, the student is told the teacher still sees which applications are open, as the Mac's
        // words say, and which browser tabs only where Toesig's extension is installed. Until W52-S13 it named the tabs alone.
        foreach (string reason in _gaps)
        {
            string said = StudentPanelCopy.CaptureGapLine(reason);
            h.Expect(said.Contains(" They can still see which applications are open, and which browser tabs where Toesig's browser extension is installed. ", StringComparison.Ordinal), $"no picture ({reason}): the teacher still sees which applications are open, and the tabs where the extension is installed");
        }

        h.Expect(new[] { away, idle, watched }.Select(c => c.StatusLabel).Distinct().Count() == 3, "each state has its own label for Narrator and the tooltip");
        h.Expect(!StudentPanel.Build(_school, new PanelSituation(true, assessment)).Lines.Any(l => l.Contains("Nothing is being watched", StringComparison.Ordinal)), "never less: a room never says nothing is watched");
        h.Expect(StudentPanel.Build(null, new PanelSituation(true)) is { SchoolName: "Toesig", Notice: IndicatorContent.BrandingUnavailable }, "without the school's branding kept: Toesig, saying the branding is unavailable");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(true, assessment), unreadMessages: 2).Lines.Contains("2 messages from your teacher are waiting") && StudentPanelCopy.Tooltip("x", 1) == "x, 1 message from your teacher waiting", "messages waiting are said in the menu and the tooltip");
        h.Expect(watched.Lines[0] == "Ridge High" && watched.Lines[^1] == StudentPanelCopy.Attribution, "the school first and the footer last, which names who set it up");

        PanelContent reconnecting = StudentPanel.Build(_school, new PanelSituation(false, assessment));
        h.Expect(reconnecting is { State: PanelState.InRoom, Heading: "Your screen is being watched", ConnectionLine: StudentPanelCopy.Reconnecting, RoomLine: "Grade 9 Mathematics" } && reconnecting.StatusLabel.Contains("reconnecting", StringComparison.Ordinal), "in a room with the connection lost: still in the room, saying nothing is sent until it reconnects and then it resumes, never that nothing is watched");
        PanelContent stopping = StudentPanel.Build(_school, new PanelSituation(true, null, null, Capturing: true));
        h.Expect(stopping is { State: PanelState.InRoom, Heading: "Your screen is being watched", RoomLine: StudentPanelCopy.UnnamedRoom }, "capture still running with no room named, a stop that failed: in a room, saying the whole screen may be seen");
        h.Expect(studying.StatusLabel.Contains("schoolwork", StringComparison.Ordinal) && !studying.StatusLabel.Contains("screen", StringComparison.Ordinal), "a study room's label says schoolwork, as its menu does");
        PanelContent longName = StudentPanel.Build(_school, new PanelSituation(true, assessment with { RoomName = new string('M', 300) }));
        h.Expect(longName.RoomLine.Length == 120, "a room's name from the server at most 120 characters, as the indicator draws it");

        // @ac(W44-S2-AC1) The exam's camera (the independent review before the first release to a family, W35-S18-AC6, R7-1): every room's words ended "Your
        // camera and microphone are off", so a student whose camera was on for an exam was told it was off. While the camera is on, or the
        // exam's notice says it is, the menu says the camera is watched, in the Mac's words with the microphone's second sentence taken out
        // where a teacher may not listen.
        PanelContent exam = StudentPanel.Build(_school, new PanelSituation(true, assessment, CameraOn: true));
        h.Expect(exam is { State: PanelState.InRoom, Heading: "Your screen and camera are being watched" } && exam.Body == "Your teacher can see everything on this screen and the picture from your camera. Your microphone is off.", "an exam's camera on: the screen and the camera are said to be watched, and the microphone off");
        h.Expect(!exam.Lines.Any(l => l.Contains("camera and microphone are off", StringComparison.Ordinal) || l.Contains("camera are off", StringComparison.Ordinal)), "and nothing in the menu says the camera is off while it is on");
        h.Expect(exam.StatusLabel == "Toesig - in an exam, your screen and camera are being watched", "and Narrator and the tooltip say it, as the Mac's label does");
        PanelContent studyExam = StudentPanel.Build(_school, new PanelSituation(true, study, CameraOn: true));
        h.Expect(studyExam.Heading == "Your schoolwork and camera are being watched" && studyExam.Body.Contains("the picture from your camera", StringComparison.Ordinal) && studyExam.Body.Contains("cannot see the rest of your screen", StringComparison.Ordinal) && studyExam.StatusLabel == "Toesig - in an exam, your schoolwork and camera are being watched", "in a study room the camera is said beside the schoolwork, and what cannot be seen still said");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(true, null, CameraOn: true)) is { State: PanelState.InRoom } lone && !lone.Lines.Any(l => l.Contains("all off", StringComparison.Ordinal) || l.Contains("Nothing is being watched", StringComparison.Ordinal)), "a camera on with no room named still says it is watched, never that everything is off");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(false, assessment, CameraOn: true)) is { State: PanelState.InRoom, Heading: "Your screen and camera are being watched" } cut && cut.StatusLabel.Contains("reconnecting", StringComparison.Ordinal), "with the connection lost the camera is still said, and the label says it is reconnecting");
        h.Expect(watched.Heading == "Your screen is being watched" && watched.Body.Contains("camera and microphone are off", StringComparison.Ordinal), "and with the camera off the room says so, as before");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(System.Text.RegularExpressions.Regex.Count(program, @"session\.CameraMayBeOn") == 2, "and the agent gives the icon the exam's camera in a room and out of one (its wiring, checked as text; the camera test over the wire shows the session's answer)");
        h.Expect(System.Text.RegularExpressions.Regex.Count(program, @"session\.MayListen") == 2 && System.Text.RegularExpressions.Regex.Count(program, @"session\.MicrophoneIsOpen") == 2, "and whether a teacher may listen and whether the microphone is open, in a room and out of one, the same way");
    }

    // @ac(W55-S1-AC1) The line for a browser without Toesig is true of one it was never added to and of one where it is switched off, and says
    // what to do about each (D242, W54-S8-AC1).
    // @ac(W60-S5-AC7) And what works when a browser let go of it because its Developer mode was switched off (F46), except where Firefox alone is
    // named, whose copy Mozilla signed.
    // @ac(W50-S4-AC1) @ac(W50-S3-AC3) The family's two lines about browsers, the Mac's own (StudentPanelCopy.browsersWithoutToesig and
    // privateWindowsNotAllowed, W48-S8-AC2 and W48-S11-AC2), word for word: a supported browser open a minute with no Toesig in it, and a
    // browser whose private windows Toesig may not run in. During a room, connected, each also says the teacher can see it (the owner's
    // D191); never while the computer cannot reach the school, nor after a release whose stop failed, when the teacher is shown nothing.
    // Statements, with no word of an alert, and with no serial comma.
    private static void BrowserLines(Harness h)
    {
        h.Section("the family's lines about browsers without Toesig and private windows, the Mac's words with the teacher's clause in a room (W50-S4-AC1, W50-S3-AC3, D191)");

        (string[] Browsers, bool InRoom, string Expected)[] without =
        [
            (["Firefox"], false, "Toesig is not running in Firefox, so your school's website rules do not apply in it. If Toesig is switched off in Firefox, switch it on again. If it was never added, ask your school: they add it in person."),
            (["Edge"], false, "Toesig is not running in Edge, so your school's website rules do not apply in it. If Toesig is switched off in Edge, switch it on again. If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school. If it was never added, ask your school: they add it in person."),
            (["Firefox", "Opera"], false, "Toesig is not running in Firefox or Opera, so your school's website rules do not apply in them. If Toesig is switched off in one of them, switch it on again. If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school. If it was never added, ask your school: they add it in person."),
            (["Firefox", "Opera", "Arc"], false, "Toesig is not running in Firefox, Opera or Arc, so your school's website rules do not apply in them. If Toesig is switched off in one of them, switch it on again. If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school. If it was never added, ask your school: they add it in person."),
            (["Firefox"], true, "Toesig is not running in Firefox, so your school's website rules do not apply in it, and your teacher can see that. If Toesig is switched off in Firefox, switch it on again. If it was never added, ask your school: they add it in person."),
            (["Firefox", "Opera"], true, "Toesig is not running in Firefox or Opera, so your school's website rules do not apply in them, and your teacher can see that. If Toesig is switched off in one of them, switch it on again. If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school. If it was never added, ask your school: they add it in person."),
            (["Firefox", "Opera", "Arc"], true, "Toesig is not running in Firefox, Opera or Arc, so your school's website rules do not apply in them, and your teacher can see that. If Toesig is switched off in one of them, switch it on again. If it cannot be switched on, switch on Developer mode on the same page first. You can also ask your school. If it was never added, ask your school: they add it in person."),
        ];
        foreach ((string[] browsers, bool inRoom, string expected) in without)
        {
            h.Equal(StudentPanelCopy.BrowsersWithoutToesig(browsers, inRoom), expected, $"{browsers.Length} without Toesig, {(inRoom ? "in a room" : "outside a room")}, as the Mac says it");
        }

        (string[] Browsers, bool InRoom, string Expected)[] privately =
        [
            (["Firefox"], false, "Toesig is not allowed in Firefox's private windows, so your school's website rules do not apply in them. Your school sets this in person: ask them to allow Toesig in Firefox's private windows."),
            (["Chrome", "Firefox"], false, "Toesig is not allowed in Chrome's or Firefox's private windows, so your school's website rules do not apply in them. Your school sets this in person: ask them to allow Toesig in Chrome's and Firefox's private windows."),
            (["Chrome", "Edge", "Firefox"], false, "Toesig is not allowed in Chrome's, Edge's or Firefox's private windows, so your school's website rules do not apply in them. Your school sets this in person: ask them to allow Toesig in Chrome's, Edge's and Firefox's private windows."),
            (["Firefox"], true, "Toesig is not allowed in Firefox's private windows, so your school's website rules do not apply in them, and your teacher can see that. Your school sets this in person: ask them to allow Toesig in Firefox's private windows."),
            (["Chrome", "Firefox"], true, "Toesig is not allowed in Chrome's or Firefox's private windows, so your school's website rules do not apply in them, and your teacher can see that. Your school sets this in person: ask them to allow Toesig in Chrome's and Firefox's private windows."),
            (["Chrome", "Edge", "Firefox"], true, "Toesig is not allowed in Chrome's, Edge's or Firefox's private windows, so your school's website rules do not apply in them, and your teacher can see that. Your school sets this in person: ask them to allow Toesig in Chrome's, Edge's and Firefox's private windows."),
        ];
        foreach ((string[] browsers, bool inRoom, string expected) in privately)
        {
            h.Equal(StudentPanelCopy.PrivateWindowsNotAllowed(browsers, inRoom), expected, $"{browsers.Length} with private windows not allowed, {(inRoom ? "in a room" : "outside a room")}, as the Mac says it");
        }

        string[] every = [.. without.Select(w => w.Expected), .. privately.Select(p => p.Expected)];
        h.Expect(!every.Any(line => Regex.IsMatch(line, "alert|notif|warn|told|tell|flag|report|sen[dt]|messag", RegexOptions.IgnoreCase)) && every.All(line => line.Contains("in person", StringComparison.Ordinal)), "no line has a word of an alert or a report, and each says the school does it in person");
        h.Expect(every.All(line => !line.Contains(", or ", StringComparison.Ordinal) && !line.Replace(", and your teacher can see that", "", StringComparison.Ordinal).Contains(", and ", StringComparison.Ordinal)), "and none has a serial comma: the one comma before \"and\" joins the teacher's clause, not a list");

        // In the menu: after the branding notice and before the menu's own footer, each a statement, with the clause only where the
        // teacher is shown it (connected, in a room the server admitted).
        var room = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        PanelContent roomContent = StudentPanel.Build(_school, new PanelSituation(true, room, WithoutToesig: ["Firefox"], PrivateWindowsOff: ["Chrome"]));
        h.Expect(roomContent.BrowserLine == without[4].Expected && roomContent.PrivateWindowsLine == StudentPanelCopy.PrivateWindowsNotAllowed(["Chrome"], inRoom: true), "in a room, connected: both lines, each with the teacher's clause");
        IReadOnlyList<string> lines = roomContent.Lines;
        int browserAt = lines.ToList().IndexOf(roomContent.BrowserLine!);
        h.Expect(browserAt > 0 && lines[browserAt + 1] == roomContent.PrivateWindowsLine && lines[^1] == StudentPanelCopy.Attribution && lines[browserAt + 2] == StudentPanelCopy.Attribution, "in the menu, the browsers' line, then the private windows' line, then the menu's footer");
        PanelContent reconnecting = StudentPanel.Build(_school, new PanelSituation(false, room, WithoutToesig: ["Firefox"]));
        h.Expect(reconnecting.BrowserLine == without[0].Expected, "in a room while the computer cannot reach the school: the line without the teacher's clause, since nothing it reports reaches the teacher");
        PanelContent stopFailed = StudentPanel.Build(_school, new PanelSituation(true, null, Capturing: true, WithoutToesig: ["Firefox"]));
        h.Expect(stopFailed.BrowserLine == without[0].Expected, "after a release whose stop failed, with no room: without it too");
        PanelContent idle = StudentPanel.Build(_school, new PanelSituation(true, WithoutToesig: ["Firefox", "Opera"], PrivateWindowsOff: []));
        h.Expect(idle.BrowserLine == without[2].Expected && idle.PrivateWindowsLine is null, "outside a room: the line as it is outside one, and no private windows' line for an empty list");
        PanelContent none = StudentPanel.Build(_school, new PanelSituation(true, room));
        h.Expect(none.BrowserLine is null && none.PrivateWindowsLine is null && !none.Lines.Any(line => line.StartsWith("Toesig is not", StringComparison.Ordinal)), "and with no browser to name, neither line is in the menu");
    }

    private static void Admitted(Harness h)
    {
        h.Section("the room the icon names is the one the indicator names, set and cleared with it (W35-S6-AC4)");

        var indicator = new ShownIndicator();
        var capture = new ScriptedCapture();
        var effects = new MembershipEffects(indicator, capture);
        var admission = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        h.Expect(effects.Admitted is null, "before any admission, none");
        effects.ApplyAdmission(admission, [MembershipEffects.IndicatorShow, MembershipEffects.CaptureStart]);
        h.Expect(effects.Admitted == admission, "admitted: the admission whose indicator is on the screen");
        capture.WillNotStop = true;
        effects.ApplyRelease(admission.Membership, [MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear]);
        h.Expect(effects.Admitted == admission && indicator.IsShowing, "a release whose capture will not stop leaves the indicator, and the icon still names the room: never less than the bar says");
        capture.WillNotStop = false;
        effects.ApplyRelease(admission.Membership, [MembershipEffects.CaptureStop, MembershipEffects.IndicatorClear]);
        h.Expect(effects.Admitted is null && !indicator.IsShowing, "released and cleared: none");
        var again = admission with { Membership = Guid.NewGuid() };
        effects.ApplyAdmission(again, [MembershipEffects.IndicatorShow]);
        indicator.Refuse = true;
        effects.ApplyAdmission(again, [MembershipEffects.IndicatorShow]);
        h.Expect(effects.Admitted is null, "an indicator that would not show again names no room in the icon either");
    }

    private static void Honesty(Harness h)
    {
        h.Section("nothing a student reads claims more than the agent does (W35-S6-AC4, ADR-0017)");

        h.Expect(Overclaim.Rule.IsMatch("Your session is protected") && Overclaim.Rule.IsMatch("The notice can\u2019t be closed") && Overclaim.Rule.IsMatch("All clear") && !Overclaim.Rule.IsMatch("Your screen is being watched"), "the pattern catches an overclaim and passes honest words (its positive control)");
        List<string> words = [.. Constants(typeof(StudentPanelCopy)), .. Constants(typeof(IndicatorContent)), .. Constants(typeof(Toesig.Agent.Core.Chat.StudentChatCopy))];
        words.AddRange([Toesig.Agent.Core.Chat.StudentChatCopy.RoomPrefix("Ms Dube"), Toesig.Agent.Core.Chat.StudentChatCopy.OpenLink("example.org"), Toesig.Agent.Core.Chat.StudentChatCopy.AwayNotice("Ridge High"), Toesig.Agent.Core.Chat.StudentChatCopy.OpenChatRow(0), Toesig.Agent.Core.Chat.StudentChatCopy.OpenChatRow(2), StudentPanelCopy.AwayLine("Ms Dube")]);
        foreach (PanelState state in Enum.GetValues<PanelState>())
        {
            words.Add(StudentPanelCopy.StatusLabel(state));
        }

        words.AddRange(_gaps.Select(StudentPanelCopy.CaptureGapLine));
        words.AddRange([StudentPanelCopy.AssessmentBody("Your teacher"), StudentPanelCopy.StudyBody("Your teacher"), StudentPanelCopy.Tooltip("x", 1), StudentPanelCopy.Tooltip("x", 3), StudentPanelCopy.UnreadLine(1)!, StudentPanelCopy.UnreadLine(3)!, StudentPanelCopy.AlsoWatching("x")]);
        words.AddRange([StudentPanelCopy.StatusLabel(PanelState.InRoom, study: true), StudentPanelCopy.StatusLabel(PanelState.InRoom, connected: false)]);
        words.AddRange([StudentPanelCopy.ExamBody("Your teacher"), StudentPanelCopy.StudyExamBody("Your teacher"), StudentPanelCopy.StatusLabel(PanelState.InRoom, camera: true), StudentPanelCopy.StatusLabel(PanelState.InRoom, study: true, camera: true)]);
        foreach (bool inRoom in new[] { false, true })
        {
            words.AddRange([StudentPanelCopy.BrowsersWithoutToesig(["Firefox", "Opera"], inRoom), StudentPanelCopy.PrivateWindowsNotAllowed(["Chrome", "Firefox"], inRoom)]);
        }
        var room = new Admission(Guid.NewGuid(), CaptureScope.StudyWindows, "Grade 9", "Ms Dube");
        foreach (PanelSituation situation in (PanelSituation[])[new PanelSituation(false), new PanelSituation(true), new PanelSituation(true, room, "no_study_window"), new PanelSituation(false, room), new PanelSituation(true, room, Teacher: "Ms Dube", Away: true), new PanelSituation(true, room, CameraOn: true), new PanelSituation(true, room with { Scope = CaptureScope.FullDesktop }, CameraOn: true), .. EveryExam().Select(row => row.Situation)])
        {
            words.AddRange(StudentPanel.Build(_school, situation, 2).Lines);
            words.AddRange(StudentPanel.Build(null, situation).Lines);
        }

        words.AddRange(new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9", "Ms Dube", LiveVideo: true).Lines);
        words.Add(WindowsIndicatorDescription());

        // The exam's notice and its question, as the Mac's check covers its grant screen (the senior review of the question).
        words.AddRange([.. Constants(typeof(StudentExamCopy)), .. Constants(typeof(ExamQuestionCopy))]);
        words.AddRange(ExamQuestionTests.EveryQuestion().SelectMany(question => (string[])[question.Title, .. question.Sentences, question.Allow ?? "", question.Refuse]));
        foreach (ExamAllowance allowance in Enum.GetValues<ExamAllowance>())
        {
            words.Add(StudentExamCopy.Notice("Ridge High", allowance));
            words.Add(StudentExamCopy.Notice(null, allowance));
        }

        foreach (PrivacyState state in Enum.GetValues<PrivacyState>())
        {
            words.AddRange(new[] { PrivacySettings.Explained(state, "camera"), PrivacySettings.Explained(state, "microphone") }.OfType<string>());
        }

        List<string> offenders = [.. words.Where(w => Overclaim.Rule.IsMatch(w))];
        h.Expect(words.Count > 25 && offenders.Count == 0, $"every string the icon, its menu, the indicator, the exam's notice and its question show is free of overclaims ({words.Count} walked){(offenders.Count > 0 ? ": " + string.Join(" | ", offenders) : "")}");
        // Corrected in W52-S13: this said "and none says applications are seen, which this agent does not send", which was not so; the agent
        // has sent its list of applications in every room since W35-S13, and the gap lines now say it, as the Mac's do.
        string[] gapLines = [.. _gaps.Select(StudentPanelCopy.CaptureGapLine)];
        h.Expect(words.Where(w => w.Contains("applications", StringComparison.Ordinal)).All(gapLines.Contains), "and only the lines said in a room with no picture say that applications are seen, which in a room the agent sends");
    }

    private static readonly CaptureScope?[] _scopes = [CaptureScope.FullDesktop, CaptureScope.StudyWindows, null];
    private static readonly bool[] _either = [true, false];
    private static readonly (bool May, bool On)[] _microphones = [(false, false), (true, false), (true, true), (false, true)];

    // Every combination of a camera, a microphone a teacher may open and one that is open, in each kind of room, connected and not, and with
    // no room named, as while a release is still letting go.
    private static IEnumerable<(PanelSituation Situation, string What)> EveryExam() =>
        from scope in _scopes
        from connected in _either
        from camera in _either
        from microphone in _microphones
        select (
            new PanelSituation(connected, scope is { } seen ? new Admission(Guid.NewGuid(), seen, "Grade 9", null) : null, CameraOn: camera, MayListen: microphone.May, MicrophoneOn: microphone.On),
            $"{scope?.ToString() ?? "no room"}, {(connected ? "connected" : "reconnecting")}, camera {(camera ? "on" : "off")}, a teacher {(microphone.May ? "may" : "may not")} listen, microphone {(microphone.On ? "open" : "shut")}");

    /// <summary>@ac(W57-S4-AC1) @ac(W57-S4-AC2) What the menu and the label say of the microphone.</summary>
    private static void Listening(Harness h)
    {
        h.Section("the microphone in the icon's menu: said to be on while it is open, and that a teacher may listen for the whole of an exam that allows it; the label the same whether or not anybody listens (W57-S4-AC1, AC2)");

        var assessment = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        PanelContent Said(bool camera, bool may, bool on, string? teacher = null) => StudentPanel.Build(_school, new PanelSituation(true, assessment, Teacher: teacher, CameraOn: camera, MayListen: may, MicrophoneOn: on));

        PanelContent both = Said(camera: true, may: true, on: false, "Ms Dube");
        h.Expect(both.Heading == "Your screen and camera are being watched" && both.Body == "Ms Dube can see everything on this screen and the picture from your camera. Your microphone is off. It turns on only while they are listening, and this will say so.", "both allowed and nobody listening: the Mac's words");
        PanelContent bothOn = Said(camera: true, may: true, on: true, "Ms Dube");
        h.Expect(bothOn.Heading == "Your screen, camera and microphone are on" && bothOn.Body == "Ms Dube can hear this room right now.", "and while a teacher listens, the Mac's words for that");
        PanelContent alone = Said(camera: false, may: true, on: false);
        h.Expect(alone.Heading == "Your screen is being watched" && alone.Body == "Your teacher can see everything on this screen, including other apps. Your camera is off. Your microphone is off. It turns on only while they are listening, and this will say so.", "the microphone alone, nobody listening: that it can turn on is said, and the camera is off");
        PanelContent aloneOn = Said(camera: false, may: true, on: true);
        h.Expect(aloneOn.Heading == "Your screen and microphone are on" && aloneOn.Body == "Your teacher can hear this room right now.", "and while a teacher listens");
        h.Expect(alone.StatusLabel == "Toesig - in an exam, your screen is being watched and your teacher can listen" && both.StatusLabel == "Toesig - in an exam, your screen and camera are being watched and your teacher can listen", "the label says for the whole of the exam that the teacher can listen");
        h.Expect(aloneOn.StatusLabel == alone.StatusLabel && bothOn.StatusLabel == both.StatusLabel, "and does not change when somebody starts or stops: a light that goes out would say when nobody is listening (ADR-0028)");
        h.Expect(Said(camera: true, may: false, on: false).Body.EndsWith("Your microphone is off.", StringComparison.Ordinal), "where a teacher may not listen, the microphone is off and nothing says it could turn on");

        List<string> wrong = [];
        foreach ((PanelSituation situation, string what) in EveryExam())
        {
            PanelContent content = StudentPanel.Build(_school, situation);
            string all = string.Join(" | ", content.Lines);
            bool saysOff = Regex.IsMatch(all, "microphone (is|are)( all)? off", RegexOptions.IgnoreCase);
            bool saysOn = Regex.IsMatch(all, "microphone (is|are) on", RegexOptions.IgnoreCase);
            bool saysMay = all.Contains("It turns on only while they are listening", StringComparison.Ordinal) || saysOn;
            bool nothing = all.Contains("Nothing is being watched", StringComparison.Ordinal);
            bool cameraOff = Regex.IsMatch(all, "camera (and microphone are|is) off|camera and microphone are all off", RegexOptions.IgnoreCase);
            if ((situation.MicrophoneOn && (saysOff || !saysOn)) || (!situation.MicrophoneOn && saysOn)
                || (situation.MayListen && !saysMay) || (!situation.MayListen && !situation.MicrophoneOn && saysMay)
                || ((situation.MayListen || situation.MicrophoneOn || situation.CameraOn) && nothing)
                || (situation.CameraOn && cameraOff)
                || (content.State == PanelState.InRoom && situation.Connected && (situation.MayListen || situation.MicrophoneOn) != content.StatusLabel.EndsWith("and your teacher can listen", StringComparison.Ordinal)))
            {
                wrong.Add($"{what}: {all}");
            }
        }

        h.Expect(wrong.Count == 0, $"of every combination of a camera, a microphone and somebody listening, in each kind of room ({EveryExam().Count()}), none says the microphone is off while it is open, that only the screen is watched while a teacher may listen, or that nothing is" + (wrong.Count > 0 ? ": " + string.Join(" || ", wrong) : ""));
        string[] labels = [.. EveryExam().Select(row => StudentPanel.Build(null, row.Situation).StatusLabel).Distinct()];
        h.Expect(labels.All(label => label.Length <= 127), $"every label fits a tooltip of Windows', which holds 127 characters ({labels.Max(label => label.Length)} at the most)");
        string busiest = StudentPanelCopy.Tooltip(both.StatusLabel, 9);
        h.Expect(busiest.Length <= 127, $"and an exam room's still does with nine messages waiting beside it ({busiest.Length})");
    }

    private static void Icon(Harness h)
    {
        h.Section("the real notification-area icon on this computer, present from the start (W35-S6-AC4)");

        bool connected = false;
        Admission? admitted = null;
        string? gap = null;
        int unread = 0;
        using var ui = new InterfaceThread();
        using var icon = new WindowsStatusIcon(ui, () => new PanelSituation(connected, admitted, gap), () => _school, () => unread);
        h.Expect(icon.Visible && icon.Tooltip == "Toesig - not connected to your school", "present before any admission, and saying it is not connected");
        Bitmap notConnected = icon.Picture();
        connected = true;
        icon.RefreshNow();
        h.Expect(icon.Tooltip == "Toesig - connected, not in a room", "connected: the tooltip, which Narrator reads, says so");
        Bitmap notInRoom = icon.Picture();
        admitted = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        icon.RefreshNow();
        Bitmap inRoom = icon.Picture();
        h.Expect(icon.Tooltip == "Toesig - in a room, your screen is being watched", "in a room: says the screen is watched");
        h.Expect(Differs(notConnected, notInRoom) && Differs(notInRoom, inRoom) && Differs(notConnected, inRoom), "each state draws its own picture");
        h.Expect(Differs(Greyed(notConnected), Greyed(notInRoom)) && Differs(Greyed(notInRoom), Greyed(inRoom)), "and its own shape, told apart without colour: a ring struck through, a ring, a filled disc");

        string[] menu = icon.MenuNames();
        h.Expect(menu.SequenceEqual(StudentPanel.Build(_school, new PanelSituation(true, admitted)).Lines), "its menu is built when it opens, from the agent and the school's branding at that moment, each line an item Narrator reads whole");
        (string Name, string Text, Size Size, bool Separator)[] items = icon.MenuItems();
        h.Expect(items.Where(i => !i.Separator).All(i => i.Size.Height * 96 / icon.MenuDpi >= 24 && !string.IsNullOrWhiteSpace(i.Name)), "every item at least 24 logical pixels high at this display's scale (WCAG 2.2's smallest target) and named");
        admitted = admitted with { RoomName = "Maths & Science " + new string('x', 200) };
        (string Name, string Text, Size Size, bool Separator)[] named = icon.MenuItems();
        h.Expect(named.Any(i => i.Text.StartsWith("Maths && Science", StringComparison.Ordinal) && i.Name.StartsWith("Maths & Science", StringComparison.Ordinal)), "an ampersand in a name is drawn as one, never taken as a keyboard shortcut");
        h.Expect(named.All(i => i.Text.Split('\n').All(part => part.Length <= 57)), "and a name with no spaces is broken to the menu's width, never running off the screen");
        h.Expect(named.Where(i => !i.Separator).All(i => Squeezed(i.Text.Replace("&&", "&", StringComparison.Ordinal)) == Squeezed(i.Name)), "and nothing of any line is lost to the wrapping: the lines drawn, joined, are the whole sentence Narrator reads (W26-S3-AC2 on Windows)");
        admitted = admitted with { RoomName = "Grade 9 Mathematics" };

        // @ac(W52-S13-AC1) The real icon's menu in a study room with no picture to take, its gap as the session reads it from capture: it
        // says the teacher still sees which applications are open, and the tabs where the extension is installed, as the Mac's does.
        Admission? watched = admitted;
        admitted = admitted with { Scope = CaptureScope.StudyWindows };
        gap = "window_minimised";
        string[] gapMenu = icon.MenuNames();
        h.Expect(gapMenu.Any(line => line.StartsWith("Your study window is minimised", StringComparison.Ordinal) && line.Contains("They can still see which applications are open, and which browser tabs where Toesig's browser extension is installed.", StringComparison.Ordinal)), "the real icon's menu, opened with no picture to take in a study room, says the applications and the tabs the teacher still sees");
        gap = null;
        admitted = watched;

        unread = 3;
        icon.RefreshNow();
        h.Expect(icon.Tooltip.EndsWith("3 messages from your teacher waiting", StringComparison.Ordinal) && Differs(inRoom, icon.Picture()), "messages waiting: the count is drawn on the icon and said in the tooltip");
        unread = 0;
        icon.RefreshNow();
        h.Expect(!Differs(inRoom, icon.Picture()), "and when none wait, the picture goes back to the room's");
        icon.Quiet = true;
        icon.Announce(Toesig.Agent.Core.Chat.StudentChatCopy.UnreadAnnouncement);
        h.Expect(icon.LastAnnouncement == Toesig.Agent.Core.Chat.StudentChatCopy.UnreadAnnouncement, "a message waiting is announced from the icon as a notification, which Narrator reads");

        // The icon's notification under a title of its own, with its text; showing one says whether it was given to Windows. What is longer
        // than a notification holds is cut with an ellipsis (D209). The block list's notices went out this way in W50-S6 and are told in a
        // notice of Toesig's own since W52-S15-AC2 (StudentNoticeTests), since Windows can hold a notification back.
        const string title = "Chess is not allowed in Grade 9 Mathematics";
        const string text = "Your school does not allow Chess during Grade 9 Mathematics. Save your work, then close it.";
        h.Expect(icon.Announce(title, text) && icon.LastAnnouncementTitle == title && icon.LastAnnouncement == text, "a notification from the icon is shown under its own title, never Toesig's, with its text, and says it was given to Windows");
        string longTitle = "Chess is not allowed in Grade 10 Physical Sciences, Term 3 Assessment, Paper 2, Section B";
        string longText = "Your school does not allow Chess during " + new string('R', 300) + ". Save your work, then close it.";
        h.Expect(icon.Announce(longTitle, longText) && icon.LastAnnouncementTitle is { Length: 63 } cut && cut.EndsWith('\u2026') && longTitle.StartsWith(cut[..^1], StringComparison.Ordinal) && icon.LastAnnouncement is { Length: 255 } cutText && cutText.EndsWith('\u2026') && longText.StartsWith(cutText[..^1], StringComparison.Ordinal), "a title longer than the 63 characters a notification holds, or a text longer than its 255, is cut to them and ends in an ellipsis, never cut off with nothing to say so");
        string emoji = "Chess is not allowed in " + new string('R', 37) + "\U0001F3C6 Cup";
        h.Expect(icon.Announce(emoji, text) && icon.LastAnnouncementTitle is { Length: 62 } before && !char.IsHighSurrogate(before[^2]) && emoji.StartsWith(before[..^1], StringComparison.Ordinal), "a cut that would fall inside a character outside the Basic Multilingual Plane falls before it, never between its two halves");
        var gone = new WindowsStatusIcon(ui, () => new PanelSituation(true), () => _school, () => 0) { Quiet = true };
        gone.Dispose();
        h.Expect(!gone.Announce(title, text), "an icon no longer in the notification area says the notification was not shown, so whoever had something to say can try again");
        admitted = null;
        connected = false;
        icon.RefreshNow();
        h.Expect(icon.Tooltip == "Toesig - not connected to your school" && icon.MenuNames()[2] == "Not connected to your school", "the connection gone: the icon and its menu say so at once, keeping nothing from before");
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");

        using var broken = new WindowsStatusIcon(ui, () => throw new InvalidOperationException("the test's state cannot be read"), () => _school, () => 0);
        h.Expect(broken.Tooltip == "Toesig" && broken.MenuNames().SequenceEqual([StudentPanelCopy.Unreadable, StudentPanelCopy.Attribution]), "a state that cannot be read: the icon says Toesig and its menu says so, pointing to the bar, never the menu from before");
        h.Expect(!Differs(broken.Picture(), inRoom), "and it is drawn as in a room, the state that says the most, never left without a picture or showing less");
        using var unthemed = new WindowsStatusIcon(ui, () => new PanelSituation(true), () => throw new IOException("the test's theme cannot be read"), () => 0);
        h.Expect(unthemed.MenuNames().SequenceEqual([StudentPanelCopy.Unreadable, StudentPanelCopy.Attribution]), "and so is a theme that cannot be read");
        h.Expect(ui.Faults == 0, "without failing the interface thread the indicator lives on");
    }

    /// <summary>
    /// @ac(W57-S4-AC2) The menu opened as a child opens it, by the messages that Windows sends an icon that is clicked, from the first click after
    /// the agent starts. Until W57 the first opened nothing: Windows Forms calls off the opening of a menu that is empty unless it is told
    /// otherwise, and this one is filled as it opens. Every other test here fills it first and so could not see it. The pointer is in the
    /// screen's bottom right corner for each click, where the icon is, and is put back: a menu opens where the pointer is, and it has to be whole on
    /// the screen there, from empty and when it has grown since it was last open.
    /// </summary>
    private static void FirstClick(Harness h)
    {
        h.Section("the icon's menu, opened by the click that Windows sends it (W57-S4-AC2)");
        foreach (bool right in new[] { false, true })
        {
            string click = right ? "a right click" : "a click";
            var room = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
            var situation = new PanelSituation(true, room, null, true, "Ms Dube", MayListen: true, MicrophoneOn: true);
            using var ui = new InterfaceThread();
            using var icon = new WindowsStatusIcon(ui, () => situation, () => _school, () => 0);
            uint thread = ui.Run(WindowMessages.GetCurrentThreadId);
            h.Expect(!icon.MenuOnScreen().Open, "nothing is open before anybody clicks");

            static string Not(string[] opened) => opened.Length == 1 ? $" ({opened[0]})" : "";
            string[] Opened()
            {
                Rectangle screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                Point before = System.Windows.Forms.Cursor.Position;
                System.Windows.Forms.Cursor.Position = new Point(screen.Right - 1, screen.Bottom - 1);
                try
                {
                    bool open = WindowMessages.ClickIcon(thread, right) > 0 && Eventually.Reaches(() => icon.MenuOnScreen().Open ? 1 : 0, 1);
                    (_, Rectangle where, string[] names) = icon.MenuOnScreen();
                    return !open ? ["no menu opened"] : screen.Contains(where) && where.Height > 100 ? names : [$"not whole on the screen: {where} of {screen}"];
                }
                finally
                {
                    icon.CloseMenu();
                    System.Windows.Forms.Cursor.Position = before;
                }
            }

            string[] opened = Opened();
            int lines = opened.Length;
            h.Expect(opened.SequenceEqual(StudentPanel.Build(_school, situation).Lines), $"the first time, a teacher listening, {click} opens the menu, whole and on the screen{Not(opened)}");
            situation = new PanelSituation(false, room with { Watchers = "Ms Dube and Mr Naidoo" }, null, true, "Ms Dube", Away: true, MayListen: true);
            opened = Opened();
            h.Expect(opened.Length > lines && opened.SequenceEqual(StudentPanel.Build(_school, situation).Lines), $"and the next time, with more to say, {click} opens it with what is so now, whole again{Not(opened)}");
            h.Expect(ui.Faults == 0, "and nothing on the interface thread failed");
        }
    }

    private sealed class ShownIndicator : IIndicatorSurface
    {
        public bool Refuse { get; set; }

        public bool IsShowing { get; private set; }

        public void Show(IndicatorContent content) => IsShowing = !Refuse ? true : throw new IndicatorException("refused by the test");

        public void Clear() => IsShowing = false;
    }

    private sealed class ScriptedCapture : ICaptureControl
    {
        public bool WillNotStop { get; set; }

        public bool IsCapturing { get; private set; }

        public bool StartCapture(HeldMembership held, CaptureScope scope) => IsCapturing = true;

        public void StopCapture() => IsCapturing = WillNotStop;
    }

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!);

    // A line with its spaces and line breaks taken out, so a sentence wrapped across lines compares with the same sentence whole.
    private static string Squeezed(string text) => string.Concat(text.Where(c => c is not ' ' and not '\n' and not '\r'));

    private static string WindowsIndicatorDescription() =>
        (string)typeof(WindowsIndicator).Assembly.GetType("Toesig.Agent.Surfaces.WindowsIndicator+IndicatorForm")!.GetField("Description", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    private static bool Differs(Bitmap one, Bitmap two)
    {
        if (one.Size != two.Size)
        {
            return true;
        }

        for (int y = 0; y < one.Height; y++)
        {
            for (int x = 0; x < one.Width; x++)
            {
                if (one.GetPixel(x, y) != two.GetPixel(x, y))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The picture as a mask of where anything is drawn at all, every colour the same: what a monochrome rendering would leave.
    private static Bitmap Greyed(Bitmap picture)
    {
        var mask = new Bitmap(picture.Width, picture.Height);
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                mask.SetPixel(x, y, picture.GetPixel(x, y).A > 64 ? Color.Black : Color.White);
            }
        }

        return mask;
    }
}
