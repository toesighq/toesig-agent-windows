using System.Buffers.Text;
using System.Diagnostics;
using System.Drawing;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S8-AC1) @ac(W35-S8-AC2) @ac(W35-S8-AC3) @ac(W35-S8-AC4) @ac(W35-S3-AC4) Setup (ADR-0012, ADR-0022, ADR-0072, as the macOS agent's SetupFlow):
/// the code, the disclosure straight after it, the browsers, the indicator, and the startup entry written last, only once the credential is
/// read again and the server says again the disclosure is accepted; reopened, it asks the credential and the server where it is, storing
/// nothing; the disclosure is the server's current one, accepted only once read to its end, with the version shown; Tor Browser named as a
/// browser Toesig cannot see. The startup entry is written to a test's own key, never the user's Run key; the calls go to a server inside
/// the test (development build).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SetupTests
{
    private static readonly Disclosure _notice = new(7, "Toesig captures this computer's screen only during a supervised school session.", false);

    // The parts of setup's window set in each of the website's two faces (design-system.md section 3).
    private static readonly string[] _sansParts = ["title", "lede", "field", "hint", "notice", "document", "refusal"];
    private static readonly string[] _monoParts = ["eyebrow", "field label", "action", "cells", "wordmark"];

    // The display scales and Windows' text sizes the layout is held to: 100%, 125%, 150% and 200%; and Windows' own steps to its largest.
    private static readonly int[] _scales = [96, 120, 144, 192];

    // The displays the window is laid out on, as working areas in the display's own pixels at 96 dots per inch, scaled with it: a display
    // with room to spare (1,920 by 1,080 at 100%, or 3,840 by 2,160 at 200%, less Windows 11's taskbar), and the least a family's laptop
    // offers (1,366 by 768 at 125%, or 1,920 by 1,080 at 175%, less the taskbar). Given rather than read from the computer the tests run on,
    // whose display decides nothing: CI's is 1,024 by 768, which no display at 150% or 200% has.
    private static readonly (string Name, Size Area)[] _displays = [("a display with room", new Size(1920, 1032)), ("a laptop's least", new Size(1093, 566))];
    private static readonly int[] _textSizes = [100, 150, 175, 200, 225];

    public static void Run(Harness h)
    {
        Flow(h);
        Resume(h);
        Copy(h);
        BrowserWords(h);
        BrowsersFound(h);
        BrowsersReached(h);
        TheMacsWords(h);
        PreviewMissing(h);
        ClosingWhileAsked(h);
        Launching(h);
        Startup(h);
        Window(h);
        Look(h);
        Layout(h);
        Waiting(h);
        Gate(h);
        Focus(h);
        Keys(h);
        NoticeText(h);
        Returning(h);
        Rescaled(h);
        Paths(h);
        Unmoved(h);
        Scrolling(h);
        Segments(h);
        Rings(h);
        Arguments(h);
        Steps(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Server(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Flow(Harness h)
    {
        h.Section("the code, the disclosure, the browsers, the indicator, and the startup entry last (W35-S8-AC1, AC3)");

        var steps = new MadeUpSteps();
        var flow = new SetupFlow(steps);
        h.Expect(flow.Step == SetupStep.Welcome, "setup opens at the welcome");
        h.Expect(flow.Begin() && flow.Step == SetupStep.Code, "then the code");
        steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.NotAccepted);
        string? refused = flow.SubmitCodeAsync("ABCD-EFGH").GetAwaiter().GetResult();
        h.Expect(refused is not null && refused.Contains("not accepted", StringComparison.Ordinal) && flow.Step == SetupStep.Code && steps.BrandingAsks == 0, "a code not accepted is said, and setup stays at the code, the school's branding not asked for with no credential to ask with");
        steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.Enrolled);
        steps.Kept = true;
        h.Expect(flow.SubmitCodeAsync("ABCD-EFGH").GetAwaiter().GetResult() is null && flow.Step == SetupStep.Disclosure && flow.Shown == _notice, "an accepted code goes straight to the disclosure, the server's own, read now");
        h.Expect(steps.BrandingAsks == 1, "and the school's branding is asked for once the code is redeemed, before the notice is drawn, so the window wears the school's colours from there (ADR-0086 decision 6, as the Mac's SetupRunner)");

        h.Expect(flow.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: null).GetAwaiter().GetResult() == SetupCopy.ScrollToEnd && steps.Accepted.Count == 0, "accepting before the notice is read to its end is refused, and nothing is sent");
        h.Expect(flow.AcceptAsync(" ", "Mother", readToEnd: 7).GetAwaiter().GetResult() == SetupCopy.NameAndRelationship && steps.Accepted.Count == 0, "and so is accepting with no name");
        steps.AcceptAnswer = DeviceAnswer.Stale;
        steps.Notice = _notice with { Version = 8, Text = "The notice, revised." };
        h.Expect(flow.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7).GetAwaiter().GetResult() == SetupCopy.DisclosureChanged && flow.Shown?.Version == 8 && flow.Step == SetupStep.Disclosure, "a notice changed since it was shown is fetched again and must be read again");
        steps.AcceptAnswer = DeviceAnswer.Ok;
        h.Expect(flow.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7).GetAwaiter().GetResult() == SetupCopy.ScrollToEnd && steps.Accepted.Count == 1, "having read the old one to its end does not count for the new one");
        h.Expect(flow.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 8).GetAwaiter().GetResult() is null && flow.Step == SetupStep.Browsers, "accepted, setup goes to the browsers");
        h.Expect(steps.Accepted[^1] == ("Thandi Mokoena", "Mother", 8), "the acceptance carries the version that was shown, never a constant");
        h.Expect(steps.StartupWrites == 0, "and nothing has set the agent to start yet");

        flow.AddToBrowsers();
        h.Expect(flow.Browsers.Any(b => b.Name == "Firefox" && b.Supported) && flow.Browsers.Any(b => b.Name == "Tor Browser" && !b.Supported), "the browsers step says which browsers it covers: Firefox one it can be added to, Tor Browser never");
        flow.BrowsersDone();
        h.Expect(flow.Step == SetupStep.Indicator, "and never blocks: a browser not covered is a gap the teacher is told of");
        h.Expect(flow.ConfirmIndicatorAsync(seen: false).GetAwaiter().GetResult() == SetupCopy.SeeTheIndicator && steps.StartupWrites == 0, "the indicator must be seen before setup finishes");

        steps.Notice = steps.Notice with { Accepted = false };
        h.Expect(flow.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.ConsentNotOnRecord && flow.Step == SetupStep.Disclosure && steps.StartupWrites == 0, "if the server no longer has consent recorded, setup says so honestly, goes back to the notice and writes nothing");
        steps.Notice = steps.Notice with { Accepted = true };
        _ = flow.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 8).GetAwaiter().GetResult();
        flow.BrowsersDone();
        steps.Kept = false;
        h.Expect(flow.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.StartAgain && flow.Step == SetupStep.Welcome && steps.StartupWrites == 0, "and if the credential is no longer kept, back to the start, nothing written");

        var done = new MadeUpSteps { Kept = true, Notice = _notice with { Accepted = true } };
        var finishing = new SetupFlow(done);
        _ = finishing.ResumeAsync().GetAwaiter().GetResult();
        finishing.BrowsersDone();
        done.StartupFails = true;
        h.Expect(finishing.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.StartupNotWritten && finishing.Step == SetupStep.Indicator, "a startup entry that cannot be written is said, and setup stays at the indicator");
        done.StartupFails = false;
        int readsBefore = done.DisclosureReads;
        int keptBefore = done.CredentialReads;
        h.Expect(finishing.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() is null && finishing.Step == SetupStep.Done && done.StartupWrites == 1, "seen, with the credential kept and the notice accepted, the startup entry is written and setup is done");
        h.Expect(done.DisclosureReads == readsBefore + 1 && done.CredentialReads == keptBefore + 1, "having asked the credential and the server again, just before");
        h.Expect(finishing.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7).GetAwaiter().GetResult() is null && done.Accepted.Count == 0, "a second press of accept once past the notice sends nothing and says nothing went wrong");

        var revoked = new MadeUpSteps { Kept = true, Notice = _notice with { Accepted = true } };
        var late = new SetupFlow(revoked);
        _ = late.ResumeAsync().GetAwaiter().GetResult();
        late.BrowsersDone();
        revoked.Notice = null;
        revoked.NoticeAnswer = DeviceAnswer.Unknown;
        h.Expect(late.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.ForAnswer(DeviceAnswer.Unknown) && late.Step == SetupStep.Welcome && revoked.StartupWrites == 0, "a computer the server no longer knows, found at the very end, takes setup back to the start to enter a code, not told to with no code to enter");
        var withdrawn = new MadeUpSteps { Kept = true, AcceptAnswer = DeviceAnswer.Withdrawn };
        var again = new SetupFlow(withdrawn);
        _ = again.ResumeAsync().GetAwaiter().GetResult();
        h.Expect(again.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7).GetAwaiter().GetResult() is { } gone && gone.Contains("withdrawn", StringComparison.Ordinal) && gone.Contains("new code", StringComparison.Ordinal) && again.Step == SetupStep.Welcome, "a consent withdrawn says a new code is needed, and goes back to the start");
        var slow = new MadeUpSteps { Kept = true, Hold = new TaskCompletionSource<DeviceAnswer>() };
        var pressed = new SetupFlow(slow);
        _ = pressed.ResumeAsync().GetAwaiter().GetResult();
        Task<string?> first = pressed.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7);
        Task<string?> repeat = pressed.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7);
        bool answeredAtOnce = repeat.Wait(TimeSpan.FromSeconds(2));
        slow.Hold.SetResult(DeviceAnswer.Ok);
        h.Expect(answeredAtOnce && repeat.Result == SetupCopy.Waiting && first.GetAwaiter().GetResult() is null && slow.Accepted.Count == 1, "a second press while the first acceptance is with the server sends nothing: one consent is recorded");
        var early = new SetupFlow(new MadeUpSteps());
        h.Expect(early.AcceptAsync("Thandi Mokoena", "Mother", readToEnd: 7).GetAwaiter().GetResult() == SetupCopy.NoticeNotShown, "an acceptance with no notice shown is never taken for one");
    }

    private static void Resume(Harness h)
    {
        h.Section("reopened, setup asks the credential and the server where it is, storing nothing (W35-S8-AC2)");

        var stuck = new SetupFlow(new MadeUpSteps { Kept = true, Status = DeviceAnswer.Unreachable });
        _ = stuck.ResumeAsync().GetAwaiter().GetResult();
        h.Expect(!stuck.Begin() && stuck.Step == SetupStep.Welcome, "a computer already enrolled, its server not reached, is never asked for a code: a code would be spent or refused");
        var none = new SetupFlow(new MadeUpSteps { Kept = false });
        h.Expect(none.ResumeAsync().GetAwaiter().GetResult() is null && none.Step == SetupStep.Welcome, "no credential: the welcome");
        var unknown = new MadeUpSteps { Kept = true, Status = DeviceAnswer.Unknown };
        var forgotten = new SetupFlow(unknown);
        h.Expect(forgotten.ResumeAsync().GetAwaiter().GetResult() is { } once && once.Contains("does not recognise", StringComparison.Ordinal) && forgotten.Step == SetupStep.Welcome && unknown.Forgotten == 0 && !forgotten.Begin(), "a credential the server says once it does not know is kept, and the parent told to check again: one passing mistake never wipes it");
        h.Expect(forgotten.ResumeAsync().GetAwaiter().GetResult() is not null && unknown.Forgotten == 1 && forgotten.Begin(), "said a second time, on a second ask, it is forgotten, and the welcome goes on to a new code");
        var unreadSteps = new MadeUpSteps { Kept = true, Notice = _notice };
        var unread = new SetupFlow(unreadSteps);
        h.Expect(unread.ResumeAsync().GetAwaiter().GetResult() is null && unread.Step == SetupStep.Disclosure && unread.Shown == _notice && unreadSteps.BrandingAsks == 1, "known, the notice not accepted: the notice, the school's branding asked for, as after a code");
        var refusing = new MadeUpSteps { Kept = true, Notice = _notice, BrandingThrows = true };
        var plainColours = new SetupFlow(refusing);
        h.Expect(plainColours.ResumeAsync().GetAwaiter().GetResult() is null && plainColours.Step == SetupStep.Disclosure && refusing.BrandingAsks == 1, "and branding that cannot be fetched costs the parent the school's colours and nothing else: setup goes on as though it had been");
        var accepted = new SetupFlow(new MadeUpSteps { Kept = true, Notice = _notice with { Accepted = true } });
        h.Expect(accepted.ResumeAsync().GetAwaiter().GetResult() is null && accepted.Step == SetupStep.Browsers, "known and accepted: the browsers, never past them, so the browsers and the indicator are always seen again");
        var reads = new MadeUpSteps { Kept = true, Notice = _notice with { Accepted = true } };
        var offline = new SetupFlow(reads);
        _ = offline.ResumeAsync().GetAwaiter().GetResult();
        reads.Status = DeviceAnswer.Unreachable;
        h.Expect(offline.ResumeAsync().GetAwaiter().GetResult() is { } why && why.Contains("could not reach", StringComparison.Ordinal) && offline.Step == SetupStep.Browsers, "the server not reached: said, and nothing decided from half the reads, setup left where it was");
        reads.Status = DeviceAnswer.Ok;
        reads.Notice = null;
        reads.NoticeAnswer = DeviceAnswer.SchoolNotReady;
        h.Expect(offline.ResumeAsync().GetAwaiter().GetResult() is { } wait && wait.Contains("has not finished", StringComparison.Ordinal) && offline.Step == SetupStep.Browsers, "a school whose half of the notice is missing: said, and setup left where it was");
    }

    private static void Copy(Harness h)
    {
        h.Section("what setup says: the browser Toesig never works in named plainly, and every refusal its own sentence (W35-S8-AC4, W35-S3-AC4)");

        h.Expect(SetupCopy.TorBrowser.Contains("Toesig does not work in Tor Browser", StringComparison.Ordinal) && SetupCopy.TorBrowser.Contains("cannot see its tabs", StringComparison.Ordinal) && SetupCopy.TorBrowser.Contains("teacher is told", StringComparison.Ordinal), "the browser step says plainly that Toesig cannot see Tor Browser, and that the teacher is told");
        h.Expect(SetupCopy.NotAdded([new("Microsoft Edge", true, true), new("Google Chrome", true, false), new("Tor Browser", false, false)]) is { } missed && missed.Contains("not added to Google Chrome", StringComparison.Ordinal) && !missed.Contains("Tor Browser", StringComparison.Ordinal), "a supported browser not reached is named as such, apart from the one Toesig never works in");
        h.Expect(SetupCopy.NotAdded([new("Microsoft Edge", true, true)]) is null, "and nothing is said when every one was");
        string Refusal(string reason) => SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, reason));
        string hasComputer = Refusal("student_has_computer"), enrolled = Refusal("machine_already_enrolled"), other = Refusal("something_new");
        h.Expect(hasComputer != enrolled && hasComputer != other && enrolled != other && !hasComputer.Contains('_', StringComparison.Ordinal) && !enrolled.Contains('_', StringComparison.Ordinal), "a student who already has a computer and a computer already enrolled each reach the parent as a plain sentence of its own, never the server's code (W35-S3-AC4)");
        string[] refusals = [.. EnrolmentClient.ToldApart.Select(reason => SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, reason)))];
        h.Expect(refusals.Distinct().Count() == EnrolmentClient.ToldApart.Count && !refusals.Contains(SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, "something_new"))), "each refusal the server tells apart reaches the parent as a sentence of its own");
        string[] all = [SetupCopy.WelcomeBody, SetupCopy.DisclosureBody, SetupCopy.BrowsersBody, SetupCopy.CanBeAddedTo, SetupCopy.TorBrowser, SetupCopy.IndicatorBody, SetupCopy.DoneBody, .. refusals, .. Enum.GetValues<DeviceAnswer>().Select(SetupCopy.ForAnswer)];
        h.Expect(!all.Any(text => text.Contains('\u2014', StringComparison.Ordinal) || text.Contains("cannot be evaded", StringComparison.OrdinalIgnoreCase) || text.Contains("tamper", StringComparison.OrdinalIgnoreCase)), "no dash the house style forbids, and no promise that Toesig cannot be evaded");
    }

    // @ac(W50-S9-AC1) The browser step's words now that Toesig can be added to Firefox and the other top browsers (W48, ADR-0108): the Mac's
    // lede; which browsers Toesig can be added to on Windows; those found here that are ready for it; any not reached, in the Mac's words;
    // Tor Browser as one Toesig never works in, as the Mac says it. Never that Firefox cannot take it.
    private static void BrowserWords(Harness h)
    {
        h.Section("the browser step says, in the Mac's words where it has them, which browsers Toesig can be added to on Windows and that it never works in Tor Browser (W50-S9-AC1)");

        h.Equal(SetupCopy.BrowsersTitle, "Add Toesig to the browsers on this computer", "the step's title is the Mac's");
        h.Equal(SetupCopy.BrowsersBody, "Toesig applies the school's website rules inside each browser it is added to, and it cannot see the browsers it is not in. Adding it to every browser your child uses is what makes the rules mean anything.", "its lede is the Mac's, word for word, and names no two browsers as the ones to add it to");
        h.Equal(SetupCopy.CanBeAddedTo, "Toesig can be added to Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc and Firefox.", "it says which browsers Toesig can be added to on Windows, Firefox among them");
        h.Equal(SetupCopy.TorBrowser, "Toesig does not work in Tor Browser, which is built to keep what is done in it private, so the school's website rules do not apply in it and your child's teacher cannot see its tabs. The teacher is told this, so nobody is told this computer is covered when it is not.", "Tor Browser is said as one Toesig never works in, in the Mac's words for why, as the Mac says Safari");
        h.Equal(SetupCopy.NotAdded([new("Firefox", true, false)]), "Toesig was not added to Firefox. Your child's teacher will be told which browsers are covered and which are not, so nobody is told this computer is covered when it is not. You can add it later.", "a browser found and not reached is said in the Mac's words");
        h.Expect(SetupCopy.NotAdded([new("Arc", true, false), new("Firefox", true, false)])?.StartsWith("Toesig was not added to Arc or Firefox. ", StringComparison.Ordinal) == true, "two are named with \"or\" between them");
        h.Expect(SetupCopy.NotAdded([new("Opera", true, false), new("Google Chrome", true, true), new("Arc", true, false), new("Firefox", true, false), new("Tor Browser", false, false)])?.StartsWith("Toesig was not added to Opera, Arc or Firefox. ", StringComparison.Ordinal) == true, "and three with commas and \"or\" before the last, no serial comma, the ones reached and Tor Browser left out");

        h.Equal(SetupCopy.FoundAndReady([new("Google Chrome", true, true)]), "Google Chrome was found on this computer and is ready for Toesig's extension.", "one browser found and ready for Toesig's extension is said so, never that it has the extension");
        h.Equal(SetupCopy.FoundAndReady([new("Google Chrome", true, true), new("Microsoft Edge", true, true), new("Firefox", true, false), new("Opera", true, true), new("Tor Browser", false, false)]), "Google Chrome, Microsoft Edge and Opera were found on this computer and are ready for Toesig's extension.", "and several in one sentence, with no serial comma, those not reached and Tor Browser left out");
        h.Expect(SetupCopy.FoundAndReady([new("Firefox", true, false), new("Tor Browser", false, false)]) is null, "and none ready, nothing is said ready");

        BrowserCoverage[] found = [new("Google Chrome", true, true), new("Microsoft Edge", true, true), new("Firefox", true, false), new("Tor Browser", false, false)];
        IReadOnlyList<string> said = SetupCopy.BrowserParagraphs(found);
        h.Expect(said.SequenceEqual([SetupCopy.CanBeAddedTo + " Google Chrome and Microsoft Edge were found on this computer and are ready for Toesig's extension.", SetupCopy.NotAdded(found)!, SetupCopy.TorBrowser]), "under the lede: which browsers it can be added to with those found here and ready, then any found and not reached, then Tor Browser, as the Mac says Safari last");
        h.Expect(SetupCopy.BrowserParagraphs([new("Firefox", true, false), new("Tor Browser", false, false)]).SequenceEqual([SetupCopy.CanBeAddedTo, SetupCopy.NotAdded([new("Firefox", true, false)])!, SetupCopy.TorBrowser]), "found and none reached: each named as not added, nothing said ready");
        h.Expect(SetupCopy.BrowserParagraphs([new("Tor Browser", false, false)]).SequenceEqual([SetupCopy.CanBeAddedTo + " None of these browsers was found on this computer.", SetupCopy.TorBrowser]), "none found is said so, never left blank; Tor Browser is still said");
        h.Expect(SetupCopy.BrowserParagraphs([]).SequenceEqual([SetupCopy.CanBeAddedTo + " None of these browsers was found on this computer.", SetupCopy.TorBrowser]), "and Tor Browser is said whatever was found, since it is not looked for");

        string[] words = [SetupCopy.BrowsersTitle, SetupCopy.BrowsersBody, .. said, .. SetupCopy.BrowserParagraphs([])];
        h.Expect(!words.Any(text => text.Contains("cannot be added to Firefox", StringComparison.Ordinal) || text.Contains(" yet", StringComparison.Ordinal)), "nothing says Toesig cannot be added to Firefox, or not yet");
        h.Expect(!words.Any(text => text.Contains("Add it to Microsoft Edge and Google Chrome", StringComparison.Ordinal)), "nor names Edge and Chrome as the browsers to add it to");
        string[] overclaims = [.. words.Where(text => Overclaim.Rule.IsMatch(text))];
        h.Expect(overclaims.Length == 0, overclaims.Length == 0 ? "and none of these words claims more than is true" : "overclaims: " + string.Join(" / ", overclaims));
        h.Expect(words.All(text => !text.Contains('\u2014', StringComparison.Ordinal) && !text.Contains('\u2013', StringComparison.Ordinal)) && !words.Any(text => System.Text.RegularExpressions.Regex.IsMatch(text, @", (and|or) [A-Z]")), "and none uses a dash the house style refuses, or a serial comma before the last browser");
    }

    // @ac(W50-S9-AC1) The browsers setup lists as found on the computer: Firefox, Opera, Vivaldi, Arc and Chromium beside Chrome, Edge and
    // Brave, each where its installer puts its program, read from folders of the test's own; another edition, Tor Browser and a profile left
    // behind by a browser since removed are never taken for one of them.
    private static void BrowsersFound(Harness h)
    {
        h.Section("setup finds the browsers Toesig can be added to on this computer, Firefox, Opera, Vivaldi, Arc and Chromium beside Chrome, Edge and Brave (W50-S9-AC1)");

        string root = Path.Combine(Path.GetTempPath(), "toesig-browsers-" + Guid.NewGuid().ToString("N"));
        SetupBrowserFolders Folders(string name) => new(Path.Combine(root, name, "Program Files"), Path.Combine(root, name, "Program Files (x86)"), Path.Combine(root, name, "Local"));
        string Names(SetupBrowserFolders folders) => string.Join(", ", SetupBrowsers.Found(folders).Select(b => b.Name));
        try
        {
            h.Equal(string.Join(", ", SetupBrowsers.Supported.Select(b => b.Name)), "Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc, Firefox", "setup's own list of the browsers Toesig can be added to, in the order the step names them");

            SetupBrowserFolders none = Folders("none");
            h.Equal(Names(none), "", "nothing installed: none found");

            SetupBrowserFolders every = Folders("every");
            Plant(every.ProgramFilesX86, @"Google\Chrome\Application\chrome.exe");
            Plant(every.ProgramFilesX86, @"Microsoft\Edge\Application\msedge.exe");
            Plant(every.ProgramFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe");
            Plant(every.LocalApplicationData, @"Chromium\Application\chrome.exe");
            Plant(every.LocalApplicationData, @"Programs\Opera\launcher.exe");
            Plant(every.LocalApplicationData, @"Vivaldi\Application\vivaldi.exe");
            Directory.CreateDirectory(Path.Combine(every.LocalApplicationData, @"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4"));
            Plant(every.ProgramFiles, @"Mozilla Firefox\firefox.exe");
            h.Equal(Names(every), "Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc, Firefox", "each installed where its installer puts it is found, in the step's order");

            SetupBrowserFolders perUser = Folders("per-user");
            Plant(perUser.LocalApplicationData, @"Google\Chrome\Application\chrome.exe");
            Plant(perUser.LocalApplicationData, @"BraveSoftware\Brave-Browser\Application\brave.exe");
            Plant(perUser.LocalApplicationData, @"Mozilla Firefox\firefox.exe");
            Plant(perUser.ProgramFiles, @"Microsoft\Edge\Application\msedge.exe");
            Plant(perUser.ProgramFiles, @"Vivaldi\Application\vivaldi.exe");
            Plant(perUser.ProgramFiles, @"Opera\launcher.exe");
            h.Equal(Names(perUser), "Google Chrome, Microsoft Edge, Brave, Opera, Vivaldi, Firefox", "those installed for this user alone are found too, as are Edge, Vivaldi and Opera in the 64-bit folder");

            SetupBrowserFolders store = Folders("store");
            Directory.CreateDirectory(Path.Combine(store.LocalApplicationData, @"Packages\Mozilla.Firefox_n80bbvh6b1yt2"));
            h.Equal(Names(store), "Firefox", "Firefox from the Microsoft Store is found by its package's folder");
            SetupBrowserFolders nightly = Folders("nightly");
            Plant(nightly.ProgramFiles, @"Firefox Nightly\firefox.exe");
            Plant(nightly.LocalApplicationData, @"Firefox Developer Edition\firefox.exe");
            h.Equal(Names(nightly), "Firefox", "and Firefox Nightly or Developer Edition, which read Firefox's registration, is found as Firefox, as the Mac counts them");

            SetupBrowserFolders others = Folders("others");
            Plant(others.LocalApplicationData, @"Google\Chrome SxS\Application\chrome.exe");
            Plant(others.ProgramFiles, @"Google\Chrome Beta\Application\chrome.exe");
            Plant(others.ProgramFilesX86, @"Microsoft\Edge Dev\Application\msedge.exe");
            Plant(others.LocalApplicationData, @"BraveSoftware\Brave-Browser-Nightly\Application\brave.exe");
            Plant(others.LocalApplicationData, @"Programs\Opera GX\launcher.exe");
            Plant(others.LocalApplicationData, @"Tor Browser\Browser\firefox.exe");
            Plant(others.LocalApplicationData, @"Mozilla\Firefox\profiles.ini");
            Plant(others.LocalApplicationData, @"Google\Chrome\User Data\Local State");
            h.Equal(Names(others), "", "another edition (Chrome Canary or Beta, Edge Dev, Brave Nightly, Opera GX), Tor Browser and a profile left behind by a browser since removed are none of them");

            // Folders not named in full, as Windows gives an empty one where it has none: never read from wherever setup was started.
            string elsewhere = Path.Combine(root, "elsewhere");
            Plant(elsewhere, @"Program Files\Google\Chrome\Application\chrome.exe");
            Plant(elsewhere, @"Local\Mozilla Firefox\firefox.exe");
            string started = System.Environment.CurrentDirectory;
            try
            {
                System.Environment.CurrentDirectory = elsewhere;
                h.Equal(Names(new SetupBrowserFolders("", "Program Files", "Local")), "", "a folder Windows does not name in full is never looked in, so nothing is found from wherever setup was started");
            }
            finally
            {
                System.Environment.CurrentDirectory = started;
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // @ac(W50-S9-AC1) A browser found is said to be ready for Toesig's extension only where it would find the bridge: the keys it reads under
    // the Windows user's own Software key, in its own order, the first one there deciding, on a registry key of the test's own.
    private static void BrowsersReached(Harness h)
    {
        h.Section("a browser found is ready for Toesig's extension only where it would find the bridge, read as each browser reads its keys (W50-S9-AC1)");

        string subkey = @"Software\ToesigTests\" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-reached-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string manifest = Path.Combine(folder, NativeMessagingRegistration.HostName + ".json");
        File.WriteAllText(manifest, "{}");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(subkey, writable: true);
            string Reached() => string.Join(", ", SetupBrowsers.Supported.Where(b => SetupBrowsers.Reached(root, b)).Select(b => b.Name));
            void Point(string browserKey, string named)
            {
                using RegistryKey host = root.CreateSubKey(browserKey + @"\NativeMessagingHosts\" + NativeMessagingRegistration.HostName, writable: true);
                host.SetValue("", named, RegistryValueKind.String);
            }

            h.Equal(Reached(), "", "nothing registered: no browser is ready");
            Point(@"Software\Google\Chrome", manifest);
            h.Equal(Reached(), "Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc", "Chrome's key reaches every Chromium browser, Edge after its own; Firefox does not read it");
            Point(@"Software\Mozilla", manifest);
            h.Equal(Reached(), "Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc, Firefox", "Mozilla's key reaches Firefox");
            Point(@"Software\Microsoft\Edge", Path.Combine(folder, "gone.json"));
            h.Equal(Reached(), "Google Chrome, Brave, Chromium, Opera, Vivaldi, Arc, Firefox", "Edge reads only the first key it finds: its own, naming a manifest that is not there, leaves it not ready though Chrome's is there");
            root.CreateSubKey(@"Software\Chromium\NativeMessagingHosts\" + NativeMessagingRegistration.HostName).Dispose();
            h.Equal(Reached(), "Google Chrome, Opera, Firefox", "and a Chromium key that names no manifest leaves not ready the browsers that read it before Chrome's (Brave, Chromium, Vivaldi and Arc)");
            // Read from the manifest's own folder, where a path that is not a full one would find it.
            Point(@"Software\Chromium", Path.GetFileName(manifest));
            string started = System.Environment.CurrentDirectory;
            try
            {
                System.Environment.CurrentDirectory = folder;
                h.Equal(Reached(), "Google Chrome, Opera, Firefox", "as does one naming a manifest by a path that is not a full one, wherever setup was started");
            }
            finally
            {
                System.Environment.CurrentDirectory = started;
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subkey, throwOnMissingSubKey: false);
            Directory.Delete(folder, recursive: true);
        }
    }

    // A program (a file) at the path under the folder given, with the folders above it made.
    private static void Plant(string folder, string path)
    {
        string file = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [0x4D, 0x5A]);
    }

    private static void Startup(Harness h)
    {
        h.Section("the startup entry: this user's Run value naming the supervisor, quoted, and removed (ADR-0072 item 2)");

        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string supervisor = Path.Combine(folder, "Toesig.Supervisor.exe");
        File.WriteAllBytes(supervisor, [0x4D, 0x5A]);
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            h.Expect(StartupEntry.Read(root) is null, "none before setup writes it");
            h.Expect(Throws(() => StartupEntry.Write(root, Path.Combine(folder, "missing.exe"))) && Throws(() => StartupEntry.Write(root, "Toesig.Supervisor.exe")), "a supervisor that does not exist, or a path that is not full, is never written");
            h.Expect(!StartupEntry.Writable(@"\\server\share\Toesig.Supervisor.exe") && StartupEntry.Writable(supervisor), "nor one on another computer, by a network path");
            h.Expect(!StartupEntry.Local(@"\\server\share\Toesig.Supervisor.exe") && !StartupEntry.Local("//server/share/Toesig.Supervisor.exe") && StartupEntry.Local(supervisor), "a network path is never taken for this computer's, by either slash");
            StartupEntry.Write(root, supervisor);
            h.Expect(StartupEntry.Read(root) == $"\"{supervisor}\"", "written, it names the supervisor's full path, quoted");
            using (RegistryKey? run = root.OpenSubKey(StartupEntry.RunKey))
            {
                h.Expect(run?.GetValueKind(StartupEntry.ValueName) == RegistryValueKind.String && run.GetValueNames().SequenceEqual([StartupEntry.ValueName]), "as a plain string under its own name, and nothing else");
            }

            StartupEntry.Remove(root);
            h.Expect(StartupEntry.Read(root) is null, "and removed again");
            StartupEntry.Remove(root);
            h.Expect(StartupEntry.Read(root) is null, "removing it twice is no error");

            // @ac(W35-S22-AC1) ADR-0022's self-disable on a consent withdrawal: only this copy's entry, so a copy run from anywhere else
            // never switches off another.
            h.Expect(StartupEntry.Disable(root, supervisor) == SelfDisable.NoneOfThisCopys, "a withdrawal with no startup entry removes nothing, and says so");
            string elsewhere = Path.Combine(folder, "elsewhere", "Toesig.Supervisor.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
            File.WriteAllBytes(elsewhere, [0x4D, 0x5A]);
            StartupEntry.Write(root, elsewhere);
            h.Expect(StartupEntry.Disable(root, supervisor) == SelfDisable.NoneOfThisCopys && StartupEntry.Read(root) == $"\"{elsewhere}\"", "an entry that starts another copy is left alone, so a stray copy never switches off the one installed");
            StartupEntry.Write(root, supervisor.ToUpperInvariant());
            h.Expect(StartupEntry.Disable(root, supervisor) == SelfDisable.Removed && StartupEntry.Read(root) is null, "this copy's entry, its path written in another case, is removed: the agent does not start again at sign-in");
            using (RegistryKey run = root.CreateSubKey(StartupEntry.RunKey))
            {
                run.SetValue(StartupEntry.ValueName, supervisor, RegistryValueKind.String);
            }

            h.Expect(StartupEntry.Disable(root, supervisor) == SelfDisable.NoneOfThisCopys && StartupEntry.Read(root) == supervisor, "and an entry not in the form setup writes, unquoted, is not taken for this copy's");

            // After an update the agent runs from a version folder beneath the program folder (ADR-0085), and the entry setup wrote names
            // the program folder's own supervisor: that is this copy's (the senior review of W35's fifty-first milestone, H1).
            string version = Path.Combine(folder, "versions", "1.2.0");
            string elsewhereBin = Path.Combine(Path.GetTempPath(), "toesig-elsewhere-" + Guid.NewGuid().ToString("N"), "bin");
            h.Expect(StartupEntry.SupervisorOf(folder, folder) == supervisor && StartupEntry.SupervisorOf(version, folder) == supervisor, "the supervisor whose entry is this copy's is the program folder's, run from the program folder or from a version folder beneath it");
            h.Expect(StartupEntry.SupervisorOf(elsewhereBin, folder) == Path.Combine(elsewhereBin, StartupEntry.SupervisorName) && StartupEntry.SupervisorOf(folder + "2", folder) == Path.Combine(folder + "2", StartupEntry.SupervisorName), "and anywhere else, a folder whose name only begins with the program folder's included, the one beside the copy");
            StartupEntry.Write(root, supervisor);
            h.Expect(StartupEntry.Disable(root, StartupEntry.SupervisorOf(version, folder)) == SelfDisable.Removed && StartupEntry.Read(root) is null, "so an agent updated into a version folder removes the entry setup wrote, and does not start again at sign-in");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Window(Harness h)
    {
        h.Section("setup's window takes the parent through each step, the notice's accept closed until it is read to its end (W35-S8-AC1, AC3)");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Notice = new Disclosure(9, string.Join(System.Environment.NewLine, Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 80)), false) };
        var flow = new SetupFlow(steps);
        var previews = new List<bool>();
        long clock = 0;
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(
                flow,
                show =>
                {
                    lock (previews)
                    {
                        previews.Add(show);
                    }
                },
                () => clock += 1000);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1), "it opens at once and asks the school where setup is from there");
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Welcome && ui.Run(() => window.ActionText) == "Begin", "it opens at the welcome");
            h.Expect(TaskbarPictures.AreToesigs(ui), "in the taskbar it has Toesig's picture");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Code, "then asks for the code");
            steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.NotAccepted);
            ui.Run(() => window.Type("ABCD-EFGH"));
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Code && ui.Run(() => window.Problem).Contains("not accepted", StringComparison.Ordinal), "a code not accepted is said in the window, and the code is asked for again");
            steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.Enrolled);
            steps.Kept = true;
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Disclosure, "an accepted code goes to the notice");
            h.Expect(!ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Hint) == SetupCopy.ScrollToEnd && ui.Run(() => window.Problem).Length == 0, "whose accept stays closed, the line under the notice saying why, until the notice is read to its end");
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            ui.Run(window.ScrollToEnd);
            h.Expect(ui.Run(() => window.ActionEnabled) && ui.Run(() => window.ActionText) == SetupCopy.AcceptButton && ui.Run(() => window.Hint).Length == 0, "scrolled to its end, it opens, and the line saying why goes");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Browsers && steps.Accepted.SingleOrDefault() == ("Thandi Mokoena", "Mother", 9), "accepting sends the name, the relationship and the version read, and goes to the browsers");
            // @ac(W50-S9-AC1) The step as drawn: the copy's paragraphs, which name the browsers Toesig can be added to, those found here and
            // Tor Browser; nothing in them says Firefox cannot take it.
            string browsersText = ui.Run(() => window.BrowsersText);
            h.Expect(browsersText == string.Join(System.Environment.NewLine + System.Environment.NewLine, SetupCopy.BrowserParagraphs(flow.Browsers)), "the browsers step draws the copy's paragraphs, each apart");
            h.Expect(browsersText.Contains("Toesig can be added to Google Chrome, Microsoft Edge, Brave, Chromium, Opera, Vivaldi, Arc and Firefox.", StringComparison.Ordinal) && browsersText.Contains("Google Chrome, Microsoft Edge and Firefox were found on this computer and are ready for Toesig's extension.", StringComparison.Ordinal), "and says which browsers Toesig can be added to, and which found here are ready for it, Firefox among them");
            h.Expect(browsersText.Contains("Toesig does not work in Tor Browser", StringComparison.Ordinal) && !browsersText.Contains("cannot be added to Firefox", StringComparison.Ordinal), "and that Tor Browser is one it never works in, never that Firefox cannot take it");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && Eventually.Reaches(() => Last(previews) ? 1 : 0, 1), "the indicator step shows the real bar as a preview");
            h.Expect(steps.StartupWrites == 0, "and nothing is set to start until the parent has seen it");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Done && steps.StartupWrites == 1 && Eventually.Reaches(() => Last(previews) ? 0 : 1, 1), "seen, the startup entry is written last, the preview taken down, and setup is done");
            h.Expect(ui.Faults == 0, "and nothing on the interface thread failed throughout");
        }
        finally
        {
            ui.Run(window.Close);
        }

        var offline = new MadeUpSteps { Kept = true, Status = DeviceAnswer.Unreachable };
        SetupWindow waiting = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(offline), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => waiting.Ready) ? 1 : 0, 1) && ui.Run(() => waiting.Problem).Contains("could not reach", StringComparison.Ordinal), "opened with the school out of reach, the window says so");
            Press(ui, waiting);
            h.Expect(ui.Run(() => waiting.StepShown) == SetupStep.Welcome && ui.Run(() => waiting.ActionEnabled), "and pressing on asks again, never asking an enrolled computer for a code, the button still usable");
            offline.Status = DeviceAnswer.Unknown;
            Press(ui, waiting);
            h.Expect(offline.Forgotten == 0 && ui.Run(() => waiting.StepShown) == SetupStep.Welcome && ui.Run(() => waiting.Problem).Contains("check again", StringComparison.Ordinal), "the server saying once it does not know the computer: the parent is asked to check again, the credential kept");
            Press(ui, waiting);
            h.Expect(offline.Forgotten == 1 && !offline.Kept && ui.Run(() => waiting.StepShown) == SetupStep.Code, "a computer the server says it does not know has its credential forgotten, and the parent goes on to enter the school's new code");
            offline.Enrolment = null!;
            ui.Run(() => waiting.Type("ABCD-EFGH"));
            Press(ui, waiting);
            h.Expect(ui.Run(() => waiting.ActionEnabled) && ui.Run(() => waiting.Problem).Length > 0 && ui.Faults == 0, "and a step that throws leaves a sentence and a usable button, never a dead window");
        }
        finally
        {
            ui.Run(waiting.Close);
        }
    }

    private static void Arguments(Harness h)
    {
        h.Section("setup's command line: the school's server from the installer, never the code (ADR-0076)");

        string pin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("a test key")));
        string server = "https" + "://" + "relay.example.invalid";
        string relay = "wss" + "://" + "relay.example.invalid/ws";
        string tenant = Guid.NewGuid().ToString("D");
        h.Expect(SetupArguments.Asked(["setup"]) && SetupArguments.Asked(["SETUP", "--server", server]) && !SetupArguments.Asked([]) && !SetupArguments.Asked(["run"]), "setup is asked for by its first word");
        h.Expect(SetupArguments.Parse(["setup"]) is null, "opened again by the parent with nothing, it gives no configuration, and the one written is used");
        h.Expect(SetupArguments.Parse(["setup", "--server", server, "--relay", relay, "--tenant", tenant, "--pin", pin])?.Configuration is { } made && made.Tenant == Guid.Parse(tenant), "the installer's server, relay, tenant and pin make the configuration");
        h.Expect(SetupArguments.Parse(["setup", "--server", server, "--code", "ABCD-EFGH"]) is { Configuration: null, Problems: [var unknown] } && !unknown.Contains("ABCD", StringComparison.Ordinal) && !unknown.Contains("code", StringComparison.Ordinal), "an argument setup does not know is refused by its position, never repeated, so a code given by mistake is never logged");
        h.Expect(SetupArguments.Parse(["setup", "--server"]) is { Configuration: null, Problems: [var last] } && last.Contains("no value", StringComparison.Ordinal) && SetupArguments.Parse(["setup", "--server", "--relay", relay]) is { Configuration: null, Problems: [var next] } && next.Contains("no value", StringComparison.Ordinal), "an argument with no value is refused as having none, the next argument never taken for it");
        h.Expect(SetupArguments.Parse(["setup", "--server", server, "--relay", relay, "--tenant", tenant]) is { Configuration: null }, "and a configuration with no pin is refused");
    }

    private static void Steps(Harness h)
    {
        h.Section("setup on Windows: the bridge registered for this user's browsers, and the startup entry naming the installed supervisor (W35-S8-AC1, AC4)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-setup-steps-" + Guid.NewGuid().ToString("N"));
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder);
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            LaunchConfiguration where = LaunchConfiguration.Create("https://" + "relay.example.invalid", "wss://" + "relay.example.invalid/ws", Guid.NewGuid().ToString("D"), [Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("a test key")))], null).Configuration
                ?? throw new InvalidOperationException("the test's configuration is refused");
            using var http = new HttpClient();
            var store = new CredentialStore(Path.Combine(folder, "credential"));
            // The computer's browsers in folders of the test's own (W50-S9-AC1): Chrome, Edge, Opera and Firefox installed, nothing else.
            var browsers = new SetupBrowserFolders(Path.Combine(folder, "pf"), Path.Combine(folder, "pf86"), Path.Combine(folder, "local"));
            Plant(browsers.ProgramFilesX86, @"Google\Chrome\Application\chrome.exe");
            Plant(browsers.ProgramFilesX86, @"Microsoft\Edge\Application\msedge.exe");
            Plant(browsers.LocalApplicationData, @"Programs\Opera\launcher.exe");
            Plant(browsers.ProgramFiles, @"Mozilla Firefox\firefox.exe");
            var steps = new WindowsSetupSteps(where, store, http, "0.1.0", folder, Path.Combine(folder, "native"), root, Path.Combine(folder, "launch.json"), new SetupBranding(Path.Combine(folder, "theme")), _ => { }, browsers: browsers);
            h.Expect(!steps.CredentialKept(), "no credential is kept before the code");
            store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
            h.Expect(steps.CredentialKept(), "one saved is read as kept");
            steps.ForgetCredential();
            h.Expect(!steps.CredentialKept() && !File.Exists(store.Path), "and one the server no longer knows is forgotten, so a new code can be entered");
            IReadOnlyList<BrowserCoverage> none = steps.AddToBrowsers();
            // @ac(W50-S9-AC1) The browsers found on this computer, each one Toesig can be added to, then Tor Browser as one it never works in.
            h.Equal(string.Join(", ", none.Select(b => $"{b.Name} {b.Supported} {b.Added}")), "Google Chrome True False, Microsoft Edge True False, Opera True False, Firefox True False, Tor Browser False False", "with no bridge installed, the browsers found are said, each one Toesig can be added to and none reached, then Tor Browser, which it never works in");
            h.Expect(Throws<IOException>(steps.WriteStartupEntry) && StartupEntry.Read(root) is null, "with no supervisor installed, nothing is set to start, and setup says so");

            File.WriteAllBytes(Path.Combine(folder, "Toesig.Bridge.exe"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(folder, "Toesig.Supervisor.exe"), [0x4D, 0x5A]);
            IReadOnlyList<BrowserCoverage> added = steps.AddToBrowsers();
            h.Expect(NativeMessagingRegistration.Browsers.All(b => root.OpenSubKey(b.Key) is not null), "installed, the bridge is registered under this user's own keys");
            h.Expect(string.Join(", ", added.Select(b => b.Name)) == "Google Chrome, Microsoft Edge, Opera, Firefox, Tor Browser" && added.Where(b => b.Supported).All(b => b.Added == SetupBrowsers.Reached(root, SetupBrowsers.Supported.Single(s => s.Name == b.Name))) && added.Where(b => b.Name is "Google Chrome" or "Microsoft Edge" or "Opera").All(b => b.Added), "and each browser found is said to be ready exactly where it would find the bridge: Chrome, Edge and Opera by Chrome's and Edge's keys, Firefox by Mozilla's once it is written");
            steps.WriteStartupEntry();
            h.Expect(StartupEntry.Read(root) == $"\"{Path.Combine(folder, "Toesig.Supervisor.exe")}\"", "and the startup entry names the supervisor installed beside the agent");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Look(Harness h)
    {
        h.Section("setup's window looks like the product: the website's typefaces and controls, the school's colours only after the code and never as text (ADR-0086)");

        using var ui = new InterfaceThread();
        var school = new Toesig.Agent.Core.Theme.ThemeTokens("Riverside Primary", "#2f6f4e", "#ffffff", false, 1, null, null);
        Typefaces faces = Typefaces.ForProcess(_ => { });
        var normal = new IndicatorSettings(() => false, () => 100);
        SetupWindow Made(Typefaces? withFaces, Toesig.Agent.Core.Theme.ThemeTokens? cached, IndicatorSettings settings) =>
            ui.Run(() => new SetupWindow(new SetupFlow(new MadeUpSteps { Notice = new Disclosure(3, string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 40)), false) }), _ => { }, withFaces, () => cached, settings));
        void Start(SetupWindow window)
        {
            if (!ui.Run(window.StartAsync).Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("the setup window did not start");
            }
        }

        // Every word on show held to 4.5:1 against what it is really drawn on, and the accent never a word's colour; how many words were
        // measured is returned too, so an audit of nothing cannot pass.
        (bool Readable, bool AccentIsText, int Measured) Audit(SetupWindow window)
        {
            return ui.Run(() =>
            {
                SetupTheme theme = window.ThemeShown;
                bool readable = true, accentIsText = false;
                int measured = 0;
                foreach (Control control in window.ControlsShown)
                {
                    (Color Foreground, Color Background)? pair = control is IDeclaresContrast declares ? declares.DeclaredContrast : control is Label label && label.Text.Length > 0 ? (label.ForeColor, label.BackColor) : null;
                    if (pair is { } p)
                    {
                        measured++;
                        readable &= ToesigPalette.Contrast(p.Foreground, p.Background) >= 4.5;
                        accentIsText |= p.Foreground.ToArgb() == theme.Accent.ToArgb() && control is not ToesigButton;
                    }
                }

                return (readable, accentIsText, measured);
            });
        }

        SetupWindow window = Made(faces, school, normal);
        try
        {
            Start(window);
            IReadOnlyDictionary<string, Font> shown = ui.Run(() => window.FacesShown);
            h.Expect(_sansParts.All(part => shown[part].FontFamily.Name == "Plus Jakarta Sans") && _monoParts.All(part => shown[part].FontFamily.Name == "JetBrains Mono"), "its headings, words and fields are in Plus Jakarta Sans, and its eyebrow, labels, button, code and wordmark in JetBrains Mono, as the website's (W18-S4-AC1)");
            h.Expect(shown["title"].Bold && shown["title"].SizeInPoints == 22.5f && shown["lede"].SizeInPoints == 11.25f, "the title bold at the website's 30 and the lede at its 15, in Windows' points");
            string[] running = ["lede", "field", "hint", "notice", "document", "refusal"];
            h.Expect(running.All(part => shown[part].SizeInPoints >= 11.25f), "and no running text under 15 pixels (11.25 points), where Windows' text drawing would run the sans's words together");
            h.Expect(ui.Run(() => window.ThemeShown) == SetupTheme.ProductDefault, "before the code it wears the product's coral and ink, whatever an earlier install left in the cache");
            (bool readable, bool accentIsText, int measured) = Audit(window);
            h.Expect(readable && !accentIsText && measured >= 5, $"every word on the welcome reads at 4.5:1 or more against what it is drawn on, and none is in the accent ({measured} measured, W16-S2-AC3)");
            h.Expect(ui.Run(() => ToesigPalette.Contrast(window.ColoursShown.Edge, window.ColoursShown.Ground) >= 3 && ToesigPalette.Contrast(window.ColoursShown.Edge, window.ColoursShown.Sunken) >= 3), "a field's edge, which is the control, reads at 3:1 on the page and on its own ground (WCAG 1.4.11)");
            Press(ui, window);
            h.Expect(ui.Run(() => window.Eyebrow) == ("STEP 2 OF 5  //  ENROLMENT CODE", "Step 2 of 5, Enrolment code"), "the eyebrow says where the parent is in capitals, and Narrator hears it in words, without the separator");
            h.Expect(!ui.Run(() => window.ActionEnabled), "the code is eight cells, and Continue stays closed while any is empty (W18-S4-AC6)");
            ui.Run(() => window.Cells.TypeText("abc0"));
            h.Expect(ui.Run(() => window.Refusal) == SetupCopy.CodeExcluded && ui.Run(() => window.RefusalShown.ForeColor) == ToesigPalette.Danger && ui.Run(() => window.Cells.Entry.Value) == "ABC" && ui.Run(() => window.Problem).Length == 0, "a character a code never has is refused and said as a mistake, in danger, and the others kept");
            (List<(Control Control, Rectangle Bounds, bool InColumn)> placed, _, _) = ui.Run(window.LayoutShown);
            Rectangle cells = placed.Single(p => p.Control is CodeCells).Bounds, refusal = placed.Single(p => p.Control is RefusalLine).Bounds;
            h.Expect(refusal.Top >= cells.Bottom && refusal.Top - cells.Bottom <= 16 && !placed.Any(p => p.InColumn && p.Bounds.Top >= cells.Bottom && p.Bounds.Bottom <= refusal.Top && p.Control is not RefusalLine), "directly under the cells, so it is read with them, as the Mac sets it");
            IReadOnlyList<(string Text, Font Font)> pieces = ui.Run(() => window.RefusalShown.PiecesShown);
            h.Expect(pieces.Where(p => p.Text.Length == 1 && EnrolmentCodeEntry.Excluded.Contains(p.Text[0])).Select(p => p.Text).SequenceEqual(["O", "0", "I", "1", "L"]) && pieces.All(p => (p.Text.Length == 1 && EnrolmentCodeEntry.Excluded.Contains(p.Text[0])) == (p.Font.FontFamily.Name == "JetBrains Mono")), "with O, 0, I, 1 and L in the mono face, which tells them apart, and the rest of the sentence in the sans");
            ui.Run(() => window.Cells.TypeText("defgh"));
            h.Expect(ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Refusal).Length == 0, "typing on to a whole code opens Continue, and the refusal goes");
            h.Expect(ui.Run(() => window.Cells.CellBounds(4).Left - window.Cells.CellBounds(3).Right) > ui.Run(() => window.Cells.CellBounds(3).Left - window.Cells.CellBounds(2).Right), "in two groups of four, with room for the dash between them");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Disclosure && ui.Run(() => window.ThemeShown) == new SetupTheme(ToesigPalette.Parse("#2f6f4e")!.Value, ToesigPalette.Parse("#ffffff")!.Value, "Riverside Primary"), "once the code is redeemed it wears the school's accent, with the server's text colour on it");
            (readable, accentIsText, measured) = Audit(window);
            h.Expect(readable && !accentIsText && measured >= 9, $"and in the school's colours every word on the notice's step still reads, and the accent is still never a word's colour ({measured} measured)");
        }
        finally
        {
            ui.Run(window.Close);
        }

        SetupWindow unreadable = Made(faces, new Toesig.Agent.Core.Theme.ThemeTokens("Pale School", "#ffff99", "#ffffff", false, 1, null, null), normal);
        try
        {
            Start(unreadable);
            Press(ui, unreadable);
            ui.Run(() => unreadable.Type("ABCD-EFGH"));
            Press(ui, unreadable);
            h.Expect(ui.Run(() => unreadable.ThemeShown) == SetupTheme.ProductDefault, "a school's pair that reads at less than 4.5:1 is not worn: the product's is");
        }
        finally
        {
            ui.Run(unreadable.Close);
        }

        SetupWindow plain = Made(null, school, normal);
        try
        {
            Start(plain);
            IReadOnlyDictionary<string, Font> system = ui.Run(() => plain.FacesShown);
            h.Expect(system["title"].FontFamily.Name == Typefaces.SystemSans && system["eyebrow"].FontFamily.Name == Typefaces.SystemMono, "without the website's typefaces it opens in Windows' own, Segoe UI and Consolas (W18-S4-AC2)");
            Press(ui, plain);
            h.Expect(ui.Run(() => plain.StepShown) == SetupStep.Code && ui.Run(() => plain.ControlsShown.Contains(plain.Cells)), "and the same steps, with the same controls, are there");
        }
        finally
        {
            ui.Run(plain.Close);
        }

        SetupWindow contrast = Made(faces, school, new IndicatorSettings(() => true, () => 150));
        try
        {
            Start(contrast);
            h.Expect(ui.Run(() => contrast.BackColor) == SystemColors.Window && ui.Run(() => contrast.ThemeShown) == SetupTheme.FromSystem(), "under Windows' high contrast it takes Windows' colours, the person's own, and no school's");
            h.Expect(ui.Run(() => contrast.FacesShown["title"].SizeInPoints) == 22.5f * 1.5f, "and Windows' text size makes its words larger, as the indicator's");
        }
        finally
        {
            ui.Run(contrast.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Layout(Harness h)
    {
        h.Section("nothing in setup's window is outside it or over anything else, at four display scales on two displays and five text sizes, opened and at its smallest (W35-S8-AC1, as W18-S6-AC1 and AC5)");

        using var ui = new InterfaceThread();
        Typefaces faces = Typefaces.ForProcess(_ => { });
        string notice = string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60));
        var faults = new List<string>();
        var arrangements = new Dictionary<(int Dpi, string Display, bool Website), List<string>>();
        int looked = 0;
        foreach (int dpi in _scales)
        {
            foreach ((string display, Size area) in _displays)
            {
                var working = new Rectangle(0, 0, area.Width * dpi / 96, area.Height * dpi / 96);
                foreach (int text in _textSizes)
                {
                    foreach (Typefaces? withFaces in new[] { faces, null })
                    {
                        (List<string> found, List<string> arrangement, int steps) = AtDpi(dpi, () => Walk(ui, dpi, text, withFaces, notice, display, working));
                        faults.AddRange(found);
                        looked += steps;
                        if (text == 100)
                        {
                            arrangements[(dpi, display, withFaces is not null)] = arrangement;
                        }

                        // @ac(W61-S10-AC1) The code's step with the school's short name over it, where nobody gave setup a server: the most that step holds.
                        (found, _, steps) = AtDpi(dpi, () => Walk(ui, dpi, text, withFaces, notice, display, working, finds: true));
                        faults.AddRange(found);
                        looked += steps;
                    }
                }
            }
        }


        h.Expect(looked == 4 * 2 * 5 * 2 * (8 + 4) * 2 && faults.Count == 0, $"every step, opened and at the window's smallest, in both faces: each control inside the window or inside the column it scrolls in, none over another and the notice's box never taller than the column shows at once ({looked} looked at, {faults.Count} faults){(faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(6)))}");
        (int Dpi, string Display)[] looks = [.. _scales.SelectMany(dpi => _displays.Select(d => (dpi, d.Name)))];
        string[] differing = [.. looks.SelectMany(at => arrangements[(at.Dpi, at.Display, true)].Zip(arrangements[(at.Dpi, at.Display, false)]).Where(pair => pair.First != pair.Second).Select(pair => $"{at.Dpi}, {at.Display}: {pair.First} | {pair.Second}"))];
        h.Expect(differing.Length == 0 && looks.All(at => arrangements[(at.Dpi, at.Display, true)].Count == arrangements[(at.Dpi, at.Display, false)].Count), "and in Windows' own faces the same controls are in the same order and arrangement on every step as in the website's (W18-S4-AC2)" + (differing.Length == 0 ? "" : ": " + string.Join("; ", differing.Take(3))));
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // One window walked through every step at a display scale and text size, each step looked at as it opens and at the window's smallest;
    // with a screen reader, so the notice opens without the window being on the screen.
    private static (List<string> Faults, List<string> Arrangement, int Steps) Walk(InterfaceThread ui, int dpi, int text, Typefaces? faces, string notice, string display, Rectangle working, bool finds = false)
    {
        var found = new List<string>();
        var arrangement = new List<string>();
        int steps = 0;
        long clock = 0;
        var made = new MadeUpSteps { Notice = new Disclosure(4, notice, false), FindsServer = finds };
        var settings = new IndicatorSettings(() => false, () => text, () => true);
        SetupWindow window = ui.Run(() => new SetupWindow(new SetupFlow(made), _ => { }, faces, () => null, settings, () => clock += 1000, () => working));
        string where = $"{dpi} dots per inch, {display} ({working.Width} by {working.Height}), {text}% text, {(faces is null ? "Windows'" : "the website's")} faces";
        void Look(string step)
        {
            ui.Run(() =>
            {
                // At the sizes the window has on the display it was given, which Windows Forms would cap at the display of the computer running
                // the tests: opened, then at its smallest.
                (Size opening, Size smallest) = window.SizesShown;
                window.LayOutAt(opening);
                found.AddRange(LayoutFaults(window).Select(fault => $"{where}, {step}: {fault} [{window.Measures}]"));
                Size frame = window.Size - window.ClientSize;
                if (opening.Width + frame.Width > working.Width || opening.Height + frame.Height > working.Height || smallest.Width > opening.Width || smallest.Height > opening.Height)
                {
                    found.Add($"{where}, {step}: the window opens at {opening} and is at its smallest {smallest}, frame and all larger than the display's working area or than it opens at");
                }


                // At Windows' own text size every step fits the window it opens in, as on the Mac, so the column never needs to scroll: wherever the
                // display has room for the window at its full size, that is (a laptop's least cannot hold its height, and the column scrolls).
                bool full = Math.Abs(opening.Width - (640 * dpi / 96)) <= 1 && Math.Abs(opening.Height - (700 * dpi / 96)) <= 1;
                if (text == 100 && full && window.ColumnShown.AutoScrollMinSize.Height > window.ColumnShown.ClientSize.Height)
                {
                    found.Add($"{where}, {step}: the column holds {window.ColumnShown.AutoScrollMinSize.Height} where it shows {window.ColumnShown.ClientSize.Height}, so it would scroll at Windows' own text size [{window.Measures}]");
                }

                // At Windows' own text size the arrangement is the Mac's on both displays, each wide enough for the window: the two fields side by
                // side, the hint beside the action.
                if (text == 100 && step == "the notice with a sentence")
                {
                    (List<(Control Control, Rectangle Bounds, bool InColumn)> placed, _, _) = window.LayoutShown();
                    Rectangle name = placed.Single(p => p.Control is ToesigField && p.Control.Controls.OfType<TextBox>().Single() == window.Fields.Name).Bounds;
                    Rectangle relationship = placed.Single(p => p.Control is ToesigField && p.Control.Controls.OfType<TextBox>().Single() == window.Fields.Relationship).Bounds;
                    Rectangle action = placed.Single(p => p.Control == window.Action).Bounds;
                    Rectangle? hint = placed.FirstOrDefault(p => p.Control.Text == window.Hint && !p.InColumn && p.Control != window.Action).Bounds;
                    if (name.Top != relationship.Top || relationship.Left <= name.Right || hint is not { } beside || beside.Left <= action.Right)
                    {
                        found.Add($"{where}: the fields ({name}, {relationship}) are not side by side, or the hint ({hint}) is not beside the action ({action}) [{window.Measures}]");
                    }
                }
                arrangement.Add(step + ": " + Arranged(window));
                window.LayOutAt(smallest);
                found.AddRange(LayoutFaults(window).Select(fault => $"{where}, {step}, smallest: {fault} [{window.Measures}]"));
                window.LayOutAt(opening);
            });
            steps += 2;
        }

        try
        {
            if (!ui.Run(window.StartAsync).Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("the setup window did not start");
            }

            Look("the welcome");
            Press(ui, window);
            Look("the code");
            ui.Run(() => window.Cells.TypeText("abc0"));
            Look("the code refused");
            if (finds)
            {
                // The code's step is what differs: the steps after it are looked at without the school's field.
                ui.Run(() => window.SchoolField.Text = "riverside");
                made.Enrolment = new EnrolmentResult(EnrolmentOutcome.ServerNotProven);
                ui.Run(() => window.Cells.TypeText("defgh"));
                Press(ui, window);
                Look("the code and its longest sentence");
                return (found, arrangement, steps);
            }

            ui.Run(() => window.Cells.TypeText("defgh"));
            made.Kept = true;
            Press(ui, window);
            Look("the notice");
            Press(ui, window);
            Look("the notice with a sentence");
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            Press(ui, window);
            Look("the browsers");
            Press(ui, window);
            Look("the indicator");
            Press(ui, window);
            Look("the end");
        }
        finally
        {
            ui.Run(window.Close);
        }

        return (found, arrangement, steps);
    }

    // What is wrong with where the step's controls are: anything outside the window or outside the column it is in, the column not between
    // the rules, two controls over each other or the notice's box taller than the column shows at once or shorter than its floor allows.
    private static List<string> LayoutFaults(SetupWindow window)
    {
        var found = new List<string>();
        (List<(Control Control, Rectangle Bounds, bool InColumn)> placed, Rectangle column, int content) = window.LayoutShown();
        Size client = window.ClientSize;
        if (column.Left != 0 || column.Width != client.Width || column.Top < 0 || column.Bottom > client.Height || column.Height <= 0)
        {
            found.Add($"the column at {column} is not between the rules in the window's {client.Width} by {client.Height}");
        }

        foreach ((Control control, Rectangle bounds, bool inColumn) in placed)
        {
            string name = Named(control);

            // Every part at its window's scale: a part Windows made before its window (as the column was, by asking for its sideways bar to
            // be off) takes the scale of the computer's first display, and lays itself out at that one ever after.
            if (control.DeviceDpi != window.DeviceDpi)
            {
                found.Add($"{name} is at {control.DeviceDpi} dots per inch where its window is at {window.DeviceDpi}");
            }

            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                found.Add($"{name} has no size");
            }
            else if (inColumn ? bounds.Left < 0 || bounds.Right > column.Width || bounds.Top < 0 || bounds.Bottom > content
                : bounds.Left < 0 || bounds.Right > client.Width || bounds.Top < 0 || bounds.Bottom > client.Height)
            {
                found.Add($"{name} at {bounds} is outside {(inColumn ? $"the column's {column.Width} by {content}" : $"the window's {client.Width} by {client.Height}")}");
            }
            else if (!inColumn && bounds.IntersectsWith(column))
            {
                found.Add($"{name} at {bounds} lies over the column at {column}");
            }

            if (control.Controls.OfType<RichTextBox>().Any() && (bounds.Height > column.Height || bounds.Height < Math.Min(window.DocumentLeast, column.Height - (8 * window.DeviceDpi / 96) - 1)))
            {
                found.Add($"the notice's box is {bounds.Height} high where the column shows {column.Height} and its floor is {window.DocumentLeast}");
            }

            // Everything the keyboard reaches is named for Narrator and at least WCAG 2.2's smallest target, 24 logical pixels high.
            Control? reached = control switch
            {
                ToesigButton or CodeCells => control,
                ToesigField field => field.Box,
                _ => control.Controls.OfType<RichTextBox>().FirstOrDefault(),
            };
            if (reached is not null && (string.IsNullOrWhiteSpace(reached.AccessibleName) || bounds.Height < 24 * window.DeviceDpi / 96))
            {
                found.Add($"{name}, which the keyboard reaches, is {bounds.Height} high or has no name for Narrator");
            }
        }

        Rectangle eyebrow = placed.FirstOrDefault(p => p.InColumn).Bounds, action = placed.Single(p => p.Control == window.Action).Bounds;
        if (eyebrow.Left != action.Left)
        {
            found.Add($"the column's words start at {eyebrow.Left} where the action does at {action.Left}");
        }

        for (int i = 0; i < placed.Count; i++)
        {
            for (int j = i + 1; j < placed.Count; j++)
            {
                if (placed[i].InColumn == placed[j].InColumn && placed[i].Bounds.IntersectsWith(placed[j].Bounds))
                {
                    found.Add($"{Named(placed[i].Control)} at {placed[i].Bounds} and {Named(placed[j].Control)} at {placed[j].Bounds} overlap");
                }
            }
        }

        return found;
    }

    // The order the step's controls come in, the top bar and footer first, then the column: row by row, a row being controls whose heights
    // overlap (the hint and the action centred beside each other are one row whichever is taller), and within a row from the left.
    private static string Arranged(SetupWindow window)
    {
        var rows = new List<string>();
        foreach (IGrouping<bool, (Control Control, Rectangle Bounds, bool InColumn)> region in window.LayoutShown().Placed.GroupBy(p => p.InColumn).OrderBy(g => g.Key))
        {
            var row = new List<(Control Control, Rectangle Bounds, bool InColumn)>();
            int bottom = int.MinValue;
            foreach ((Control Control, Rectangle Bounds, bool InColumn) placed in region.OrderBy(p => p.Bounds.Top))
            {
                if (row.Count > 0 && placed.Bounds.Top >= bottom)
                {
                    rows.Add(string.Join(" ", row.OrderBy(p => p.Bounds.Left).Select(p => Named(p.Control))));
                    row.Clear();
                    bottom = int.MinValue;
                }

                row.Add(placed);
                bottom = Math.Max(bottom, placed.Bounds.Bottom);
            }

            rows.Add(string.Join(" ", row.OrderBy(p => p.Bounds.Left).Select(p => Named(p.Control))));
        }

        return string.Join(" / ", rows);
    }

    private static string Named(Control control) =>
        !string.IsNullOrEmpty(control.AccessibleName) ? control.AccessibleName : control.Text.Length > 0 ? control.Text[..Math.Min(24, control.Text.Length)] : control.GetType().Name;

    // A display at another scale, as Windows Forms reads one for a window not yet made: every control's scale is the system's at the process's
    // start until Windows gives it a window of its own. Put back afterwards, whatever the test meets.
    internal static T AtDpi<T>(int dpi, Func<T> act)
    {
        // Windows Forms keeps the type in one of its own assemblies, which one depending on its version: whichever has loaded it.
        System.Reflection.PropertyInfo initial = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("System.Windows.Forms.ScaleHelper")).First(t => t is not null)!
            .GetProperty("InitialSystemDpi", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object was = initial.GetValue(null)!;
        initial.SetValue(null, dpi);
        FlushFaces();
        try
        {
            return act();
        }
        finally
        {
            initial.SetValue(null, was);
            FlushFaces();
        }
    }

    // Windows Forms keeps each face's Windows font, made at the computer's scale when first used, in a cache of forty matched by the face's
    // size and style, never the scale. A computer's scale never changes while a program runs, but the emulation above does, so the cache is
    // emptied each time it does by asking for more faces than it keeps, each used once; otherwise a face first measured at one scale would
    // be measured at that scale ever after.
    private static void FlushFaces()
    {
        for (int i = 0; i < 48; i++)
        {
            using var face = new Font(Typefaces.SystemSans, 40f + (i * 0.25f), FontStyle.Regular, GraphicsUnit.Point);
            _ = TextRenderer.MeasureText("x", face);
        }
    }


    private static void Waiting(Harness h)
    {
        h.Section("opened while the school has not answered, setup's window shows the welcome and nothing of any other step (W35-S8-AC2)");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Kept = true, StatusHold = new TaskCompletionSource<DeviceAnswer>() };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Visible) ? 1 : 0, 1) && !ui.Run(() => window.Ready), "the window is on the screen at once, the school not yet answered");
            string[] seen = ui.Run(() => window.ColumnShown.Controls.Cast<Control>().Where(c => c.Visible && !window.ControlsShown.Contains(c)).Select(Named).ToArray());
            h.Expect(seen.Length == 0 && !ui.Run(() => window.Cells.Visible) && !ui.Run(() => window.NoticeDocument.Visible) && !ui.Run(() => window.Fields.Name.Visible), "and what is on it is the welcome's, by each control's own visibility: no code cells, no notice and no fields piled at its top" + (seen.Length == 0 ? "" : ": " + string.Join(", ", seen)));
            steps.StatusHold.SetResult(DeviceAnswer.Ok);
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.StepShown) == SetupStep.Disclosure && ui.Run(() => window.NoticeDocument.Visible), "once the school answers, the step it says is drawn, and only then its controls");
        }
        finally
        {
            ui.Run(window.Close);
        }
    }

    private static void Gate(Harness h)
    {
        h.Section("the notice's accept opens only once its last line is on the screen, the column's edge included, and at once for a screen reader, told to read it first (W35-S8-AC3, as W18-S6-AC2 and AC3)");

        // The rule itself, on rectangles: what is seen of the box is the box cut to the column, the window and the working area.
        var box = new Rectangle(100, 100, 400, 300);
        var everywhere = new Rectangle(0, 0, 2000, 2000);
        const int Line = 20;
        h.Expect(SetupWindow.LastLineSeen(box, everywhere, everywhere, everywhere, new Point(150, 370), Line), "the last line inside the box, with nothing else in the way, has been seen");
        h.Expect(!SetupWindow.LastLineSeen(box, new Rectangle(0, 0, 2000, 300), everywhere, everywhere, new Point(150, 370), Line), "but not when the column's edge cuts the box above it, the box scrolled to its end inside a column that shows only its top");
        h.Expect(!SetupWindow.LastLineSeen(box, everywhere, new Rectangle(0, 0, 2000, 350), everywhere, new Point(150, 370), Line), "nor when the window's edge does, a box placed past the window's bottom");
        h.Expect(!SetupWindow.LastLineSeen(box, everywhere, everywhere, new Rectangle(0, 0, 2000, 360), new Point(150, 370), Line), "nor when the display's working area ends above it, the window partly off the screen or under the taskbar");
        h.Expect(!SetupWindow.LastLineSeen(box, new Rectangle(0, 365, 2000, 1000), everywhere, everywhere, new Point(150, 370), Line), "nor when less than two lines of the box can be seen, the last line on a sliver at the column's edge");
        h.Expect(SetupWindow.LastLineSeen(box, new Rectangle(0, 340, 2000, 1000), everywhere, everywhere, new Point(150, 370), Line) && !SetupWindow.LastLineSeen(box, everywhere, everywhere, everywhere, new Point(150, 395), Line), "two lines showing are enough; a last line whose middle is past the box's edge is not seen");
        h.Expect(!SetupWindow.LastLineSeen(box, everywhere, everywhere, new Rectangle(440, 0, 2000, 2000), new Point(450, 370), Line), "nor a box whose window has been dragged almost off the side of the screen, less than half of it showing, however tall the strip");
        h.Expect(!SetupWindow.LastLineSeen(box, everywhere, everywhere, new Rectangle(0, 0, 400, 2000), new Point(450, 370), Line) && SetupWindow.LastLineSeen(box, everywhere, everywhere, new Rectangle(0, 0, 400, 2000), new Point(150, 370), Line), "nor a last character off the side, though most of the box shows; on the side that shows, it is seen");

        using var ui = new InterfaceThread();
        string text = string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60));
        var steps = new MadeUpSteps { Kept = true, Notice = new Disclosure(5, text, false) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 100, () => false), () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.StepShown) == SetupStep.Disclosure && !ui.Run(() => window.ActionEnabled), "a notice too long to fit starts with its accept closed");
            Rectangle working = ui.Run(() => Screen.FromControl(window).WorkingArea);
            Point placed = ui.Run(() => window.Location);
            ui.Run(() =>
            {
                // The window moved down until its lower half is below the working area, then the box scrolled to its end.
                window.Location = new Point(placed.X, working.Bottom - (window.Height / 2));
                window.NoticeDocument.SelectionStart = window.NoticeDocument.TextLength;
                window.NoticeDocument.ScrollToCaret();
            });
            h.Expect(!ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Hint) == SetupCopy.ScrollToEnd && ui.Run(() => window.Action.AccessibleDescription) == SetupCopy.ScrollToEnd, "the box at its end while that end is below the screen's working area does not open the accept, and the button's description says why");
            ui.Run(() => window.Location = placed);
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.ActionEnabled) ? 1 : 0, 1) && ui.Run(() => window.Announced[^1]) == SetupCopy.AcceptAvailable && ui.Run(() => window.Hint).Length == 0, "the window moved back so the end is on the screen: the accept opens, and Narrator is told so once, in the Mac's words");
            // Back to the top by Windows' own scroll message, which never passes the end on its way.
            _ = WindowMessages.Send(ui.Run(() => window.NoticeDocument.Handle), 0x0115, 6, 0, 2000);
            h.Expect(ui.Run(() => window.NoticeDocument.GetPositionFromCharIndex(0).Y) >= 0 && ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Announced.Count(said => said == SetupCopy.AcceptAvailable)) == 1, "and it stays open when the notice is scrolled back to its top: a notice once read is not un-read");
        }
        finally
        {
            ui.Run(window.Close);
        }

        bool reader = false;
        var later = new MadeUpSteps { Kept = true, Notice = new Disclosure(6, text, false) };
        SetupWindow told = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(later), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 100, () => reader), () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => told.Ready) ? 1 : 0, 1) && !ui.Run(() => told.ActionEnabled), "with no screen reader running the accept starts closed");
            // The step's own announcement made before the screen reader starts, as it would be long before a person could start one: on a slow
            // computer it came after the window said it was ready, and was then the last thing said (CI run 48017943014, its first attempt).
            h.Expect(Eventually.Reaches(() => ui.Run(() => told.Announced.Any(said => said.StartsWith(SetupCopy.SpokenEyebrow(SetupStep.Disclosure), StringComparison.Ordinal))) ? 1 : 0, 1), "and the notice's step has been announced as the window settled");
            // Whatever else the window posted to itself as it settled has run before the screen reader starts.
            ui.Run(() => { });
            reader = true;
            ui.Run(() => WindowMessages.Send(told.Handle, 0x001A, 0, 0, 2000));
            (bool Open, string Hint, string? Description, string Said) seen = ui.Run(() => (told.ActionEnabled, told.Hint, told.Action.AccessibleDescription, told.Announced.Count > 0 ? told.Announced[^1] : ""));
            h.Expect(seen.Open && seen.Hint == SetupCopy.AcceptAvailableAssistive && seen.Description == SetupCopy.AcceptAvailableAssistive && seen.Said == SetupCopy.AcceptAvailableAssistive, $"a screen reader started while the notice is shown opens it, nothing scrolled, and the hint beside it and the words said say Accept is available and the notice is to be read first, never that it was (open {seen.Open}, hint {seen.Hint}, description {seen.Description}, last said {seen.Said})");
        }
        finally
        {
            ui.Run(told.Close);
        }

        var first = new MadeUpSteps { Kept = true, Notice = new Disclosure(7, text, false) };
        SetupWindow open = ui.Run(() => new SetupWindow(new SetupFlow(first), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 100, () => true), () => Environment.TickCount64));
        try
        {
            if (!ui.Run(open.StartAsync).Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("the setup window did not start");
            }

            h.Expect(ui.Run(() => open.ActionEnabled) && ui.Run(() => open.Hint) == SetupCopy.AcceptAvailableAssistive && !ui.Run(() => open.Announced.Contains(SetupCopy.AcceptAvailableAssistive)), "a screen reader running from the start opens it on the first look, its hint beside it, and says nothing then: there is nothing to announce that was ever closed");
        }
        finally
        {
            ui.Run(open.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Focus(Harness h)
    {
        h.Section("where the keyboard starts on each step, and 'I have seen it' kept from a key or a click meant for the step before (as W18-S8-AC12)");

        using var ui = new InterfaceThread();
        long clock = 0;
        var steps = new MadeUpSteps { Notice = new Disclosure(8, string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60)), false) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, () => clock);
            made.Show();
            made.Activate();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.KeyboardOn) == ui.Run(() => window.Action) && ui.Run(() => window.ReturnPresses), "the welcome starts on its action, which Return presses");
            Press(ui, window);
            h.Expect(ui.Run(() => window.KeyboardOn) == ui.Run(() => window.Cells) && ui.Run(() => window.Announced[^1]) == "Step 2 of 5, Enrolment code. " + SetupCopy.CodeTitle, "the code starts on the cells, so a parent can paste at once, and Narrator is told the step in the words on the screen");
            steps.Kept = true;
            ui.Run(() => window.Type("ABCD-EFGH"));
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Disclosure && ui.Run(() => window.KeyboardOn) == ui.Run(() => window.NoticeDocument), "the notice's step starts on the notice, so Space and the arrows scroll it");
            ui.Run(window.ScrollToEnd);
            Press(ui, window);
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.NameAndRelationship && ui.Run(() => window.KeyboardOn) == ui.Run(() => window.Fields.Name), "drawn again after an accept with no name, it starts on the first field still empty, not on the notice, which is read and takes no typing");
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            steps.AcceptAnswer = DeviceAnswer.Unreachable;
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Disclosure && ui.Run(() => window.Problem).Length > 0 && ui.Run(() => window.KeyboardOn) == ui.Run(() => window.Action), "drawn again after the school could not be reached, both fields filled, it starts on the action, to try again");
            steps.AcceptAnswer = DeviceAnswer.Ok;
            Press(ui, window);
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && ui.Run(() => window.KeyboardOn) != ui.Run(() => window.Action) && !ui.Run(() => window.Action.Focused) && !ui.Run(() => window.ReturnPresses), "the indicator's step starts nowhere, and Return does not press 'I have seen it', so a key held from the step before cannot say it");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && steps.StartupWrites == 0, "pressed within a double-click of the step appearing, it is the press before's second click, and ignored");
            clock += 10_000;
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Done && steps.StartupWrites == 1, "pressed a moment later, it is the parent's, and setup is done");
        }
        finally
        {
            ui.Run(window.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Keys(Harness h)
    {
        h.Section("the code's cells through Windows' own key messages: a character in two halves, half of one alone, and Backspace; and Paste on a right-click");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps();
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1), "the window is ready");
            Press(ui, window);
            nint cells = ui.Run(() => window.Cells.Handle);
            void Typed(params char[] each)
            {
                foreach (char c in each)
                {
                    _ = WindowMessages.Send(cells, 0x0102, c, 0, 2000);
                }
            }

            Typed('a', 'b');
            h.Expect(ui.Run(() => window.Cells.Entry.Value) == "AB", "a key's character message fills a cell");
            Typed('\uD83D', '\uDE00');
            h.Expect(ui.Run(() => window.Cells.Entry.Value) == "AB" && ui.Run(() => window.Refusal).Length == 0 && ui.Faults == 0, "an emoji from Windows' emoji panel, which arrives in two halves, carries nothing and is ignored as a dash is, nothing thrown");
            Typed('\uD835', '\uDC00');
            h.Expect(ui.Run(() => window.Refusal) == SetupCopy.CodeUnused("\U0001D400") && ui.Run(() => window.Cells.Entry.Value) == "AB", "a letter beyond the first plane, in its two halves, is one character, refused by name");
            Typed('\uDC00', 'c');
            h.Expect(ui.Run(() => window.Cells.Entry.Value) == "ABC" && ui.Faults == 0, "half of a character alone is ignored, and the next key still fills its cell");
            _ = WindowMessages.Send(cells, 0x0100, 0x08, 0, 2000);
            h.Expect(ui.Run(() => window.Cells.Entry.Value) == "AB", "Backspace through Windows' own key message clears the last character");
            ui.Run(() =>
            {
                window.Activate();
                window.Cells.Focus();
            });
            Typed('c', 'd', 'e', 'f', 'g', 'h');
            h.Expect(ui.Run(() => window.Cells.Entry.Complete) && ui.Run(() => window.Cells.FocusedCell) == EnrolmentCodeEntry.Length - 1, "with the code complete and the keyboard on the cells, the last cell keeps the keyboard's stroke: the cells never show the keyboard nowhere");
            h.Expect(ui.Run(() => window.Cells.ContextMenuStrip?.Items.OfType<ToolStripMenuItem>().Select(item => item.Text).ToArray()) is ["Paste"], "a right-click in the cells offers Paste, as a text box would, for a parent copying the code from a message");
        }
        finally
        {
            ui.Run(window.Close);
        }
    }

    private static void NoticeText(Harness h)
    {
        h.Section("a notice in letters the sans lacks is set in Segoe UI, and one with Windows' line endings is not read again after a sentence (W35-S8-AC3)");

        using var ui = new InterfaceThread();
        Typefaces faces = Typefaces.ForProcess(_ => { });
        string Document(string text)
        {
            var steps = new MadeUpSteps { Kept = true, Notice = new Disclosure(6, text, false) };
            SetupWindow window = ui.Run(() => new SetupWindow(new SetupFlow(steps), _ => { }, faces, () => null, new IndicatorSettings(() => false, () => 100, () => true), () => Environment.TickCount64));
            try
            {
                if (!ui.Run(window.StartAsync).Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("the setup window did not start");
                }

                return ui.Run(() => window.FacesShown["document"].FontFamily.Name);
            }
            finally
            {
                ui.Run(window.Close);
            }
        }

        h.Expect(Document("Toesig captures this computer's screen only during a supervised school session.") == "Plus Jakarta Sans", "an English notice is in the website's sans");
        h.Expect(Document("Toesig i \u1E13o\u1E13a u vhona tshikirini tsha khomphiyutha heyi fhedzi musi hu na tshikolo, na u \u1E3Dalela \u1E71hogomelo.") == Typefaces.SystemSans, "a Tshivenda notice, whose letters with a dot or a line below the sans lacks, is in Segoe UI, never drawn as boxes");

        var crlf = new MadeUpSteps { Kept = true, Notice = new Disclosure(9, string.Join("\r\n", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60)), false) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(crlf), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1), "a notice with Windows' line endings is shown");
            ui.Run(window.ScrollToEnd);
            h.Expect(ui.Run(() => window.ActionEnabled), "and read to its end opens the accept");
            Press(ui, window);
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.NameAndRelationship && ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Hint).Length == 0, "an accept with no name says so and the notice stays read: the box hands its text back with its line endings changed, so what was given is what is compared");
        }
        finally
        {
            ui.Run(window.Close);
        }

        const string HeadingFirst = "WHAT TOESIG DOES";
        var headed = new MadeUpSteps { Kept = true, Notice = new Disclosure(10, HeadingFirst + "\n\nToesig captures this computer's screen only during a supervised school session.\n\nWHAT IT COSTS YOU\n\nAbout sixty megabytes a school day.", false) };
        SetupWindow styled = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(headed), _ => { }, faces, () => null, new IndicatorSettings(() => false, () => 100, () => false), () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => styled.Ready) ? 1 : 0, 1), "a notice with section headings is shown");
            (string Face, Color Colour) heading = ui.Run(() => Styled(styled.NoticeDocument, 0)), body = ui.Run(() => Styled(styled.NoticeDocument, HeadingFirst.Length + 2));
            h.Expect(heading.Face == "JetBrains Mono" && heading.Colour.ToArgb() == ToesigPalette.Muted.ToArgb() && body.Face == "Plus Jakarta Sans" && body.Colour.ToArgb() == ToesigPalette.Ink.ToArgb(), $"its headings are set as the Mac sets them, in the mono face and muted, and its paragraphs in the sans and ink (the heading {heading}, a paragraph {body})");

            // Windows Forms makes the box's face again for a display at another scale itself, which sets every line in it alike: the window sets
            // its headings in the mono face again, in the faces it has made again.
            int own = ui.Run(() => styled.DeviceDpi);
            ui.Run(() => ScaleChanged(styled, own * 5 / 4));
            (string Face, Color Colour) moved = ui.Run(() => Styled(styled.NoticeDocument, 0));
            ui.Run(() => ScaleChanged(styled, own));
            h.Expect(moved.Face == "JetBrains Mono", $"and moved to a display at another scale, its headings are still in the mono face ({moved.Face})");
            h.Expect(SetupWindow.IsHeading("WHAT IT COSTS YOU") && !SetupWindow.IsHeading("Toesig captures this computer's screen.") && !SetupWindow.IsHeading("2026") && !SetupWindow.IsHeading(new string('A', 81)), "a heading judged as the Mac judges one: a line of capitals, never a sentence, a line with no letters or a capital paragraph too long for a heading");
        }
        finally
        {
            ui.Run(styled.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Returning(Harness h)
    {
        h.Section("back at the code, the cells start empty: the code typed before is spent or was refused");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Notice = new Disclosure(3, "Toesig captures this computer's screen only during a supervised school session.", false) };
        SetupWindow window = ui.Run(() => new SetupWindow(new SetupFlow(steps), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 100, () => true), () => Environment.TickCount64));
        try
        {
            if (!ui.Run(window.StartAsync).Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("the setup window did not start");
            }

            Press(ui, window);
            ui.Run(() => window.Type("ABCD-EFGH"));
            steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.NotAccepted);
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Code && ui.Run(() => window.Cells.Entry.Value) == "ABCDEFGH", "a code refused keeps what was typed, so one character can be put right");
            steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.Enrolled);
            steps.Kept = true;
            Press(ui, window);
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            steps.AcceptAnswer = DeviceAnswer.Withdrawn;
            Press(ui, window);
            steps.Kept = false;
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Welcome, "a consent withdrawn takes setup back to the start");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Code && ui.Run(() => window.Cells.Entry.Value).Length == 0 && !ui.Run(() => window.ActionEnabled), "and the code's step is reached again with its cells empty, Continue closed");
        }
        finally
        {
            ui.Run(window.Close);
        }
    }

    private static void Rescaled(Harness h)
    {
        h.Section("moved to a display at another scale, setup's window and the chat panel are drawn again at that display's scale, faces and all, as Windows tells a window it has moved");

        using var ui = new InterfaceThread();
        Typefaces faces = Typefaces.ForProcess(_ => { });
        var steps = new MadeUpSteps { Kept = true, Notice = new Disclosure(11, string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 30)), false) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, faces, () => null, new IndicatorSettings(() => false, () => 100, () => false), () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1), "the window is on its step");
            int own = ui.Run(() => window.DeviceDpi), larger = own * 3 / 2;
            float before = ui.Run(() => window.FacesShown["title"].SizeInPoints), cellsBefore = ui.Run(() => window.FacesShown["cells"].SizeInPoints);
            Size smallest = ui.Run(() => window.MinimumSize);
            ui.Run(() => ScaleChanged(window, larger));
            float after = ui.Run(() => window.FacesShown["title"].SizeInPoints);
            h.Expect(Math.Abs(ui.Run(() => window.FacesShown["cells"].SizeInPoints) - (cellsBefore * larger / own)) < 0.05f && ui.Run(() => window.MinimumSize.Width) > smallest.Width * 13 / 10, "the code's cells and the window's smallest size are made again at that scale too");
            List<string> faults = ui.Run(() => LayoutFaults(window));
            h.Expect(ui.Run(() => window.DeviceDpi) == larger && Math.Abs(after - (before * larger / own)) < 0.05f, $"told it is on a display half as large again, its faces are made again half as large again, from the computer's own scale ({before} to {after} points)");
            h.Expect(faults.Count == 0, "and it is laid out again at that scale, nothing outside it or over anything else" + (faults.Count == 0 ? "" : ": " + string.Join("; ", faults.Take(3))));
            ui.Run(() => ScaleChanged(window, own));
            h.Expect(Math.Abs(ui.Run(() => window.FacesShown["title"].SizeInPoints) - before) < 0.05f && ui.Run(() => LayoutFaults(window)).Count == 0, "and moved back, it is at the computer's own scale again");
        }
        finally
        {
            ui.Run(window.Close);
        }

        // Made on a computer whose own scale is half again this display's (the person signed in at 150% and moved the window, or changed the
        // scale without signing out): laid out at this display's the moment Windows makes it.
        int display = ui.Run(() => window.DeviceDpi);
        SetupWindow opened = AtDpi(display * 3 / 2, () => ui.Run(() => new SetupWindow(new SetupFlow(new MadeUpSteps()), _ => { }, faces, () => null, new IndicatorSettings(() => false, () => 100, () => false), () => Environment.TickCount64)));
        try
        {
            float made = ui.Run(() => opened.FacesShown["title"].SizeInPoints);
            ui.Run(opened.Show);
            float shown = ui.Run(() => opened.FacesShown["title"].SizeInPoints);
            Size client = ui.Run(() => opened.ClientSize), wanted = SetupWindow.Within(new Size(640 * display / 96, 700 * display / 96), ui.Run(() => Screen.FromControl(opened).WorkingArea), ui.Run(() => opened.Size - opened.ClientSize), 320 * display / 96);
            h.Expect(Math.Abs(shown - (22.5f * display / (display * 3 / 2))) < 0.05f && client == wanted, $"a window made on a computer whose own scale is half again its display's is laid out at its display's once Windows makes it, before it is seen: its faces at {shown} points where the computer's own scale gave {made}, its size {client}");
        }
        finally
        {
            ui.Run(opened.Close);
        }

        using var panel = new WindowsChatPanel(ui, _ => true, () => null, () => faces, new IndicatorSettings(() => false, () => 100));
        panel.Present([new ChatEntry("m1", ChatAuthor.Teacher, "Ms Dube", "Please start on question 4.", false, true)], null, away: false);
        float body = panel.FacesShown()["body"].SizeInPoints;
        int panelOwn = ui.Run(() => Control.FromHandle(panel.Handle)!.DeviceDpi);
        ui.Run(() => ScaleChanged((Form)Control.FromHandle(panel.Handle)!, panelOwn * 3 / 2));
        h.Expect(Math.Abs(panel.FacesShown()["body"].SizeInPoints - (body * 1.5f)) < 0.05f && panel.QuietFits().All(fit => fit.Width >= fit.Needed), "and the chat panel, told the same, makes its faces again at that scale and fits its buttons to them");
        ui.Run(() => ScaleChanged((Form)Control.FromHandle(panel.Handle)!, panelOwn));

        // And a chat panel made on a computer whose own scale is half again its display's: drawn at its display's once Windows makes it, its
        // faces scaled once, as setup's window's are.
        using var elsewhere = new WindowsChatPanel(ui, _ => true, () => null, () => faces, new IndicatorSettings(() => false, () => 100));
        _ = AtDpi(display * 3 / 2, () =>
        {
            elsewhere.Present([new ChatEntry("m1", ChatAuthor.Teacher, "Ms Dube", "Please start on question 4.", false, true)], null, away: false);
            return 0;
        });
        // The face its scope line shows, not the panel's own record of its faces, so a face Windows Forms rescaled over it is what is read.
        float there = elsewhere.FacesShown()["scope"].SizeInPoints, here = panel.FacesShown()["scope"].SizeInPoints;
        h.Expect(Math.Abs(there - (here * display / (display * 3 / 2))) < 0.05f, $"and a chat panel made on such a computer is drawn at its display's scale once Windows makes it, the faces its words show scaled once ({there} points, where one made at the display's own scale shows {here})");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // WM_DPICHANGED as Windows sends it when a window moves to a display at another scale: the new scale in both halves of the first argument
    // and, in the second, the size Windows suggests, which is the old one grown by the displays' ratio.
    internal static void ScaleChanged(Form form, int dpi)
    {
        Rectangle bounds = form.Bounds;
        float ratio = dpi / (float)form.DeviceDpi;
        var suggested = new Rect { Left = bounds.Left, Top = bounds.Top, Right = bounds.Left + (int)(bounds.Width * ratio), Bottom = bounds.Top + (int)(bounds.Height * ratio) };
        List<Control> children = [.. Descendants(form).Where(c => c.IsHandleCreated)];
        nint memory = Marshal.AllocHGlobal(Marshal.SizeOf<Rect>());
        try
        {
            // As Windows does: each child is told before its parent (WM_DPICHANGED_BEFOREPARENT, the new scale in the first argument, which
            // Windows Forms reads first for this very purpose), then the window, then each child after (WM_DPICHANGED_AFTERPARENT).
            foreach (Control child in children)
            {
                _ = SendPointer(child.Handle, 0x02E2, dpi, 0);
            }

            Marshal.StructureToPtr(suggested, memory, fDeleteOld: false);
            _ = SendPointer(form.Handle, 0x02E0, (dpi << 16) | dpi, memory);
            foreach (Control child in children)
            {
                _ = SendPointer(child.Handle, 0x02E3, 0, 0);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control below in Descendants(child))
            {
                yield return below;
            }
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendPointer(nint window, int message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static void Paths(Harness h)
    {
        h.Section("the notice's accept opens by each way a parent reads to its end, as Windows reports it to the box: the scroll bar, Page Down and the wheel (W35-S8-AC3)");

        using var ui = new InterfaceThread();
        string text = string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60));
        var ways = new (string How, Action<nint, nint> Read)[]
        {
            ("its scroll bar dragged to the bottom", (box, over) => WindowMessages.Send(box, 0x0115, 7, 0, 2000)),
            ("Page Down, pressed until the end", (box, over) =>
            {
                for (int i = 0; i < 60; i++)
                {
                    _ = WindowMessages.Send(box, 0x0100, 0x22, 0, 2000);
                    _ = WindowMessages.Send(box, 0x0101, 0x22, 0, 2000);
                }
            }),
            ("the wheel, turned until the end", (box, over) =>
            {
                for (int i = 0; i < 120; i++)
                {
                    _ = WindowMessages.Send(box, 0x020A, -120 << 16, over, 2000);
                }
            }),
        };
        foreach ((string how, Action<nint, nint> read) in ways)
        {
            var steps = new MadeUpSteps { Kept = true, Notice = new Disclosure(20, text, false) };
            SetupWindow window = ui.Run(() =>
            {
                var made = new SetupWindow(new SetupFlow(steps), _ => { }, () => Environment.TickCount64);
                made.Show();
                return made;
            });
            try
            {
                h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && !ui.Run(() => window.ActionEnabled), $"the notice opens closed, for {how}");
                (nint box, nint over) = ui.Run(() =>
                {
                    window.NoticeDocument.Focus();
                    Point middle = window.NoticeDocument.PointToScreen(new Point(window.NoticeDocument.Width / 2, window.NoticeDocument.Height / 2));
                    return (window.NoticeDocument.Handle, (nint)((middle.Y << 16) | (middle.X & 0xFFFF)));
                });
                read(box, over);
                h.Expect(Eventually.Reaches(() => ui.Run(() => window.ActionEnabled) ? 1 : 0, 1) && ui.Run(() => window.Announced.Count(said => said == SetupCopy.AcceptAvailable)) == 1, $"{how} opens the accept, said once");
                if (how.StartsWith("its scroll bar", StringComparison.Ordinal))
                {
                    (Rectangle seenBox, Rectangle column, Rectangle seenWindow, Rectangle working) = ui.Run(window.SeenParts);
                    h.Expect(seenBox == ui.Run(() => window.NoticeDocument.RectangleToScreen(window.NoticeDocument.ClientRectangle)) && column == ui.Run(() => window.ColumnShown.RectangleToScreen(window.ColumnShown.ClientRectangle)) && seenWindow == ui.Run(() => window.RectangleToScreen(window.ClientRectangle)) && working == ui.Run(() => Screen.FromControl(window.NoticeDocument).WorkingArea), "and what the gate cuts the box to is the box, what the column shows, the window and the working area themselves, on the screen");
                }
            }
            finally
            {
                ui.Run(window.Close);
            }
        }

        h.Expect(SetupWindow.Within(new Size(960, 1050), new Rectangle(0, 0, 1366, 728), new Size(16, 39), 320) == new Size(960, 689) && SetupWindow.Within(new Size(640, 700), new Rectangle(0, 0, 1920, 1040), new Size(16, 39), 320) == new Size(640, 700) && SetupWindow.Within(new Size(640, 700), new Rectangle(0, 0, 300, 200), new Size(16, 39), 320) == new Size(320, 320), "a window larger than its display's working area, frame and all, is cut to fit it, one that fits is left alone, and none is cut below its floor");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Unmoved(Harness h)
    {
        h.Section("only the parent's own reading opens the notice's accept: never a scroll the window makes itself, a zoomed-out box or a notice the box cannot hold whole (W35-S8-AC3)");

        // The notice cleaned of what would hide or reorder it in Windows' box, and the box held to holding the whole of it.
        string nul = "First clause." + (char)0 + "Second clause.";
        h.Expect(SetupWindow.Displayable(nul) == "First clause.Second clause." && SetupWindow.Displayable("Read " + (char)0x202E + "this" + (char)0x2066 + ".") == "Read this.", "a NUL, which would end Windows' box's text where it stands, and a direction override or isolate, which would reorder what is read, are not shown");
        h.Expect(SetupWindow.Displayable("Tab" + (char)9 + "line" + (char)13 + (char)10 + "end" + (char)10) == "Tab" + (char)9 + "line" + (char)13 + (char)10 + "end" + (char)10 && SetupWindow.Displayable("a" + (char)0xD83D + (char)0xDE00 + "b" + (char)0xD835) == "a" + (char)0xD83D + (char)0xDE00 + "b", "tabs, line endings and whole characters beyond the first plane are kept, half a character dropped");
        h.Expect(SetupWindow.Whole("one" + (char)13 + (char)10 + "two", "one" + (char)10 + "two") && !SetupWindow.Whole("First clause. Second clause.", "First clause."), "a box holding the notice with its line endings changed holds it whole; one holding its first half does not");

        using var ui = new InterfaceThread();
        string prose = string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 40));
        var ending = new MadeUpSteps { Kept = true, Notice = new Disclosure(13, prose + (char)10 + (char)10 + "TOESIG DISCLOSURE, VERSION 4", false) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(ending), _ => { }, Typefaces.ForProcess(_ => { }), () => null, new IndicatorSettings(() => false, () => 100, () => false), () => Environment.TickCount64);
            made.Show();
            made.Activate();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && !ui.Run(() => window.ActionEnabled) && !ui.Run(() => window.Announced.Contains(SetupCopy.AcceptAvailable)), "a notice whose last paragraph is a heading opens closed: styling its headings, which moves the box to each, opened nothing");
            int first = ui.Run(() => window.NoticeDocument.GetCharIndexFromPosition(new Point(1, 1)));
            h.Expect(first == 0, $"and the box is put back where the parent starts reading, at the notice's first line, not at the last heading styled (character {first} at its top)");
            int own = ui.Run(() => window.DeviceDpi);
            ui.Run(() => window.NoticeDocument.Focus());
            ui.Run(() => ScaleChanged(window, own * 5 / 4));
            ui.Run(() => ScaleChanged(window, own));
            h.Expect(!ui.Run(() => window.ActionEnabled) && !ui.Run(() => window.Announced.Contains(SetupCopy.AcceptAvailable)), "moved to a display at another scale and back with the notice holding the keyboard, it stays closed and nothing is said: the faces made again moved the box, nobody read it");
            nint box = ui.Run(() => window.NoticeDocument.Handle);
            _ = WindowMessages.Send(box, 0x020A, (-120 << 16) | 0x0008, 0, 2000);
            _ = WindowMessages.Send(box, 0x020A, (-120 << 16) | 0x0008, 0, 2000);
            h.Expect(Math.Abs(ui.Run(() => window.NoticeDocument.ZoomFactor) - 1f) < 0.001f, "Ctrl with the wheel, or a touchpad's pinch, which Windows sends as that, does not zoom the notice out");
            ui.Run(() =>
            {
                window.NoticeDocument.ZoomFactor = 0.25f;
                window.NoticeDocument.SelectionStart = window.NoticeDocument.TextLength;
                window.NoticeDocument.ScrollToCaret();
            });
            h.Expect(!ui.Run(() => window.ActionEnabled), "and a box zoomed out by another program does not open it, though its end is in the strip that shows");
        }
        finally
        {
            ui.Run(window.Close);
        }

        var cut = new MadeUpSteps { Kept = true, Notice = new Disclosure(14, prose + (char)0 + " " + prose, false) };
        SetupWindow whole = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(cut), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => whole.Ready) ? 1 : 0, 1) && SetupWindow.Whole(SetupWindow.Displayable(prose + (char)0 + " " + prose), ui.Run(() => whole.NoticeDocument.Text)), "a notice with a NUL halfway, from a school's own words, is shown whole, the NUL left out");
            ui.Run(whole.ScrollToEnd);
            h.Expect(ui.Run(() => whole.ActionEnabled), "and only its real end opens the accept");
        }
        finally
        {
            ui.Run(whole.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Scrolling(Harness h)
    {
        h.Section("at a large text size on a laptop's least display the column scrolls up and down, never sideways, and a page at a time from the keyboard");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Kept = true, Notice = new Disclosure(12, string.Join(" ", Enumerable.Repeat("Toesig captures this computer's screen only during a supervised school session.", 60)), false) };

        // The least a family's laptop offers, given rather than read, with the window in it: on the display the tests run on it is wherever
        // that display puts it, and the gate reads what is inside this one.
        Rectangle laptop = new(0, 0, _displays[1].Area.Width, _displays[1].Area.Height);
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 225, () => false), () => Environment.TickCount64, () => laptop);
            made.Show();
            made.Size = made.MinimumSize;
            made.Location = laptop.Location;
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.StepShown) == SetupStep.Disclosure && ui.Run(() => window.ColumnShown.VerticalScroll.Visible), "at Windows' largest text size and the window's smallest the notice's step does not fit, and the column scrolls");
            h.Expect(!ui.Run(() => window.ColumnShown.HorizontalScroll.Visible) && ui.Run(() => window.ColumnShown.ClientSize.Height) == ui.Run(() => window.ColumnShown.Height), "the column never scrolls sideways: nothing in it is wider than it, and the sideways bar Windows Forms would show beside the upright one is off");
            (bool focused, Rectangle box, int shown) = ui.Run(() =>
            {
                (List<(Control Control, Rectangle Bounds, bool InColumn)> placed, Rectangle column, _) = window.LayoutShown();
                Rectangle frame = placed.Single(p => p.Control.Controls.OfType<RichTextBox>().Any()).Bounds;
                frame.Offset(0, window.ColumnShown.AutoScrollPosition.Y);
                return (window.NoticeDocument.Focused, frame, column.Height);
            });
            h.Expect(focused && box.Top >= 0 && box.Bottom <= shown, $"and the keyboard starts on the notice, which the column has scrolled into view ({box} in the {shown} it shows), the step's top put back first");
            nint field = ui.Run(() => window.Fields.Name.Handle);
            int Scrolled() => ui.Run(() => -window.ColumnShown.AutoScrollPosition.Y);
            ui.Run(() =>
            {
                // The keyboard on a field, where PageDown means nothing of its own, and the column back at its top.
                window.Activate();
                window.Fields.Name.Focus();
                window.ColumnShown.AutoScrollPosition = Point.Empty;
            });
            _ = WindowMessages.Send(field, 0x0100, 0x22, 0, 2000);
            int paged = Scrolled();
            _ = WindowMessages.Send(field, 0x0100, 0x21, 0, 2000);
            h.Expect(paged > 0 && Scrolled() == 0, $"PageDown from anywhere but the notice scrolls the column a page ({paged} pixels), and PageUp scrolls it back");
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            ui.Run(window.ScrollToEnd);
            ui.Run(() => window.ColumnShown.AutoScrollPosition = new Point(0, 10_000));
            int before = Scrolled();
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Browsers && before > 0 && Scrolled() == 0, $"and the next step starts at the column's top, never where the step before was scrolled to ({before} pixels down)");
        }
        finally
        {
            ui.Run(window.Close);
        }
    }

    private static void Segments(Harness h)
    {
        h.Section("the steps' segments: filled in ink up to where the parent is, and under high contrast the steps to come outlined, since there both colours are one");

        foreach ((string what, SetupColours colours) in new[] { ("the design's palette", SetupColours.Toesig), ("Windows' high contrast", SetupColours.FromSystem()) })
        {
            using var picture = new Bitmap(200, 20);
            using (Graphics g = Graphics.FromImage(picture))
            {
                g.Clear(colours.Ground);
                StepProgress.Paint(g, new Rectangle(0, 4, 136, 8), 2, 5, colours, px => px);
            }

            // Segment 0 is done and segment 4 is to come; each 24 wide with gaps of 4, so their middles are at 12 and 124, their top edges at 4.
            Color done = picture.GetPixel(12, 8), middle = picture.GetPixel(124, 8), edge = picture.GetPixel(124, 4);
            bool apart = colours.HighContrast
                ? done.ToArgb() == colours.Ink.ToArgb() && middle.ToArgb() == colours.Ground.ToArgb() && edge.ToArgb() == colours.Ink.ToArgb()
                : done.ToArgb() == colours.Ink.ToArgb() && middle.ToArgb() == colours.Hairline.ToArgb();
            h.Expect(apart, $"in {what} the steps done and the steps to come are told apart (done {done}, to come {middle}, its edge {edge})");
        }
    }

    private static void Rings(Harness h)
    {
        h.Section("the keyboard's ring on a primary button reads on any school's accent, and under high contrast in Windows' own colours");

        using var ui = new InterfaceThread();
        foreach ((string what, SetupTheme theme, bool contrast) in new[]
        {
            ("the product's coral", SetupTheme.ProductDefault, false),
            ("a navy school with white words", new SetupTheme(ToesigPalette.Parse("#1a237e")!.Value, ToesigPalette.Parse("#ffffff")!.Value, "Navy School"), false),
            ("a pale school with ink words", new SetupTheme(ToesigPalette.Parse("#ffe082")!.Value, ToesigPalette.Parse("#13110b")!.Value, "Pale School"), false),
            ("Windows' high contrast", SetupTheme.FromSystem(), true),
        })
        {
            (Color ring, Color fill) = ui.Run(() =>
            {
                using var font = Typefaces.SystemMonoFont(10.5f);
                using var button = new ToesigButton(ButtonKind.Primary, theme, font, SetupColours.For(contrast));
                return (button.FocusRing, theme.Accent);
            });
            // Under high contrast the colours are the person's own, whatever they measure, so the ring is held to being theirs, not to a ratio.
            h.Expect(contrast ? ring == SystemColors.HighlightText : ToesigPalette.Contrast(ring, fill) >= 4.5, contrast ? $"on {what} the ring is Windows' highlight text, the person's own colour for words on the highlight" : $"on {what} the ring is the button's own text colour, at {ToesigPalette.Contrast(ring, fill):0.0}:1 against the fill");
        }
    }

    // The face and colour a rich text box holds at a character, asked of the box itself: Windows Forms' own answer names a face only as one it
    // can make, and a face loaded for the process alone is not one, so it would say Microsoft Sans Serif whatever the box draws.
    private static (string Face, Color Colour) Styled(RichTextBox box, int index)
    {
        box.Select(index, 1);
        var format = new CharFormat { Size = (uint)Marshal.SizeOf<CharFormat>(), Mask = 0x20000000 | 0x40000000 };
        _ = SendCharFormat(box.Handle, 0x043A, 1, ref format);
        box.Select(0, 0);
        return (format.Face, Color.FromArgb(format.TextColour & 0xff, (format.TextColour >> 8) & 0xff, (format.TextColour >> 16) & 0xff));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern nint SendCharFormat(nint window, int message, nint which, ref CharFormat format);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CharFormat
    {
        public uint Size;
        public uint Mask;
        public uint Effects;
        public int Height;
        public int Offset;
        public int TextColour;
        public byte CharacterSet;
        public byte PitchAndFamily;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Face;
    }

    // @ac(W35-S22-AC3) @ac(W35-S22-AC4) Setup's words where the Mac's were found to differ: the preview says what it is and never whether
    // anything is being watched, and a hand-over refused while the computer still supervises names its own student, never another school.
    private static void TheMacsWords(Harness h)
    {
        h.Section("the preview and the hand-over's refusal in the Mac's words: never whether anything is being captured, never another school (W35-S22-AC3, AC4)");

        h.Equal(SetupCopy.IndicatorPreviewMarker, "Preview. This is only what the notice will look like.", "the preview's first line is the Mac's, saying what the picture is");
        h.Equal(SetupCopy.IndicatorBody, "Whenever a teacher is watching, a notice like this stays on the screen.", "@ac(W60-S5-AC3) and the step says when the notice is there, never that nothing is watched without it (D318)");
        string[] preview = [SetupCopy.IndicatorPreviewMarker, SetupCopy.IndicatorBody, SetupCopy.IndicatorPreviewFailed];
        h.Expect(!preview.Any(text => text.Contains("being captured", StringComparison.OrdinalIgnoreCase) || text.Contains("preview now", StringComparison.OrdinalIgnoreCase)), "none of the preview's words says whether anything is being captured now, which setup cannot know with the agent running");
        string refused = SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, "computer_still_supervised"));
        h.Expect(refused.Contains("the student it was set up for", StringComparison.Ordinal) && refused.Contains("The school has to release that student first", StringComparison.Ordinal), "a hand-over refused while the computer still supervises says, as the Mac does, that its own student must be released first");
        h.Expect(!refused.Contains("another school", StringComparison.Ordinal), "and never sends the parent to another school");
        string[] all = [.. preview, SetupCopy.ClosingOnceAnswered, refused, .. SetupLaunchCopy.All];
        string[] overclaims = [.. all.Where(text => Overclaim.Rule.IsMatch(text))];
        h.Expect(overclaims.Length == 0, overclaims.Length == 0 ? "and none of these words claims more than is true" : "overclaims: " + string.Join(" / ", overclaims));
    }

    // @ac(W35-S22-AC3) A preview that cannot be drawn: said in the Mac's words, and "I have seen it" tries the preview again and finishes
    // nothing until it is on the screen, as the Mac's press does (W18-S8-AC13, W18-S8-AC9).
    private static void PreviewMissing(Harness h)
    {
        h.Section("a preview that cannot be drawn is said, and 'I have seen it' tries again and finishes nothing until the notice is on the screen (W35-S22-AC3)");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Kept = true, Notice = _notice with { Accepted = true } };
        bool drawable = false;
        int tries = 0;
        long clock = 0;
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), show =>
            {
                if (!show)
                {
                    return true;
                }

                tries++;
                return drawable;
            }, null, () => null, new IndicatorSettings(() => false, () => 100), () => clock += 1000);
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.StepShown) == SetupStep.Browsers, "resumed with the notice accepted, setup is at the browsers");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && ui.Run(() => window.Problem) == SetupCopy.IndicatorPreviewFailed, "at the indicator, a preview that could not be drawn is said in the Mac's words");
            int before = tries;
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && steps.StartupWrites == 0 && tries > before && ui.Run(() => window.Problem) == SetupCopy.IndicatorPreviewFailed, "'I have seen it' pressed with nothing on the screen tries the preview again and finishes nothing: no startup entry");
            drawable = true;
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Indicator && steps.StartupWrites == 0 && ui.Run(() => window.Problem).Length == 0, "once the notice is on the screen the error goes, the parent still to say they have seen it");
            Press(ui, window);
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Done && steps.StartupWrites == 1, "and only then does 'I have seen it' finish setup");

            // At the end the window closes itself: never held, nor said, as a parent's close while the school is asked (L4 of the senior
            // review of W35's fifty-first milestone).
            bool held = false, closed = false;
            ui.Run(() =>
            {
                window.FormClosing += (_, e) => held |= e.Cancel;
                window.FormClosed += (_, _) => closed = true;
            });
            Press(ui, window);
            h.Expect(Eventually.Reaches(() => closed ? 1 : 0, 1) && !held, "and at its end the window closes itself at once, never held as a parent's close is held while the school is asked");
            h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
        }
        finally
        {
            ui.Run(() =>
            {
                if (!window.IsDisposed)
                {
                    window.Close();
                }
            });
        }
    }

    // @ac(W35-S22-AC7) Closed while the school is being asked something: held until it has answered, so a code or an agreement is never
    // spent with nothing saved (W18-S8-AC10), and said.
    private static void ClosingWhileAsked(Harness h)
    {
        h.Section("setup's window closed while the school is being asked something is held until it answers, and says so (W35-S22-AC7, as W18-S8-AC10)");

        using var ui = new InterfaceThread();
        var steps = new MadeUpSteps { Kept = true, Hold = new TaskCompletionSource<DeviceAnswer>(TaskCreationOptions.RunContinuationsAsynchronously) };
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(new SetupFlow(steps), _ => { }, () => Environment.TickCount64);
            made.Show();
            return made;
        });
        bool closed = false;
        ui.Run(() => window.FormClosed += (_, _) => closed = true);
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1) && ui.Run(() => window.StepShown) == SetupStep.Disclosure, "resumed with the notice not yet agreed, setup is at the notice");
            ui.Run(() => window.Type("Thandi Mokoena", "Mother"));
            ui.Run(window.ScrollToEnd);
            Task pressed = ui.Run(window.PressAsync);
            h.Expect(Eventually.Reaches(() => steps.Accepted.Count, 1), "the agreement is sent, and the school has not yet answered");
            ui.Run(window.Close);
            h.Expect(!ui.Run(() => window.IsDisposed) && !closed && ui.Run(() => window.Problem) == SetupCopy.ClosingOnceAnswered, "closed now, the window stays and says it closes once the school has answered");
            steps.Hold.SetResult(DeviceAnswer.Ok);
            h.Expect(pressed.Wait(TimeSpan.FromSeconds(10)) && Eventually.Reaches(() => closed ? 1 : 0, 1), "and once it has, the window closes by itself");
            h.Expect(steps.Accepted.SingleOrDefault() == ("Thandi Mokoena", "Mother", 7), "with the agreement sent once and answered, nothing lost");
        }
        finally
        {
            if (!closed)
            {
                ui.Run(window.Close);
            }
        }
    }

    // @ac(W35-S22-AC6) A launch of setup that cannot go on says so in a window as well as the log (W22-S5-AC3, W24-S7-AC4), and setup's own
    // program refuses a launch only through what says so.
    private static void Launching(Harness h)
    {
        h.Section("a launch of setup that cannot go on says so in a window and in the log, in the Mac's words where it has them; and setup refuses a launch no other way (W35-S22-AC6)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-setup-start-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "launch.json");
            var shown = new RecordingNotice();
            var lines = new List<string>();
            h.Expect(SetupStart.Configuration(["setup", "--server", "https" + "://" + "relay.example.invalid", "--code", "ABCD-EFGH"], path, shown, lines.Add) is null, "the installer's configuration refused: setup does not start");
            h.Expect(shown.Shown.SequenceEqual([(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart)]), "and the parent is told so in a window, in the Mac's words");
            h.Expect(lines.Count == 1 && lines[0].StartsWith(SetupLaunchCopy.CannotStartTitle, StringComparison.Ordinal) && !lines[0].Contains("ABCD", StringComparison.Ordinal), "with the reason in the log, never the code given by mistake");
            shown.Shown.Clear();
            h.Expect(SetupStart.Configuration(["setup"], path, shown, lines.Add) is null && shown.Shown.SequenceEqual([(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart)]), "opened with nothing and no configuration written: refused, and said in a window");
            shown.Shown.Clear();
            string pin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("a test key")));
            LaunchConfiguration? made = SetupStart.Configuration(["setup", "--server", "https" + "://" + "relay.example.invalid", "--relay", "wss" + "://" + "relay.example.invalid/ws", "--tenant", Guid.NewGuid().ToString("D"), "--pin", pin], path, shown, lines.Add);
            h.Expect(made is not null && File.Exists(path) && shown.Shown.Count == 0, "the installer's configuration usable: written, used, and nothing said");
            SetupStart.AlreadyOpen(shown, lines.Add);
            h.Expect(shown.Shown.SequenceEqual([(SetupLaunchCopy.AlreadyOpenTitle, SetupLaunchCopy.AlreadyOpen)]), "setup already open: said in a window, as well as the log");

            // Setup's program refuses a launch only through SetupStart: every early return of a refusal comes straight after a call to it.
            string[] source = File.ReadAllLines(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "SetupMode.cs"));
            int refusals = 0;
            bool everySaid = true;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i].Contains("return ConfigurationRefused;", StringComparison.Ordinal) || source[i].Contains("return AlreadyOpen;", StringComparison.Ordinal))
                {
                    refusals++;
                    everySaid &= source.Skip(Math.Max(0, i - 3)).Take(Math.Min(3, i)).Any(line => line.Contains("SetupStart.", StringComparison.Ordinal));
                }
            }

            h.Expect(refusals >= 2 && everySaid, refusals >= 2 && everySaid ? $"each of setup's {refusals} refusals of a launch comes straight after SetupStart, which says so in a window" : "a refusal of a launch that is not said in a window, in SetupMode.cs");

            // @ac(W35-S22-AC11) Setup's program hands the same verdicts to the connection's check and to its steps, so a connection it could
            // not make secure is said as one of the three things it was, never as the chain's or the network's for want of the wiring.
            string wired = string.Join("\n", source);
            h.Expect(wired.Contains("var verdicts = new HandshakeVerdicts();", StringComparison.Ordinal) && wired.Contains("AgentConnections.Handler(where, log.Write, verdicts)", StringComparison.Ordinal) && wired.Contains("branding, log.Write, verdicts);", StringComparison.Ordinal), "setup's program gives the connection's check and its steps the same verdicts (W35-S22-AC11)");
            string development = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "DevelopmentEnrolment.cs"));
            h.Expect(development.Contains("AgentConnections.Handler(where, log.Write, verdicts)", StringComparison.Ordinal) && development.Contains("log.Write, verdicts),", StringComparison.Ordinal), "and so does the development build's enrolment the live suite drives, so what a live run reads is what a parent would");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // What a launch's notice would show, kept for the test.
    private sealed class RecordingNotice : ILaunchNotice
    {
        public List<(string Title, string Message)> Shown { get; } = [];

        public void Show(string title, string message) => Shown.Add((title, message));
    }

    private static void Press(InterfaceThread ui, SetupWindow window)
    {
        Task pressed = ui.Run(window.PressAsync);
        if (!pressed.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("the setup window's action did not finish");
        }
    }

    private static bool Last(List<bool> previews)
    {
        lock (previews)
        {
            return previews.Count > 0 && previews[^1];
        }
    }

    private static bool Throws<T>(Action act)
        where T : Exception
    {
        try
        {
            act();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

#if TOESIG_DEVELOPMENT
    private static void Server(Harness h, string folder)
    {
        h.Section("setup's calls with the credential: status, the server's notice and the acceptance of the version shown (W35-S8-AC2, AC3, development build)");

        using var authority = new TestAuthority();
        string answer = "status";
        using var server = new TestHttpsServer(authority.Server, request => (request.Path, answer) switch
        {
            ("/api/device/status", "unknown") => new ServedAnswer(401, "{\"error\":\"unauthorised\"}"),
            ("/api/device/status", _) => new ServedAnswer(200, "{\"deviceId\":\"x\"}"),
            ("/api/device/disclosure", "school") => new ServedAnswer(409, "{\"error\":\"school_fields_missing\",\"message\":\"x\"}"),
            ("/api/device/disclosure", "odd") => new ServedAnswer(409, "{\"error\":\"something_new\"}"),
            ("/api/device/disclosure", "garbled") => new ServedAnswer(200, "{\"version\":\"7\",\"text\":\"x\",\"accepted\":false}"),
            ("/api/device/disclosure", _) => new ServedAnswer(200, "{\"version\":7,\"hash\":\"abc\",\"text\":\"The notice.\",\"accepted\":false}"),
            ("/api/device/consent", "stale") => new ServedAnswer(409, "{\"error\":\"stale_version\"}"),
            ("/api/device/consent", "withdrawn") => new ServedAnswer(409, "{\"error\":\"consent_withdrawn\",\"message\":\"x\"}"),
            ("/api/device/consent", "unknown") => new ServedAnswer(401, "{\"error\":\"unauthorised\"}"),
            ("/api/device/consent", "empty") => new ServedAnswer(201, ""),
            ("/api/device/consent", "other") => new ServedAnswer(201, "{\"consent\":{\"id\":\"c1\",\"acceptedAt\":\"2026-12-03T05:00:00.000Z\",\"disclosureVersion\":6}}"),
            ("/api/device/consent", _) => new ServedAnswer(201, "{\"consent\":{\"id\":\"c1\",\"acceptedAt\":\"2026-12-03T05:00:00.000Z\",\"disclosureVersion\":7}}"),
            ("/api/agent/theme", "held") => new ServedAnswer(0),
            ("/api/agent/theme", _) => new ServedAnswer(200, "{\"displayName\":\"Riverside Primary\",\"accentColour\":\"#2f6f4e\",\"foregroundColour\":\"#ffffff\",\"hasLogo\":false,\"version\":3}", ETag: "W/\"riverside-3\""),
            _ => new ServedAnswer(404),
        });
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        using var http = new HttpClient(AgentConnections.Handler(where, _ => { }, server.Connect));
        var client = new DeviceClient(where, store, http);

        h.Expect(client.StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.NoCredential && server.Requests.Count == 0, "with no credential kept, nothing is asked");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);
        h.Expect(client.StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.Ok, "a known computer's status is read");
        h.Expect(server.Requests[^1].Headers.TryGetValue("Authorization", out string? auth) && auth == "Bearer " + Base64Url.EncodeToString(secret), "with the credential kept, as a bearer");
        answer = "unknown";
        h.Expect(client.StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.Unknown, "a credential the server does not know is told apart, so setup starts again");

        answer = "status";
        (DeviceAnswer read, Disclosure? notice) = client.DisclosureAsync().GetAwaiter().GetResult();
        h.Expect(read == DeviceAnswer.Ok && notice == new Disclosure(7, "The notice.", false), "the server's current notice is read: its version, its text and whether it is accepted");
        answer = "school";
        h.Expect(client.DisclosureAsync().GetAwaiter().GetResult() is (DeviceAnswer.SchoolNotReady, null), "a school whose half is missing is told apart");
        answer = "odd";
        h.Expect(client.DisclosureAsync().GetAwaiter().GetResult() is (DeviceAnswer.Failed, null), "a conflict the server names otherwise is not taken for the school's half missing");
        answer = "garbled";
        h.Expect(client.DisclosureAsync().GetAwaiter().GetResult() is (DeviceAnswer.Failed, null), "and a notice not as the protocol says is never shown");

        answer = "status";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Ok, "an acceptance of the version shown is recorded");
        ServedRequest sent = server.Requests[^1];
        using (JsonDocument body = JsonDocument.Parse(sent.Body))
        {
            h.Expect(sent.Method == "POST" && body.RootElement.GetProperty("acceptedByName").GetString() == "Thandi Mokoena" && body.RootElement.GetProperty("acceptedByRelationship").GetString() == "Mother" && body.RootElement.GetProperty("disclosureVersion").GetInt32() == 7, "sent as the server takes it: the name, the relationship and the version shown");
        }

        answer = "stale";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Stale, "a version no longer current is told apart, so the notice is read again");
        answer = "withdrawn";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Withdrawn, "a consent withdrawn is told apart, so the parent is told a new code is needed");
        answer = "unknown";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Unknown, "a credential the server does not know, at the acceptance, is told apart too");
        answer = "empty";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Failed, "a 201 that records nothing is not taken as an acceptance");
        answer = "other";
        h.Expect(client.AcceptAsync("Thandi Mokoena", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Failed, "an answer recording another version is not taken as this acceptance");
        int before = server.Requests.Count;
        h.Expect(client.AcceptAsync("   ", "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Failed && client.AcceptAsync(new string('n', 201), "Mother", 7).GetAwaiter().GetResult() == DeviceAnswer.Failed && server.Requests.Count == before, "and a name empty or longer than the server takes is never sent");

        h.Section("setup asks the school for its branding with the credential just kept, keeps it where the window and the indicator read it, and waits three seconds at most (ADR-0086 decision 6, development build)");
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            var branding = new SetupBranding(Path.Combine(folder, "branding"));
            // The school setup was given, as an installer names it: the branding is that school's from the start (W50-S8).
            var steps = new WindowsSetupSteps(where, store, http, "0.1.0", folder, Path.Combine(folder, "native"), root, Path.Combine(folder, "launch.json"), branding, _ => { });
            answer = "status";
            steps.RefreshBrandingAsync().GetAwaiter().GetResult();
            h.Expect(branding.Read() is { DisplayName: "Riverside Primary", AccentColour: "#2f6f4e", ForegroundColour: "#ffffff" } && server.Requests[^1].Path == "/api/agent/theme", "the school's branding is fetched with the credential and kept in the cache the window reads after the code");
            h.Expect(SetupTheme.For(SetupStep.Disclosure, branding.Read) == new SetupTheme(ToesigPalette.Parse("#2f6f4e")!.Value, ToesigPalette.Parse("#ffffff")!.Value, "Riverside Primary"), "so the step after the code wears the school's colours, on a first install as on any other");
            answer = "held";
            var waited = Stopwatch.StartNew();
            steps.RefreshBrandingAsync().GetAwaiter().GetResult();
            h.Expect(waited.Elapsed < TimeSpan.FromSeconds(8) && waited.Elapsed >= TimeSpan.FromSeconds(2.5) && branding.Read() is { DisplayName: "Riverside Primary" }, $"a school that does not answer is given up after three seconds, cancelled rather than left to write later, and the branding kept stays ({waited.Elapsed.TotalSeconds:0.0} seconds)");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
        }
    }
#endif

    private static bool Throws(Action act)
    {
        try
        {
            act();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private sealed class MadeUpSteps : ISetupSteps
    {
        public bool FindsServer { get; init; }

        public bool Kept { get; set; }

        public DeviceAnswer Status { get; set; } = DeviceAnswer.Ok;

        public Disclosure? Notice { get; set; } = _notice;

        public DeviceAnswer NoticeAnswer { get; set; } = DeviceAnswer.Ok;

        public DeviceAnswer AcceptAnswer { get; set; } = DeviceAnswer.Ok;

        public EnrolmentResult Enrolment { get; set; } = new(EnrolmentOutcome.Enrolled);

        public List<(string Name, string Relationship, int Version)> Accepted { get; } = [];

        public TaskCompletionSource<DeviceAnswer>? Hold { get; set; }

        public int StartupWrites { get; private set; }

        public bool StartupFails { get; set; }

        public int DisclosureReads { get; private set; }

        public int CredentialReads { get; private set; }

        public bool CredentialKept()
        {
            CredentialReads++;
            return Kept;
        }

        public Task<EnrolmentResult> RedeemAsync(string code) => Enrolment is null ? throw new InvalidOperationException("the test's enrolment throws") : Task.FromResult(Enrolment);

        public TaskCompletionSource<DeviceAnswer>? StatusHold { get; set; }

        public int BrandingAsks { get; private set; }

        public bool BrandingThrows { get; set; }

        public Task<DeviceAnswer> StatusAsync() => StatusHold?.Task ?? Task.FromResult(Status);

        public Task RefreshBrandingAsync()
        {
            BrandingAsks++;
            return BrandingThrows ? throw new HttpRequestException("the test's branding refuses") : Task.CompletedTask;
        }

        public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync()
        {
            DisclosureReads++;
            return Task.FromResult(Notice is null ? (NoticeAnswer, (Disclosure?)null) : (DeviceAnswer.Ok, Notice));
        }

        public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version)
        {
            Accepted.Add((name, relationship, version));
            if (AcceptAnswer == DeviceAnswer.Ok && Notice is not null)
            {
                Notice = Notice with { Accepted = true };
            }

            return Hold?.Task ?? Task.FromResult(AcceptAnswer);
        }

        public IReadOnlyList<BrowserCoverage> AddToBrowsers() => [new("Google Chrome", true, true), new("Microsoft Edge", true, true), new("Firefox", true, true), new("Tor Browser", false, false)];

        public int Forgotten { get; private set; }

        public void ForgetCredential()
        {
            Forgotten++;
            Kept = false;
        }

        public void KeepConfiguration()
        {
        }

        public void WriteStartupEntry()
        {
            if (StartupFails)
            {
                throw new UnauthorizedAccessException("the test's startup entry refuses");
            }

            StartupWrites++;
        }
    }
}
