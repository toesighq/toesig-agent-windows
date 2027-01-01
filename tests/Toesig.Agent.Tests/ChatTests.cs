using System.Drawing;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S9-AC1) @ac(W35-S9-AC2) @ac(W35-S9-AC3) The conversation with the teacher (as W6, W30-S2 and W22-S1 on macOS): a teacher's
/// message is acknowledged as delivered only once it is drawn, never while the panel is closed or could not draw, and drawn once however
/// often it is sent again; the student's line says "sending" until the server has it; their break and their "finished" are believed only
/// once sent, and the break's words say capture goes on; a link opens only on the student's click, and only an http or https one; a
/// release clears the conversation and takes the panel away, and says so when it cannot. On a real connection to a relay inside the test
/// (development build) and on the real panel on this computer's screen.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ChatTests
{
    // The parts of the chat panel set in each of the website's two faces (design-system.md section 8).
    // The chat panel's running text, held to 15 pixels at least.
    private static readonly string[] _runningParts = ["scope", "body", "notice", "reply"];

    private static readonly string[] _monoParts = ["eyebrow", "sender", "send", "quiet"];
    private static readonly string[] _sansParts = ["scope", "body", "reply"];

    // Made-up addresses, each written in parts so the public tree's check, which refuses a whole address to a host not on its list,
    // reads none of them as one (as its own tests write theirs).
    private const string Web = "https" + "://";
    private const string Plain = "http" + "://";

    private static readonly Guid _tenant = Guid.NewGuid();
    private static readonly Guid _membership = Guid.Parse("22334455-6677-4889-9aab-bccddeeff001");

    public static void Run(Harness h)
    {
        Controller(h);
        Links(h);
        Wire(h);
        Released(h);
        AfterTheRelease(h);
        Replaced(h);
        Panel(h);
        Scrolling(h);
        Look(h);
        WhoCanRead(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
            RoomWide(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Controller(Harness h)
    {
        h.Section("a teacher's message is acknowledged only once it is drawn (W35-S9-AC1, ADR-0039)");

        var surface = new RecordingChat();
        var chat = new ChatController(surface) { SchoolName = () => "Ridge High" };
        var confirmed = new List<string>();
        chat.Confirm = ids => confirmed.AddRange(ids);
        chat.Received("m1", "Ms Dube", "Open page 4", toWholeRoom: false);
        h.Expect(surface.Draws == 1 && surface.Last!.Single() is { Author: ChatAuthor.Teacher, From: "Ms Dube", Body: "Open page 4" } && confirmed.SequenceEqual(["m1"]), "drawn, and then acknowledged as delivered");
        h.Expect(chat.Teacher == "Ms Dube", "and the teacher who wrote is known by the name the server sent");
        chat.Received("m1", "Ms Dube", "Open page 4", toWholeRoom: false);
        h.Expect(surface.Last!.Count == 1 && confirmed.SequenceEqual(["m1", "m1"]), "sent again after a reconnect: drawn once, acknowledged again");
        surface.Fail = true;
        chat.Received("m2", "Ms Dube", "Now page 5", toWholeRoom: true);
        h.Expect(!confirmed.Contains("m2"), "a message the panel could not draw is never acknowledged: the teacher goes on seeing 'sent'");
        surface.Fail = false;
        chat.Received("m2", "Ms Dube", "Now page 5", toWholeRoom: true);
        h.Expect(confirmed.Contains("m2") && surface.Last!.Count == 2 && surface.Last[1].ToWholeRoom, "and when it is sent again and drawn, it is");

        surface.Fail = true;
        chat.Received("m1", "Ms Dube", "Open page 4", toWholeRoom: false);
        surface.Fail = false;
        chat.Received("m9", "Ms Dube", "x", toWholeRoom: false);
        h.Expect(surface.Last!.Any(e => e.Id == "m1"), "a line drawn before stays when a draw of it sent again fails");

        int waited = 0;
        chat.Waiting += count => waited = count;
        surface.ClosedRaced = true;
        chat.Received("raced", "Ms Dube", "as the student closed it", toWholeRoom: false);
        h.Expect(chat.UnreadCount == 1 && !confirmed.Contains("raced") && waited == 1, "a message that raced the student's close waits, unacknowledged, and is said from the icon, never drawing the panel back");
        surface.ClosedRaced = false;
        h.Expect(chat.Reopen() && confirmed.Contains("raced"), "and is acknowledged once the student opens it");

        surface.RaiseClosed();
        chat.Received("m3", "Ms Dube", "Are you there?", toWholeRoom: false);
        chat.Received("m4", "Ms Dube", "Hello?", toWholeRoom: false);
        chat.Received("m4", "Ms Dube", "Hello?", toWholeRoom: false);
        h.Expect(chat.UnreadCount == 2 && !confirmed.Contains("m3") && !confirmed.Contains("m4") && waited == 2, "the student closed the panel: messages wait, counted once each, said from the icon, and none is acknowledged, not having been drawn");
        int draws = surface.Draws;
        chat.ShowNotice("a notice");
        h.Expect(surface.Draws == draws, "and nothing else brings back a panel the student closed");
        h.Expect(chat.Reopen() && chat.UnreadCount == 0 && confirmed.Contains("m3") && confirmed.Contains("m4") && surface.Last!.Any(e => e.Id == "m3") && surface.Last!.Any(e => e.Id == "m4"), "opened again from the icon: drawn, and only then are the waiting messages acknowledged");

        h.Section("the student's own line and statements are believed only once they are sent (W35-S9-AC1, ADR-0035)");
        var sent = new List<(string Reference, string Body)>();
        bool online = true;
        chat.Send = (reference, body) =>
        {
            sent.Add((reference, body));
            return online;
        };
        chat.StudentTyped("  I'm on page 5  ");
        h.Expect(sent.Single().Body == "I'm on page 5" && surface.Last![^1] is { Author: ChatAuthor.Student, Confirmed: false, Body: "I'm on page 5" }, "the student's line is drawn at once as not yet acknowledged, and sent");
        chat.Acknowledged(sent[0].Reference, "server-9");
        h.Expect(surface.Last![^1] is { Id: "server-9", Confirmed: true }, "and when the server acknowledges it, it stops saying 'sending'");
        online = false;
        chat.StudentTyped("hello?");
        h.Expect(surface.LastNotice == StudentChatCopy.Offline, "written with no connection: the panel says it will be sent when the connection comes back");
        chat.StudentTyped("   ");
        h.Expect(sent.Count == 2, "and nothing is sent for nothing typed");
        string keptReference = sent[1].Reference;
        chat.SendKept();
        h.Expect(sent.Count == 3, "a line kept is tried again, and kept while it still cannot go");
        online = true;
        chat.SendKept();
        h.Expect(sent.Count == 4 && sent[3] == (keptReference, "hello?") && surface.LastNotice is null, "when the connection and the room come back it is sent, with its own reference, and the notice goes");
        chat.SendKept();
        h.Expect(sent.Count == 4, "and sent once");
        online = false;
        chat.StudentTyped("first");
        online = true;
        chat.StudentTyped("second");
        h.Expect(sent.Count == 5 && sent[4].Body == "first", "a line written while older ones wait is kept behind them, never sent ahead");
        chat.SendKept();
        h.Expect(sent.Count == 7 && sent[5].Body == "first" && sent[6].Body == "second", "and they go in the order they were written");
        chat.Unsent(sent[6].Reference, "second");
        chat.SendKept();
        h.Expect(sent.Count == 8 && sent[7].Body == "second", "a line the connection took but could not write is kept and sent again");

        bool declare = false;
        chat.DeclareAway = _ => declare;
        surface.RaiseAway(true);
        h.Expect(!chat.Away && surface.LastNotice == StudentChatCopy.NotSent, "stepping away that could not be sent: not marked away, and told to try again, never that it will be sent");
        declare = true;
        surface.RaiseAway(true);
        h.Expect(chat.Away && surface.LastAway && surface.LastNotice == "Away - Ridge High is still recording this screen", "stepping away that was sent: the button turns to 'I'm back', and the words say the screen is still recorded");
        surface.RaiseAway(false);
        h.Expect(!chat.Away && surface.LastNotice is null, "and back again");
        chat.RequestRelease = () => true;
        surface.RaiseFinish();
        h.Expect(surface.LastNotice == StudentChatCopy.FinishSent, "'I've finished' that was sent: a request, and the words say the teacher will release them");

        for (int i = 0; i < ChatController.MaximumEntries + 10; i++)
        {
            chat.Received($"many-{i}", "Ms Dube", $"line {i}", toWholeRoom: false);
        }

        h.Expect(surface.Last!.Count == ChatController.MaximumEntries && surface.Last[^1].Body == $"line {ChatController.MaximumEntries + 9}", "at most fifty lines are kept, the oldest dropped");
        chat.Received("many-0", "Ms Dube", "line 0", toWholeRoom: false);
        h.Expect(surface.Last![^1].Body == "line 0", "and a dropped line sent again is drawn again, not mistaken for one still shown");

        surface.RaiseClosed();
        chat.Received("late", "Ms Dube", "for the room being released", toWholeRoom: false);
        surface.DuringPresent = () =>
        {
            surface.DuringPresent = null;
            chat.Clear();
        };
        int beforeLate = confirmed.Count;
        chat.Reopen();
        surface.DuringPresent = null;
        h.Expect(confirmed.Count == beforeLate && !surface.IsShowing, "a release that comes while the student reopens it: that room's waiting messages are acknowledged under no other, and the panel it drew goes again");
        chat.Received("again", "Ms Dube", "x", toWholeRoom: false);
        int hiddenBefore = surface.Hidden;
        h.Expect(chat.Clear() is null && !surface.IsShowing && chat.UnreadCount == 0 && chat.Teacher is null && !chat.Away, "a release clears it all and takes the panel away, never drawing an empty one");
        h.Expect(surface.Hidden == hiddenBefore + 1 && surface.Last!.Count > 0, "hidden, not redrawn empty");
        surface.FailHide = true;
        h.Expect(chat.Clear() is { } stuck && stuck.Contains("still on the student's screen", StringComparison.Ordinal), "and a panel that could not be taken away is said, for the release to report");
    }

    private static void Replaced(Harness h)
    {
        h.Section("a room's conversation never carries into another, nor outlives an indicator that would not show (W35-S9-AC3)");

        var surface = new RecordingChat();
        var chat = new ChatController(surface);
        var indicator = new ShownIndicator();
        var effects = new MembershipEffects(indicator, new StillCapture(), clearChat: chat.Clear);
        effects.ApplyAdmission(new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9", null), [MembershipEffects.IndicatorShow]);
        chat.Received("a1", "Ms Dube", "room A", toWholeRoom: false);
        effects.ApplyAdmission(new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 10", null), [MembershipEffects.IndicatorShow]);
        h.Expect(!surface.IsShowing && chat.Teacher is null, "the indicator naming another room: the first room's conversation is gone");
        chat.Received("b1", "Mr Naidoo", "room B", toWholeRoom: false);
        indicator.Refuse = true;
        effects.ApplyAdmission(effects.Admitted!, [MembershipEffects.IndicatorShow]);
        h.Expect(!surface.IsShowing && effects.Admitted is null, "and an indicator that would not show again takes the conversation with it");
    }

    private static void Links(Harness h)
    {
        h.Section("only an http or https link in a teacher's message can be opened, and only by the student (W35-S9-AC2)");

        IReadOnlyList<(int Start, int Length, Uri Address)> found = ChatLinks.Openable("See " + Web + "example.org/page, and " + Plain + "maths.example/4.");
        h.Expect(found.Count == 2 && found[0].Address.AbsoluteUri == Web + "example.org/page" && found[1].Address.Host == "maths.example", "http and https links are found, without the punctuation after them");
        h.Expect(ChatLinks.Openable("file" + ":///C:/Windows javascript:alert(1) mailto:a" + "@" + "b.c ftp" + "://x.example").Count == 0, "file, javascript, mailto and every other scheme stay plain text");
        h.Expect(ChatLinks.Openable(Web + "school.example" + "@" + "evil.example/").Count == 0, "and a link that hides its real host behind a name is not offered");
        h.Expect(StudentChatCopy.CleanBody("see " + Web + "evil.example/\u202Eelpmaxe\u200B") == "see " + Web + "evil.example/elpmaxe", "a message's direction marks and invisible characters are removed, so a link reads as where it goes");
        h.Expect(StudentChatCopy.CleanBody("a\u2028b\n\n\n\n\nYou\r\nc") == "a\nb\n\nYou\nc", "its line breaks kept, two at most in a row, so it cannot draw lines that pass for the panel's own");
        h.Expect(StudentChatCopy.CleanBody("a\n \n \n \nb\rc") == "a\n\nb\nc", "lines of only spaces count as empty, and a lone carriage return is a line break");
    }

    private static void Wire(Harness h)
    {
        h.Section("the chat's own messages meet the schema copy (W35-S9-AC1)");

        Guid device = Guid.NewGuid();
        h.Expect(ChatWire.Problem(ChatWire.StudentMessage(_tenant, device, _membership, "ref-1", "hello"), "StudentMessage") is null, "the student's line");
        h.Expect(ChatWire.Problem(ChatWire.Delivered(_tenant, device, _membership, Enumerable.Range(0, ChatWire.MaximumDelivered).Select(i => $"m{i}")), "ChatDelivered") is null, "a delivery acknowledgement of up to a hundred messages");
        h.Expect(ChatWire.Problem(ChatWire.Delivered(_tenant, device, _membership, Enumerable.Range(0, ChatWire.MaximumDelivered + 1).Select(i => $"m{i}")), "ChatDelivered") is not null, "and not more, which is why they are sent in hundreds");
        h.Expect(ChatWire.Problem(ChatWire.Away(_tenant, device, _membership, true), "AwayStatus") is null && ChatWire.Problem(ChatWire.ReleaseRequest(_tenant, device, _membership), "ReleaseRequest") is null, "a break and a request to be released");
    }

    private static void Released(Harness h)
    {
        h.Section("a release clears the conversation as it clears the indicator, and says when it cannot (W35-S9-AC3, ADR-0015)");

        var surface = new RecordingChat();
        var chat = new ChatController(surface);
        var indicator = new ShownIndicator();
        var effects = new MembershipEffects(indicator, new StillCapture(), clearChat: chat.Clear);
        var admission = new Admission(_membership, CaptureScope.FullDesktop, "Grade 9", null);
        effects.ApplyAdmission(admission, [MembershipEffects.IndicatorShow]);
        chat.Received("m1", "Ms Dube", "hello", toWholeRoom: false);
        EffectOutcome cleared = effects.ApplyRelease(_membership, [MembershipEffects.IndicatorClear]);
        h.Expect(cleared.Applied.SequenceEqual([MembershipEffects.IndicatorClear]) && !surface.IsShowing && !indicator.IsShowing, "released: the indicator and the conversation are both gone, the clear applied");

        effects.ApplyAdmission(admission with { Membership = Guid.NewGuid() }, [MembershipEffects.IndicatorShow]);
        chat.Received("m2", "Ms Dube", "hello again", toWholeRoom: false);
        surface.FailHide = true;
        EffectOutcome stuck = effects.ApplyRelease(effects.Admitted!.Membership, [MembershipEffects.IndicatorClear]);
        surface.FailHide = false;
        h.Expect(stuck.Failed.SingleOrDefault() is { Effect: MembershipEffects.IndicatorClear } failure && failure.Detail.Contains("chat panel", StringComparison.Ordinal) && !indicator.IsShowing, "a conversation that would not go: the clear reported failed, naming it, though the indicator went, so the release stays owed");
    }

    // @ac(W44-S2-AC6) The independent review before the first release to a family (W35-S18-AC6, R7-3): a break the student declared, a line that could not be
    // written, a notice and the icon's open could each land just after a release cleared the conversation, and draw the panel again for a
    // room that had ended, saying the student was away into the next one. A release closes the conversation until the next room opens it.
    private static void AfterTheRelease(Harness h)
    {
        h.Section("nothing the student pressed just before a release draws the panel after it, and the next room's conversation draws again (W35-S18-AC6's review, R7-3, ADR-0015)");

        var late = new RecordingChat();
        var chat = new ChatController(late) { SchoolName = () => "Ridge High" };
        var indicator = new ShownIndicator();
        var effects = new MembershipEffects(indicator, new StillCapture(), clearChat: chat.Clear);
        var room = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9", null);
        effects.ApplyAdmission(room, [MembershipEffects.IndicatorShow]);
        chat.Received("r1", "Ms Dube", "hello", toWholeRoom: false);
        h.Expect(late.IsShowing, "a room's conversation on the screen");
        chat.DeclareAway = away =>
        {
            // The release lands while the break is being sent, so its answer comes after it.
            _ = effects.ApplyRelease(room.Membership, [MembershipEffects.IndicatorClear]);
            return away;
        };
        late.RaiseAway(true);
        h.Expect(!late.IsShowing && !chat.Away, "a break answered after the release draws no panel, and nothing says the student is away");
        chat.Unsent("ref-late", "a line handed over before the release");
        chat.ShowNotice(StudentChatCopy.Offline);
        h.Expect(!late.IsShowing, "nor does a line that could not be written after all, or a notice");
        h.Expect(!chat.Reopen() && !late.IsShowing, "nor the icon's open, after the release");

        effects.ApplyAdmission(room with { Membership = Guid.NewGuid() }, [MembershipEffects.IndicatorShow]);
        chat.Begin();
        h.Expect(chat.Reopen() && late.IsShowing && !chat.Away && late.LastNotice is null && late.Last is { Count: 0 }, "the next room opens its conversation again, empty, with nothing of the last room's break, notice or unsent line in it");
    }

    // @ac(W35-S22-AC5) The transcript follows a new message only when the student is at its end or the message is their own (W18-S8-AC11):
    // a teacher's message never pulls a student who is reading back, and an acknowledgement, which adds no message, moves nothing.
    private static void Scrolling(Harness h)
    {
        h.Section("the transcript follows a new message only when the student is at its end or it is their own; a teacher's never pulls a student reading back, and an acknowledgement moves nothing (W35-S22-AC5, as W18-S8-AC11)");

        using var ui = new InterfaceThread();
        using var panel = new WindowsChatPanel(ui, _ => true);
        var chat = new ChatController(panel) { SchoolName = () => "Ridge High" };
        string? reference = null;
        chat.Send = (sent, _) =>
        {
            reference = sent;
            return true;
        };
        for (int i = 0; i < 30; i++)
        {
            chat.Received("m" + i, "Ms Dube", $"Line {i} of a conversation long enough to fill the transcript.", toWholeRoom: false);
        }

        h.Expect(TaskbarPictures.AreToesigs(ui), "in the taskbar the chat has Toesig's picture");
        (int scrolled, int most) = panel.ScrollPosition();
        h.Expect(most > 0 && scrolled >= most - 10, "a conversation longer than the transcript is drawn at its end");
        panel.ScrollToTop();
        chat.Received("late", "Ms Dube", "A message while the student reads back.", toWholeRoom: false);
        h.Expect(panel.ScrollPosition().Scrolled == 0, "a teacher's message while the student reads back leaves them where they are");
        panel.TypeAndSend("My own answer");
        (scrolled, most) = panel.ScrollPosition();
        h.Expect(scrolled >= most - 10, "the student's own message takes them to the end, where it is");
        panel.ScrollToTop();
        if (reference is not null)
        {
            chat.Acknowledged(reference, "server-1");
        }

        h.Expect(reference is not null && panel.ScrollPosition().Scrolled == 0 && panel.Transcript().Contains(StudentChatCopy.You), "the server's acknowledgement of it, which adds nothing, is drawn and moves nothing");
        panel.ScrollToEnd();
        chat.Received("end", "Ms Dube", "And one while the student is at the end.", toWholeRoom: false);
        (scrolled, most) = panel.ScrollPosition();
        h.Expect(scrolled >= most - 10, "while the student is at the end, a teacher's message is followed");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Look(Harness h)
    {
        h.Section("the chat panel looks like the product and reads as a conversation, its typefaces asked for only when it first draws (ADR-0086, as W18-S4-AC7 on the Mac)");

        using var ui = new InterfaceThread();
        var school = new Toesig.Agent.Core.Theme.ThemeTokens("Riverside Primary", "#2f6f4e", "#ffffff", false, 1, null, null);
        ChatEntry[] entries =
        [
            new("m1", ChatAuthor.Teacher, "Ms Dube", "Please open " + Web + "example.org/maths and start on question 4.", false, true),
            new("s1", ChatAuthor.Student, null, "On it.", false, true),
        ];
        int asked = 0;
        Typefaces? Faces()
        {
            asked++;
            return Typefaces.ForProcess(_ => { });
        }

        using (var panel = new WindowsChatPanel(ui, _ => true, () => school, Faces, new IndicatorSettings(() => false, () => 100)))
        {
            h.Expect(!panel.Drawn && asked == 0, "made with the agent, it draws nothing and asks for no typeface: an agent never messaged never loads them");
            panel.Present(entries, StudentChatCopy.AwayNotice("Riverside Primary"), away: true);
            panel.Present(entries, null, away: false);
            h.Expect(panel.Drawn && asked == 1, "the first message draws it and asks for the typefaces, once");
            h.Expect(panel.AwayButtonText() == StudentChatCopy.AwayButton && panel.QuietFits().All(fit => fit.Width >= fit.Needed), "back from a break, each quiet button is as wide as its words again: 'I'm stepping away' whole, never cut to the width 'I'm back' needed");
            h.Expect(!panel.SendEnabled, "Send stays closed while there is nothing to send, as the Mac's");
            panel.TypeOnly("On my way");
            bool opens = panel.SendEnabled;
            panel.TypeOnly("   ");
            h.Expect(opens && !panel.SendEnabled, "it opens once a reply is typed, and spaces alone are nothing to send");
            panel.TypeOnly("");
            IReadOnlyDictionary<string, Font> faces = panel.FacesShown();
            h.Expect(_monoParts.All(part => faces[part].FontFamily.Name == "JetBrains Mono") && _sansParts.All(part => faces[part].FontFamily.Name == "Plus Jakarta Sans") && faces["notice"].FontFamily.Name == "Plus Jakarta Sans Medium", "its title, senders and buttons are in JetBrains Mono, its words and field in Plus Jakarta Sans and its notice in that face's medium weight");
            h.Expect(_runningParts.All(part => faces[part].SizeInPoints >= 11.25f), "and none of its running text under 15 pixels (11.25 points), where Windows' text drawing would run the sans's words together");
            panel.Present(entries, StudentChatCopy.AwayNotice("Riverside Primary"), away: true);
            (List<(string Text, Color Foreground, Color Background)> words, List<(bool Student, Color Rule)> rules) = panel.Colours();
            SetupTheme theme = panel.ThemeShown!;
            // D477, the owner's words: a Site Admin may give a parent a copy of the messages, so "only the staff" was not true. As the Mac's.
            h.Expect(words.Any(w => w.Text == "The staff at your school who supervise this room can read what you write here, and your parent or guardian can ask the school for a copy. Other students cannot."), "under the title, who can read what the student writes, a parent's copy included (D477)");
            h.Expect(words.Count >= 9 && words.All(w => ToesigPalette.Contrast(w.Foreground, w.Background) >= 4.5), $"every word on it reads at 4.5:1 or more against what it is drawn on: the title, the scope, each sender and message, a link, the notice and each button ({words.Count} measured)");
            h.Expect(rules.SequenceEqual([(false, ToesigPalette.Ink), (true, theme.Accent)]) && theme.Accent == ToesigPalette.Parse("#2f6f4e"), "the teacher's message has an ink rule and the student's the school's accent, a fill");
            h.Expect(words.All(w => w.Foreground.ToArgb() != theme.Accent.ToArgb()), "and the school's accent is never a word's colour");
            h.Expect(words.Any(w => w.Text.StartsWith("Away", StringComparison.Ordinal) && w.Foreground == ToesigPalette.Live && w.Background == ToesigPalette.LiveSoft), "its notice is ochre on soft ochre, never red: stepping away is the student's own word, not a fault");
            h.Expect(words.Any(w => w.Text == StudentChatCopy.ReplyLabel && w.Foreground == ToesigPalette.Muted && w.Background == ToesigPalette.Sunken), "the reply's prompt is drawn in the muted colour, measured with the rest, never in Windows' grey, which is under 4.5:1 there");
        }

        string[] wanted = [StudentChatCopy.ReplyLabel, StudentChatCopy.SendButton, StudentChatCopy.AwayButton, StudentChatCopy.FinishButton, StudentChatCopy.CloseButton];
        string[] teacherOnly = [];
        using (var plain = new WindowsChatPanel(ui, _ => true, () => school, () => null, new IndicatorSettings(() => false, () => 100)))
        {
            plain.Present(entries, null, away: false);
            IReadOnlyDictionary<string, Font> faces = plain.FacesShown();
            string[] reached = [.. plain.Controls().Select(c => c.Name)];
            h.Expect(plain.IsShowing && faces["body"].FontFamily.Name == Typefaces.SystemSans && faces["sender"].FontFamily.Name == Typefaces.SystemMono && reached.Where(wanted.Contains).SequenceEqual(wanted), "without the website's typefaces it still opens, in Windows' own, and a Tab press reaches the same controls in Windows' own order: the reply, Send and the three quiet words" + (reached.Where(wanted.Contains).SequenceEqual(wanted) ? "" : ": " + string.Join(", ", reached)));
            plain.Present([entries[1]], null, away: false);
            teacherOnly = [.. plain.Controls().Select(c => c.Name)];
        }

        h.Expect(teacherOnly.SequenceEqual(wanted), "and the list is what Windows reaches, not a list written down: with no link on show it is exactly those five" + (teacherOnly.SequenceEqual(wanted) ? "" : ": " + string.Join(", ", teacherOnly)));

        using (var contrast = new WindowsChatPanel(ui, _ => true, () => school, () => null, new IndicatorSettings(() => true, () => 100)))
        {
            contrast.Present(entries, null, away: false);
            h.Expect(contrast.ThemeShown == SetupTheme.FromSystem() && contrast.Colours().Rules.All(r => r.Rule == SystemColors.WindowText || r.Rule == SystemColors.Highlight), "under Windows' high contrast it wears Windows' colours, the person's own, and no school's");
        }

        using (var refused = new WindowsChatPanel(ui, _ => true, () => school, () => throw new InvalidOperationException("planted: a face that cannot be made"), new IndicatorSettings(() => false, () => 100)))
        {
            refused.Present(entries, null, away: false);
            h.Expect(refused.IsShowing && refused.FacesShown()["body"].FontFamily.Name == Typefaces.SystemSans, "a typeface that throws as the panel is made costs the panel nothing but the face: it is drawn in Windows' own, and the message is shown");
        }

        bool contrastNow = false;
        using (var changing = new WindowsChatPanel(ui, _ => true, () => school, () => null, new IndicatorSettings(() => contrastNow, () => 100)))
        {
            changing.Present(entries, null, away: false);
            changing.TypeOnly("half a reply");
            var moved = new Point(200, 150);
            ui.Run(() => System.Windows.Forms.Control.FromHandle(changing.Handle)!.Location = moved);
            changing.TakeKeyboard();
            bool held = changing.HasKeyboard, before = changing.ThemeShown != SetupTheme.FromSystem();
            contrastNow = true;

            // No message arrives: Windows' own settings message, which it sends when high contrast is turned on, is what remakes the panel.
            _ = WindowMessages.Send(changing.Handle, 0x001A, 0, 0, 2000);
            bool remade = Eventually.Reaches(() => changing.ThemeShown == SetupTheme.FromSystem() ? 1 : 0, 1);
            Point after = ui.Run(() => System.Windows.Forms.Control.FromHandle(changing.Handle)!.Location);
            h.Expect(before && remade && changing.Colours().Rules.All(r => r.Rule == SystemColors.WindowText || r.Rule == SystemColors.Highlight) && changing.IsShowing && changing.ReplyText == "half a reply" && after == moved, $"high contrast turned on later in the day with no message arriving: Windows' settings message makes the panel again at once in Windows' colours, where the student had put it ({after}), the half-typed reply kept");
            h.Expect(held && changing.HasKeyboard, "and the keyboard, which the student was typing with, is in the remade panel");
        }

        // On a display with room and on the least a family's laptop offers (1,366 by 768 at 125%, or 1,920 by 1,080 at 175%, less Windows 11's
        // taskbar), given rather than read from the computer the tests run on.
        foreach ((string display, Rectangle area) in new[] { ("a display with room", new Rectangle(0, 0, 1920, 1032)), ("a laptop's least", new Rectangle(0, 0, 1093, 566)) })
        {
            foreach (int text in new[] { 100, 175, 225 })
            {
                using var small = new WindowsChatPanel(ui, _ => true, () => school, Faces, new IndicatorSettings(() => false, () => text), () => area);
                small.Present(entries, StudentChatCopy.AwayNotice("Riverside Primary"), away: true);
                Rectangle panel = ui.Run(() =>
                {
                    var form = (System.Windows.Forms.Form)System.Windows.Forms.Control.FromHandle(small.Handle)!;
                    form.Size = form.MinimumSize;
                    return form.Bounds;
                });
                (List<(string Name, Rectangle Bounds)> placed, Rectangle client) = small.LayoutShown();
                var faults = new List<string>();
                for (int i = 0; i < placed.Count; i++)
                {
                    if (!client.Contains(placed[i].Bounds))
                    {
                        faults.Add($"{placed[i].Name} at {placed[i].Bounds} is outside {client}");
                    }

                    for (int j = i + 1; j < placed.Count; j++)
                    {
                        if (placed[i].Bounds.IntersectsWith(placed[j].Bounds))
                        {
                            faults.Add($"{placed[i].Name} and {placed[j].Name} overlap");
                        }
                    }
                }

                int line = System.Windows.Forms.TextRenderer.MeasureText("Ag", small.FacesShown()["body"], Size.Empty, System.Windows.Forms.TextFormatFlags.NoPadding).Height;
                int conversation = placed.Single(p => p.Name == StudentChatCopy.Conversation).Bounds.Height;

                // The panel is never taller than the display it opens on, and where its parts need more than it shows, its body scrolls to
                // them: on a laptop's least at a larger text size; never on a display with room at Windows' own.
                bool scrolls = small.BodyScrolls, inside = panel.Height <= area.Height && panel.Width <= area.Width && area.Contains(panel);
                bool needs = client.Height > ui.Run(() => System.Windows.Forms.Control.FromHandle(small.Handle)!.ClientSize.Height);
                h.Expect(inside && scrolls == needs && (text == 100 && area.Height > 1000 ? !scrolls : true) && (area.Height < 600 && text == 225 ? scrolls : true), $"on {display} at {text}% text the panel at its smallest ({panel}) is inside the display's working area ({area}), its body {(scrolls ? "scrolling to the parts it cannot show" : "showing every part")} ({client.Height} high)");
                h.Expect(faults.Count == 0 && conversation >= 2 * line && small.QuietFits().All(fit => fit.Width >= fit.Needed), $"made as small as it may be on {display} at {text}% text, with a notice showing: every control inside the panel and none over another, the conversation two lines high at least ({conversation} pixels), and every button as wide as its words, wrapped where it must be" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(3)) + " [" + string.Join(", ", placed.Select(p => $"{p.Name[..Math.Min(12, p.Name.Length)]} {p.Bounds}")) + $" in {client}]"));
            }
        }

        using (var large = new WindowsChatPanel(ui, _ => true, () => school, Faces, new IndicatorSettings(() => false, () => 225)))
        {
            large.Present(entries, StudentChatCopy.AwayNotice("Riverside Primary"), away: true);
            (List<(string Name, Rectangle Bounds)> placed, Rectangle client) = large.LayoutShown();
            var overlapping = new List<string>();
            for (int i = 0; i < placed.Count; i++)
            {
                for (int j = i + 1; j < placed.Count; j++)
                {
                    if (placed[i].Bounds.IntersectsWith(placed[j].Bounds))
                    {
                        overlapping.Add($"{placed[i].Name} and {placed[j].Name}");
                    }
                }
            }

            bool inside = placed.All(p => client.Contains(p.Bounds));
            h.Expect(Math.Abs(large.FacesShown()["body"].SizeInPoints - (15 * 0.75f * 2.25f)) < 0.01f && inside && overlapping.Count == 0 && large.QuietFits().All(fit => fit.Width >= fit.Needed), "at Windows' largest text size its words are larger, as the indicator's and setup's, and every control is still inside the panel and none over another" + (overlapping.Count == 0 ? "" : ": " + string.Join("; ", overlapping)));
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // @ac(W63-S1-AC8) The sentence under the title says who can read what a child types, a parent's copy included (D477). It is longer
    // than the one before it, so at every size the window is drawn at it is held to wrapping whole, to the window staying on the screen
    // and to a message that arrives being on show without the student scrolling; at Windows' own text size, to a short conversation
    // showing whole. A notice that makes the window taller moves it up, not off the screen. Pictured when TOESIG_RENDER_DIR names a folder.
    private static void WhoCanRead(Harness h)
    {
        h.Section("the sentence that says who can read the chat wraps whole, the window stays on the screen and a new message is on show at every size; at 100% text a short conversation shows without scrolling (W63-S1-AC8)");

        h.Expect(StudentChatCopy.Scope == "The staff at your school who supervise this room can read what you write here, and your parent or guardian can ask the school for a copy. Other students cannot.", "the sentence is the owner's, word for word (D477)");

        using var ui = new InterfaceThread();
        var school = new Toesig.Agent.Core.Theme.ThemeTokens("Riverside Primary", "#2f6f4e", "#ffffff", false, 1, null, null);
        ChatEntry[] entries =
        [
            new("m1", ChatAuthor.Teacher, "Ms Dube", "Please start on question 4.", false, true),
            new("s1", ChatAuthor.Student, null, "On it.", false, true),
        ];
        ChatEntry[] more = [.. entries, new("m2", ChatAuthor.Teacher, "Ms Dube", "Show your working.", false, true)];
        string? folder = Environment.GetEnvironmentVariable("TOESIG_RENDER_DIR");
        const System.Windows.Forms.TextFormatFlags Wrapping = System.Windows.Forms.TextFormatFlags.WordBreak | System.Windows.Forms.TextFormatFlags.NoPrefix
            | System.Windows.Forms.TextFormatFlags.NoPadding | System.Windows.Forms.TextFormatFlags.TextBoxControl;

        // The screens are given in the units the panel is designed in, so a computer at another display scale asks the same of it.
        int dpi = ui.Run(() =>
        {
            using var probe = new System.Windows.Forms.Control();
            _ = probe.Handle;
            return probe.DeviceDpi;
        });
        Rectangle Screenful(int width, int height) => new(0, 0, width * dpi / 96, height * dpi / 96);
        Rectangle room = Screenful(1920, 1032), laptop = Screenful(1093, 566);
        Rectangle Bounds(WindowsChatPanel panel) => ui.Run(() => System.Windows.Forms.Control.FromHandle(panel.Handle)!.Bounds);

        foreach ((string display, string name, Rectangle area) in new[] { ("a display with room", "room", room), ("a laptop's least", "laptop", laptop) })
        {
            foreach (int text in new[] { 100, 175, 225 })
            {
                using var panel = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => text), () => area);
                panel.Present(entries, null, away: false);
                (bool first, string at1) = NewestOnShow(ui, panel);
                h.Expect(first, $"the conversation's newest line is on show as the panel opens, on {display} at {text}% text ({at1})");
                (List<(string Name, Rectangle Bounds)> placed, Rectangle client) = panel.LayoutShown();
                Rectangle scope = placed.SingleOrDefault(p => p.Name == StudentChatCopy.Scope).Bounds;
                Font face = panel.FacesShown()["scope"];
                int needed = System.Windows.Forms.TextRenderer.MeasureText(StudentChatCopy.Scope, face, new Size(Math.Max(1, scope.Width), int.MaxValue), Wrapping).Height;
                int line = System.Windows.Forms.TextRenderer.MeasureText("Ag", face, Size.Empty, System.Windows.Forms.TextFormatFlags.NoPadding).Height;
                (_, int most) = panel.ScrollPosition();
                int conversation = placed.Single(p => p.Name == StudentChatCopy.Conversation).Bounds.Height;
                h.Expect(!scope.IsEmpty && scope.Height >= needed && scope.Right <= client.Right && scope.Left >= client.Left,
                    $"on {display} at {text}% text it wraps whole: {needed / Math.Max(1, line)} lines of words, {needed} pixels of them in {scope.Height}, inside the panel's width");
                Rectangle window = Bounds(panel);
                h.Expect(area.Contains(window), $"and the window ({window}) is inside the screen's working area ({area})");
                if (text == 100)
                {
                    h.Expect(most == 0 && !panel.BodyScrolls,
                        $"and a short conversation is on show whole, the conversation {conversation} pixels high, nothing scrolling (the transcript can scroll {most})");
                }

                if (!string.IsNullOrWhiteSpace(folder))
                {
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, $"windows-chat-{name}-{text}.png");
                    ui.Run(() =>
                    {
                        var form = (System.Windows.Forms.Form)System.Windows.Forms.Control.FromHandle(panel.Handle)!;
                        using var picture = new Bitmap(form.Width, form.Height);
                        form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
                        picture.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    });
                }

                // From the top, where a student reading who can see what they write has it: a draw after the first brings a message into view too.
                ui.Run(() => BodyOf(panel).AutoScrollPosition = new Point(0, 0));
                panel.Present(more, null, away: false);
                (bool shown, string where) = NewestOnShow(ui, panel);
                h.Expect(shown, $"a message that arrives is on show without the student scrolling, on {display} at {text}% text ({where})");

                if (panel.BodyScrolls)
                {
                    // The student scrolls back up to read who can see what they write; the same conversation drawn again, as when the
                    // server acknowledges a line of theirs, leaves them there.
                    ui.Run(() => BodyOf(panel).AutoScrollPosition = new Point(0, 0));
                    panel.Present(more, null, away: false);
                    int at = ui.Run(() => BodyOf(panel).AutoScrollPosition.Y);
                    h.Expect(at == 0, $"and a redraw with nothing new in it leaves a student reading the top where they are ({at})");
                }

                foreach ((string what, string notice) in new[] { ("the away notice", StudentChatCopy.AwayNotice("Riverside Primary")), ("the offline notice", StudentChatCopy.Offline) })
                {
                    panel.Present(more, notice, away: false);
                    Rectangle noticed = Bounds(panel);
                    h.Expect(area.Contains(noticed), $"and with {what} under the conversation the window stays inside the working area ({noticed})");
                }

                ChatEntry[] later = [.. more, new("m3", ChatAuthor.Teacher, "Ms Dube", "Five minutes left.", false, true)];
                ui.Run(() => BodyOf(panel).AutoScrollPosition = new Point(0, 0));
                panel.Present(later, StudentChatCopy.Offline, away: false);
                (bool seen, string there) = NewestOnShow(ui, panel);
                h.Expect(seen, $"and a message that arrives while a notice shows is on show too ({there})");
            }
        }

        foreach ((string what, string notice) in new[] { ("the away notice", StudentChatCopy.AwayNotice("Riverside Primary")), ("the offline notice", StudentChatCopy.Offline) })
        {
            using var panel = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100), () => laptop);
            panel.Present(entries, null, away: false);
            Rectangle before = Bounds(panel);
            panel.Present(entries, notice, away: false);
            Rectangle after = Bounds(panel);
            h.Expect(after.Height > before.Height && laptop.Contains(after), $"{what} makes the window taller on a laptop's least ({before.Height} to {after.Height}) and it moves up rather than past the screen's foot ({after} in {laptop})");
        }

        using (var moved = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 100), () => laptop))
        {
            moved.Present(entries, null, away: false);
            var place = new Point(40, 4);
            ui.Run(() => System.Windows.Forms.Control.FromHandle(moved.Handle)!.Location = place);
            moved.Present(entries, StudentChatCopy.Offline, away: false);
            Rectangle after = Bounds(moved);
            h.Expect(after.Location == place, $"and one the student has put where it still fits is not moved ({after.Location})");

            var low = new Point(40, laptop.Bottom - (60 * dpi / 96));
            ui.Run(() => System.Windows.Forms.Control.FromHandle(moved.Handle)!.Location = low);
            moved.Present(entries, StudentChatCopy.Offline, away: false);
            Rectangle left = Bounds(moved);
            h.Expect(left.Location == low, $"and one they have dragged partly off the screen is left there while it has not grown ({left.Location})");
        }

        h.Section("a message that arrives is brought into view past the fifty lines kept and in the next room, and nothing else moves the student (W63-S1-AC8)");

        static ChatEntry Asked(int number) => new($"f{number}", ChatAuthor.Teacher, "Ms Dube", $"Question {number}.", false, true);
        string lengthy = string.Join(' ', Enumerable.Repeat("Read all of this before you start.", 12));
        ChatEntry Long(string id) => new(id, ChatAuthor.Teacher, "Ms Dube", lengthy, false, true);
        void ScrollTo(WindowsChatPanel panel, int to) =>
            ui.Run(() => ConversationIn(System.Windows.Forms.Control.FromHandle(panel.Handle)!)!.AutoScrollPosition = new Point(0, to));

        using (var full = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 225), () => laptop))
        {
            // The controller keeps fifty lines: from then on a new message takes the oldest's place and the number of lines stands still.
            ChatEntry[] kept = [.. Enumerable.Range(1, ChatController.MaximumEntries).Select(Asked)];
            ChatEntry[] rolled = [.. kept.Skip(1), Asked(ChatController.MaximumEntries + 1)];
            full.Present(kept, null, away: false);
            h.Expect(full.BodyScrolls, "at this size the panel's body scrolls, so what arrives is not on show by itself");
            ui.Run(() => BodyOf(full).AutoScrollPosition = new Point(0, 0));
            full.Present(rolled, null, away: false);
            (bool shown, string where) = NewestOnShow(ui, full);
            h.Expect(shown, $"past the {ChatController.MaximumEntries} lines kept, a message that arrives is still on show ({where})");

            ChatEntry[] typed = [.. rolled.Skip(1), new("reference-1", ChatAuthor.Student, null, "Done.", false, false)];
            full.ScrollToTop();
            ui.Run(() => BodyOf(full).AutoScrollPosition = new Point(0, 0));
            full.Present(typed, null, away: false);
            (bool own, string ownWhere) = NewestOnShow(ui, full);
            h.Expect(own, $"and a student who was reading back sees the line they send, past the lines kept too ({ownWhere})");

            ChatEntry[] acknowledged = [.. rolled.Skip(1), new("server-1", ChatAuthor.Student, null, "Done.", false, true)];
            full.ScrollToTop();
            ui.Run(() => BodyOf(full).AutoScrollPosition = new Point(0, 0));
            full.Present(acknowledged, null, away: false);
            (int scrolled, int body) = (full.ScrollPosition().Scrolled, ui.Run(() => BodyOf(full).AutoScrollPosition.Y));
            h.Expect(scrolled == 0 && body == 0, $"and the server's acknowledgement, which gives that line another id, moves neither the conversation ({scrolled}) nor the panel ({body})");
        }

        using (var next = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 225), () => laptop))
        {
            // Left reading back a little, short of the end, when the release takes the conversation away.
            next.Present([.. Enumerable.Range(1, 10).Select(Asked)], null, away: false);
            ScrollTo(next, next.ScrollPosition().Most - (120 * dpi / 96));
            next.Hide();
            next.Present([Long("long-0")], null, away: false);
            (bool begins, string at) = FirstLineOnShow(ui, next);
            h.Expect(begins, $"and a long first message in the next room is shown from its first line, wherever the student had read to in the last ({at})");
        }

        using (var tall = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 225), () => laptop))
        {
            tall.Present([Asked(1)], null, away: false);
            ChatEntry[] withLong = [Asked(1), Long("long-1")];
            tall.Present(withLong, null, away: false);
            (bool begins, string at) = FirstLineOnShow(ui, tall);
            h.Expect(begins, $"a message taller than the conversation is shown from its first line ({at})");
            ChatEntry[] then = [.. withLong, Asked(2)];
            tall.Present(then, null, away: false);
            (bool shown, string where) = NewestOnShow(ui, tall);
            h.Expect(shown, $"and the one after it is on show too, while the student has not scrolled ({where})");

            ChatEntry[] again = [.. then, Long("long-2")];
            tall.Present(again, null, away: false);
            int within = tall.ScrollPosition().Scrolled + (40 * dpi / 96);
            ScrollTo(tall, within);
            tall.Present([.. again, Asked(3)], null, away: false);
            int stayed = tall.ScrollPosition().Scrolled;
            h.Expect(stayed == within, $"and a student who has scrolled down into a long message is left reading it ({stayed}, where they were {within})");
        }

        using (var own = new WindowsChatPanel(ui, _ => true, () => school, () => Typefaces.ForProcess(_ => { }), new IndicatorSettings(() => false, () => 225), () => laptop))
        {
            own.Present([new("reference-2", ChatAuthor.Student, null, lengthy, false, false)], null, away: false);
            int within = own.ScrollPosition().Scrolled + (40 * dpi / 96);
            ScrollTo(own, within);
            own.Present([new("server-2", ChatAuthor.Student, null, lengthy, false, true)], null, away: false);
            int stayed = own.ScrollPosition().Scrolled;
            h.Expect(stayed == within, $"and the acknowledgement of a long line that is the whole conversation moves nothing ({stayed}, where they were {within})");
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");

        System.Windows.Forms.ScrollableControl BodyOf(WindowsChatPanel panel)
        {
            var form = System.Windows.Forms.Control.FromHandle(panel.Handle)!;
            return (System.Windows.Forms.ScrollableControl)ConversationIn(form)!.Parent!.Parent!;
        }
    }

    private static System.Windows.Forms.ScrollableControl? ConversationIn(System.Windows.Forms.Control parent)
    {
        foreach (System.Windows.Forms.Control child in parent.Controls)
        {
            if (child.AccessibleName == StudentChatCopy.Conversation && child is System.Windows.Forms.ScrollableControl conversation)
            {
                return conversation;
            }

            if (ConversationIn(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Whether the newest message is on show: inside both the conversation's own view and the panel's body, which scrolls at large text.
    private static (bool Shown, string Where) NewestOnShow(InterfaceThread ui, WindowsChatPanel panel)
    {
        (Rectangle at, Rectangle view) = NewestRow(ui, panel);
        return (at.Top >= view.Top && at.Bottom <= view.Bottom, $"it is from {at.Top} to {at.Bottom}, what shows from {view.Top} to {view.Bottom}");
    }

    // For a message taller than what shows: whether it begins on show, its first line inside both.
    private static (bool Shown, string Where) FirstLineOnShow(InterfaceThread ui, WindowsChatPanel panel)
    {
        (Rectangle at, Rectangle view) = NewestRow(ui, panel);
        return (at.Top >= view.Top && view.Bottom - at.Top >= 24, $"it is from {at.Top} to {at.Bottom}, what shows from {view.Top} to {view.Bottom}");
    }

    // The newest message's row and what of the screen shows of the conversation, both in screen units.
    private static (Rectangle Row, Rectangle View) NewestRow(InterfaceThread ui, WindowsChatPanel panel) => ui.Run(() =>
    {
        var form = System.Windows.Forms.Control.FromHandle(panel.Handle)!;
        System.Windows.Forms.ScrollableControl conversation = ConversationIn(form)!;
        var body = (System.Windows.Forms.ScrollableControl)conversation.Parent!.Parent!;
        System.Windows.Forms.Control row = conversation.Controls[conversation.Controls.Count - 1];
        Rectangle at = conversation.RectangleToScreen(row.Bounds);
        Rectangle view = Rectangle.Intersect(conversation.RectangleToScreen(conversation.ClientRectangle), body.RectangleToScreen(body.ClientRectangle));
        return (at, view);
    });

    private static void Panel(Harness h)
    {
        h.Section("the real chat panel on this computer's screen (W35-S9-AC1, AC2, W35-S6-AC5)");

        var opened = new List<Uri>();
        using var ui = new InterfaceThread();
        using var panel = new WindowsChatPanel(ui, address =>
        {
            opened.Add(address);
            return true;
        });
        var chat = new ChatController(panel) { SchoolName = () => "Ridge High" };
        var confirmed = new List<string>();
        chat.Confirm = ids => confirmed.AddRange(ids);
        IntPtr before = NativeMethods.GetForegroundWindow();
        chat.Received("m1", "Ms Dube", "Read " + Web + "example.org/maths then javascript:alert(1)", toWholeRoom: false);
        h.Expect(panel.IsShowing && confirmed.SequenceEqual(["m1"]), "a message draws the panel, and only then is it acknowledged");
        h.Expect(NativeMethods.GetForegroundWindow() != panel.Handle || before == panel.Handle, "it does not take the keyboard from whatever the student is typing in");
        string[] lines = panel.Transcript();
        h.Expect(lines.Contains("Ms Dube") && lines.Any(l => l.StartsWith("Read " + Web + "example.org/maths", StringComparison.Ordinal)), "the teacher is named above the message");
        h.Expect(panel.LinkNames().SequenceEqual(["Open example.org"]), "the one http or https link is offered, named for its site; the javascript one is plain text");
        h.Expect(opened.Count == 0, "and nothing has opened on its own");
        panel.ClickLink(0);
        h.Expect(opened.SingleOrDefault()?.AbsoluteUri == Web + "example.org/maths", "the student's click opens it");
        chat.Received("idn", "Ms Dube", Web + "\u0430pple.example/x", toWholeRoom: false);
        h.Expect(panel.LinkNames()[^1].StartsWith("Open xn--", StringComparison.Ordinal), "a link to a name in another script is named in the letters it really has, so a look-alike cannot pass for a known site");

        bool online = true;
        var sent = new List<string>();
        chat.Send = (_, body) =>
        {
            sent.Add(body);
            return online;
        };
        panel.TypeAndSend("On it");
        h.Expect(sent.SequenceEqual(["On it"]) && panel.Transcript().Contains("You (sending)"), "the student's reply is sent, and drawn as 'You (sending)' until the server has it");
        chat.DeclareAway = _ => true;
        panel.PressAway();
        h.Expect(panel.AwayButtonText() == StudentChatCopy.BackButton && panel.Notice().Contains("still recording", StringComparison.Ordinal), "stepping away: the button says 'I'm back' and the words say the screen is still recorded");

        (string Name, Size Size, bool Focusable)[] controls = panel.Controls();
        int dpi = NativeMethods.GetDpiForWindow(panel.Handle);
        h.Expect(controls.Length == 5 && controls.All(c => !string.IsNullOrWhiteSpace(c.Name) && c.Size.Height * 96 / Math.Max(96, dpi) >= 24), "every control is named for Narrator and at least 24 logical pixels high (WCAG 2.2's smallest target)");
        h.Expect(controls.Any(c => c.Name == StudentChatCopy.ReplyLabel) && controls.Any(c => c.Name == StudentChatCopy.CloseButton), "the reply field is named by its purpose, not only by its placeholder, and Close says what it closes");

        panel.PressClose();
        h.Expect(!panel.IsShowing, "the student closes it");
        chat.Received("m2", "Ms Dube", "Still there?", toWholeRoom: false);
        h.Expect(!panel.IsShowing && chat.UnreadCount == 1 && !confirmed.Contains("m2"), "a message then waits, unacknowledged and counted, the panel left closed");
        h.Expect(chat.Reopen() && panel.IsShowing && confirmed.Contains("m2"), "opened from the icon, it is drawn and acknowledged");
        h.Expect(chat.Clear() is null && !panel.IsShowing, "a release takes it away");
        panel.PressClose();
        chat.Clear();
        chat.Received("next-room", "Mr Naidoo", "Welcome", toWholeRoom: false);
        h.Expect(panel.IsShowing && confirmed.Contains("next-room"), "and a close in one room does not carry into the next: its first message opens the panel");
        h.Expect(chat.Clear() is null && !panel.IsShowing, "taken away again");
        h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("the conversation on a real connection to a relay inside the test (W35-S9-AC1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Admit() : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var surface = new RecordingChat();
        var chat = new ChatController(surface);
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, chat);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);

        h.Expect(Until(relay, "admitAck") is not null, "admitted over the wire");
        relay.Send(ChatMessage(Guid.NewGuid(), "x1", "for another room"));
        relay.Send(ChatMessage(_membership, "c1", "Open page 4"));
        string? delivered = Until(relay, "chatDelivered");
        h.Expect(delivered is not null && Ids(delivered).SequenceEqual(["c1"]) && surface.Last?.Single().Body == "Open page 4", "the teacher's message is drawn and acknowledged as delivered; one for another room is neither");

        chat.StudentTyped("On page 4");
        string? reply = Until(relay, "studentMessage");
        h.Expect(reply is not null && Field(reply, "body") == "On page 4" && Field(reply, "membershipId") == _membership.ToString("D"), "the student's reply reaches the relay for the membership");
        relay.Send($$"""{"type":"studentMessageAck","clientRef":"{{Field(reply, "clientRef")}}","messageId":"s1","sentAt":"2026-12-03T05:00:01.000Z"}""");
        h.Expect(Eventually.Reaches(() => surface.Last is { Count: > 0 } drawn && drawn[^1] is { Confirmed: true, Id: "s1" } ? 1 : 0, 1), "and when the server acknowledges it, it stops saying 'sending'");
        surface.RaiseAway(true);
        string? away = Until(relay, "awayStatus");
        h.Expect(away is not null && away.Contains("\"away\":true", StringComparison.Ordinal) && chat.Away, "stepping away reaches the relay, and only then is the student marked away");
        surface.RaiseFinish();
        h.Expect(Until(relay, "releaseRequest") is not null && surface.LastNotice == StudentChatCopy.FinishSent, "'I've finished' reaches the relay as a request");

        relay.Send($$"""{"type":"release","membershipId":"{{_membership:D}}","releasedAt":"2026-12-03T05:10:00.000Z","reason":"proctor","effects":["INDICATOR_CLEAR"]}""");
        string? released = Until(relay, "releaseAck");
        h.Expect(released is not null && released.Contains("\"applied\":[\"INDICATOR_CLEAR\"]", StringComparison.Ordinal) && !surface.IsShowing && chat.UnreadCount == 0, "a release over the wire clears the conversation with the indicator, and is acknowledged");
        h.Expect(!chat.DeclareAway!(true), "and with no membership, nothing of the student's can be sent");

        // The release closed the conversation (W35-S18-AC6's review, R7-3): the next room's admission opens it again, which the session does.
        Guid next = Guid.NewGuid();
        relay.Send(Admit().Replace(_membership.ToString("D"), next.ToString("D"), StringComparison.Ordinal));
        h.Expect(Until(relay, "admitAck") is not null && chat.Reopen() && surface.IsShowing && surface.Last is { Count: 0 } && !chat.Away, "the next room's admission opens its conversation again: the student can open it from the icon, empty, with nothing of the last room in it");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(10)), "and the connection ends when the agent stops");
    }

    private static string Admit() =>
        $$"""{"type":"admit","membershipId":"{{_membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"ASSESSMENT","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW"]}""";

    private static string ChatMessage(Guid membership, string id, string body, string scope = "DIRECT") =>
        $$"""{"type":"chatMessage","tenantId":"{{_tenant:D}}","deviceId":"00000000-0000-0000-0000-000000000000","membershipId":"{{membership:D}}","protocolVersion":"{{Toesig.Agent.Core.ProtocolVersion.Current}}","messageId":"{{id}}","scope":"{{scope}}","fromName":"Ms Dube","body":"{{body}}","sentAt":"2026-12-03T05:00:00.000Z"}""";

    // @ac(W35-S22-AC10) A message to the whole room, from the wire to the real panel (W6-S3-AC2): the relay's ROOM scope becomes the line
    // that says the teacher wrote to everyone in the room, and a direct message never says so.
    private static void RoomWide(Harness h, string folder)
    {
        h.Section("a message to the whole room is marked as one from the wire to the real panel, and a direct one is not (W35-S22-AC10, as W6-S3-AC2; development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "room-wide", "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => Kind(text) == "hello" ? Admit() : null);
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        using var ui = new InterfaceThread();
        using var panel = new WindowsChatPanel(ui, _ => true);
        var chat = new ChatController(panel) { SchoolName = () => "Ridge High" };
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, new ShownIndicator(), sink => new CaptureService(new NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System), _ => { }, null, chat);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        try
        {
            h.Expect(Until(relay, "admitAck") is not null, "admitted over the wire");
            relay.Send(ChatMessage(_membership, "r1", "Pens down in five minutes", "ROOM"));
            h.Expect(Until(relay, "chatDelivered") is { } first && Ids(first).SequenceEqual(["r1"]), "the message to the room is drawn and acknowledged");
            relay.Send(ChatMessage(_membership, "d1", "Well done on question three"));
            h.Expect(Until(relay, "chatDelivered") is { } second && Ids(second).SequenceEqual(["d1"]), "and so is the direct one after it");
            string[] lines = panel.Transcript();
            string prefix = StudentChatCopy.RoomPrefix("Ms Dube");
            int room = Array.FindIndex(lines, line => line.Contains("Pens down in five minutes", StringComparison.Ordinal));
            int direct = Array.FindIndex(lines, line => line.Contains("Well done on question three", StringComparison.Ordinal));
            h.Expect(room >= 0 && lines.Take(room + 1).Skip(Math.Max(0, room - 1)).Any(line => line.Contains(prefix, StringComparison.Ordinal)), $"the real panel says the teacher wrote it to everyone in the room ({string.Join(" / ", lines)})");
            h.Expect(direct > room && lines.Count(line => line.Contains(prefix, StringComparison.Ordinal)) == 1, "and the direct message is not marked as one to the room");
            h.Expect(ui.Faults == 0, "nothing on the interface thread failed");
        }
        finally
        {
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }
    }

    private static string? Until(TestRelay relay, string kind)
    {
        for (int i = 0; i < 12; i++)
        {
            string? text = relay.Next();
            if (text is null || Kind(text) == kind)
            {
                return text;
            }
        }

        return null;
    }

    private static string? Kind(string? text) => Field(text, "type");

    private static string? Field(string? text, string name)
    {
        if (text is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string[] Ids(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return [.. document.RootElement.GetProperty("messageIds").EnumerateArray().Select(e => e.GetString()!)];
    }

    private sealed class NoSource : ICaptureSource
    {
        public ICaptureSurface Capture(int displayIndex, CaptureScope scope, int maximumWidth) => throw new InvalidOperationException("nothing is captured in the chat test");

        public void Discard()
        {
        }
    }
#endif

    internal sealed class RecordingChat : IChatSurface
    {
        public event Action<string>? Sent;

        public event Action<bool>? AwayPressed;

        public event Action? FinishPressed;

        public event Action? Closed;

        public bool Fail { get; set; }

        public bool FailHide { get; set; }

        public int Draws { get; private set; }

        public int Hidden { get; private set; }

        public IReadOnlyList<ChatEntry>? Last { get; private set; }

        public string? LastNotice { get; private set; }

        public bool LastAway { get; private set; }

        public bool IsShowing { get; private set; }

        public bool ClosedRaced { get; set; }

        public Action? DuringPresent { get; set; }

        public bool Present(IReadOnlyList<ChatEntry> entries, string? notice, bool away, bool reopening = false)
        {
            if (Fail)
            {
                throw new ChatSurfaceException("the test's panel will not draw");
            }

            if (ClosedRaced && !reopening)
            {
                return false;
            }

            DuringPresent?.Invoke();
            Draws++;
            (Last, LastNotice, LastAway, IsShowing) = (entries, notice, away, true);
            return true;
        }

        public void Hide()
        {
            if (FailHide)
            {
                throw new ChatSurfaceException("the test's panel will not go");
            }

            Hidden++;
            IsShowing = false;
        }

        public void RaiseClosed()
        {
            IsShowing = false;
            Closed?.Invoke();
        }

        public void RaiseAway(bool away) => AwayPressed?.Invoke(away);

        public void RaiseFinish() => FinishPressed?.Invoke();

        public void RaiseSent(string text) => Sent?.Invoke(text);
    }

    private sealed class ShownIndicator : IIndicatorSurface
    {
        public bool Refuse { get; set; }

        public bool IsShowing { get; private set; }

        public void Show(IndicatorContent content) => IsShowing = !Refuse ? true : throw new IndicatorException("refused by the test");

        public void Clear() => IsShowing = false;
    }

    private sealed class StillCapture : ICaptureControl
    {
        public bool IsCapturing => false;

        public bool StartCapture(HeldMembership held, CaptureScope scope) => false;

        public void StopCapture()
        {
        }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern int GetDpiForWindow(IntPtr window);
    }
}
