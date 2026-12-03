using System.Buffers.Text;
using System.Drawing;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S8-AC1) @ac(W35-S8-AC2) @ac(W35-S8-AC3) @ac(W35-S8-AC4) Setup (ADR-0012, ADR-0022, ADR-0072, as the macOS agent's SetupFlow):
/// the code, the disclosure straight after it, the browsers, the indicator, and the startup entry written last, only once the credential is
/// read again and the server says again the disclosure is accepted; reopened, it asks the credential and the server where it is, storing
/// nothing; the disclosure is the server's current one, accepted only once read to its end, with the version shown; Firefox named as a
/// browser Toesig cannot see. The startup entry is written to a test's own key, never the user's Run key; the calls go to a server inside
/// the test (development build).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SetupTests
{
    private static readonly Disclosure _notice = new(7, "Toesig captures this computer's screen only during a supervised school session.", false);

    // The parts of setup's window set in each of the website's two faces (design-system.md section 3).
    private static readonly string[] _sansParts = ["title", "lede", "field", "hint", "notice"];
    private static readonly string[] _monoParts = ["eyebrow", "field label", "action", "cells", "wordmark"];

    public static void Run(Harness h)
    {
        Flow(h);
        Resume(h);
        Copy(h);
        Startup(h);
        Window(h);
        Look(h);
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
        h.Expect(refused is not null && refused.Contains("not accepted", StringComparison.Ordinal) && flow.Step == SetupStep.Code, "a code not accepted is said, and setup stays at the code");
        steps.Enrolment = new EnrolmentResult(EnrolmentOutcome.Enrolled);
        steps.Kept = true;
        h.Expect(flow.SubmitCodeAsync("ABCD-EFGH").GetAwaiter().GetResult() is null && flow.Step == SetupStep.Disclosure && flow.Shown == _notice, "an accepted code goes straight to the disclosure, the server's own, read now");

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
        h.Expect(flow.Browsers.Any(b => b.Name == "Firefox" && !b.Supported), "the browsers step says which browsers it covers");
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
        var unread = new SetupFlow(new MadeUpSteps { Kept = true, Notice = _notice });
        h.Expect(unread.ResumeAsync().GetAwaiter().GetResult() is null && unread.Step == SetupStep.Disclosure && unread.Shown == _notice, "known, the notice not accepted: the notice");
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
        h.Section("what setup says: Firefox named plainly, and every refusal its own sentence (W35-S8-AC4, W35-S3-AC4)");

        h.Expect(SetupCopy.BrowsersBody.Contains("Microsoft Edge", StringComparison.Ordinal) && SetupCopy.BrowsersBody.Contains("Google Chrome", StringComparison.Ordinal), "the browser step names Edge and Chrome");
        h.Expect(SetupCopy.Firefox.Contains("cannot be added to Firefox", StringComparison.Ordinal) && SetupCopy.Firefox.Contains("cannot see its tabs", StringComparison.Ordinal) && SetupCopy.Firefox.Contains("teacher is told", StringComparison.Ordinal), "and says plainly that Toesig cannot see Firefox, and that the teacher is told");
        h.Expect(SetupCopy.NotAdded([new("Microsoft Edge", true, true), new("Google Chrome", true, false), new("Firefox", false, false)]) is { } missed && missed.Contains("not added to Google Chrome", StringComparison.Ordinal) && !missed.Contains("Firefox", StringComparison.Ordinal), "a supported browser not reached is named as such, apart from the one that cannot be");
        h.Expect(SetupCopy.NotAdded([new("Microsoft Edge", true, true)]) is null, "and nothing is said when every one was");
        string[] refusals = [.. EnrolmentClient.ToldApart.Select(reason => SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, reason)))];
        h.Expect(refusals.Distinct().Count() == EnrolmentClient.ToldApart.Count && !refusals.Contains(SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.Refused, "something_new"))), "each refusal the server tells apart reaches the parent as a sentence of its own");
        string[] all = [SetupCopy.WelcomeBody, SetupCopy.DisclosureBody, SetupCopy.BrowsersBody, SetupCopy.Firefox, SetupCopy.IndicatorBody, SetupCopy.DoneBody, .. refusals, .. Enum.GetValues<DeviceAnswer>().Select(SetupCopy.ForAnswer)];
        h.Expect(!all.Any(text => text.Contains('\u2014', StringComparison.Ordinal) || text.Contains("cannot be evaded", StringComparison.OrdinalIgnoreCase) || text.Contains("tamper", StringComparison.OrdinalIgnoreCase)), "no dash the house style forbids, and no promise that Toesig cannot be evaded");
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
        SetupWindow window = ui.Run(() =>
        {
            var made = new SetupWindow(flow, show =>
            {
                lock (previews)
                {
                    previews.Add(show);
                }
            });
            made.Show();
            return made;
        });
        try
        {
            h.Expect(Eventually.Reaches(() => ui.Run(() => window.Ready) ? 1 : 0, 1), "it opens at once and asks the school where setup is from there");
            h.Expect(ui.Run(() => window.StepShown) == SetupStep.Welcome && ui.Run(() => window.ActionText) == "Begin", "it opens at the welcome");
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
            h.Expect(ui.Run(() => window.BrowsersText).Contains("Microsoft Edge: ready for Toesig's extension", StringComparison.Ordinal) && ui.Run(() => window.BrowsersText).Contains(SetupCopy.Firefox, StringComparison.Ordinal), "the browsers step says which browsers have Toesig, and that it cannot be added to Firefox");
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
            var made = new SetupWindow(new SetupFlow(offline), _ => { });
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
            var steps = new WindowsSetupSteps(where, store, http, "0.1.0", folder, Path.Combine(folder, "native"), root, _ => { });
            h.Expect(!steps.CredentialKept(), "no credential is kept before the code");
            store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
            h.Expect(steps.CredentialKept(), "one saved is read as kept");
            steps.ForgetCredential();
            h.Expect(!steps.CredentialKept() && !File.Exists(store.Path), "and one the server no longer knows is forgotten, so a new code can be entered");
            IReadOnlyList<BrowserCoverage> none = steps.AddToBrowsers();
            h.Expect(none.All(b => !b.Added) && none.Any(b => b.Name == "Firefox" && !b.Supported), "with no bridge installed, no browser is reached, and that is what is said");
            h.Expect(Throws<IOException>(steps.WriteStartupEntry) && StartupEntry.Read(root) is null, "with no supervisor installed, nothing is set to start, and setup says so");

            File.WriteAllBytes(Path.Combine(folder, "Toesig.Bridge.exe"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(folder, "Toesig.Supervisor.exe"), [0x4D, 0x5A]);
            IReadOnlyList<BrowserCoverage> added = steps.AddToBrowsers();
            h.Expect(added.Where(b => b.Supported).All(b => b.Added) && added.Count(b => b.Supported) == 3 && NativeMessagingRegistration.Browsers.All(b => root.OpenSubKey(b.Key) is not null), "installed, the bridge is registered under this user's own keys for Chrome, Edge and Brave, each reported");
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
            h.Expect(ui.Run(() => window.ThemeShown) == SetupTheme.ProductDefault, "before the code it wears the product's coral and ink, whatever an earlier install left in the cache");
            (bool readable, bool accentIsText, int measured) = Audit(window);
            h.Expect(readable && !accentIsText && measured >= 5, $"every word on the welcome reads at 4.5:1 or more against what it is drawn on, and none is in the accent ({measured} measured, W16-S2-AC3)");
            h.Expect(ui.Run(() => ToesigPalette.Contrast(window.ColoursShown.Edge, window.ColoursShown.Ground) >= 3 && ToesigPalette.Contrast(window.ColoursShown.Edge, window.ColoursShown.Sunken) >= 3), "a field's edge, which is the control, reads at 3:1 on the page and on its own ground (WCAG 1.4.11)");
            Press(ui, window);
            h.Expect(ui.Run(() => window.Eyebrow) == ("STEP 2 OF 5  //  ENROLMENT CODE", "Step 2 of 5, Enrolment code"), "the eyebrow says where the parent is in capitals, and Narrator hears it in words, without the separator");
            h.Expect(!ui.Run(() => window.ActionEnabled), "the code is eight cells, and Continue stays closed while any is empty (W18-S4-AC6)");
            ui.Run(() => window.Cells.TypeText("abc0"));
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.CodeExcluded && ui.Run(() => window.ProblemKind) == NoticeKind.Error && ui.Run(() => window.Cells.Entry.Value) == "ABC", "a character a code never has is refused and said as a mistake, and the others kept");
            ui.Run(() => window.Cells.TypeText("defgh"));
            h.Expect(ui.Run(() => window.ActionEnabled) && ui.Run(() => window.Problem).Length == 0, "typing on to a whole code opens Continue, and the refusal goes");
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

        public Task<DeviceAnswer> StatusAsync() => Task.FromResult(Status);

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

        public IReadOnlyList<BrowserCoverage> AddToBrowsers() => [new("Microsoft Edge", true, true), new("Google Chrome", true, true), new("Firefox", false, false)];

        public int Forgotten { get; private set; }

        public void ForgetCredential()
        {
            Forgotten++;
            Kept = false;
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
