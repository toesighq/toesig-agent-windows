using System.Buffers.Text;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;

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

    public static void Run(Harness h)
    {
        Flow(h);
        Resume(h);
        Copy(h);
        Startup(h);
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
        h.Expect(late.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.StartAgain && late.Step == SetupStep.Welcome && revoked.StartupWrites == 0, "a computer the server no longer knows, found at the very end, takes setup back to the start to enter a code, not told to with no code to enter");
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
        var forgotten = new SetupFlow(new MadeUpSteps { Kept = true, Status = DeviceAnswer.Unknown });
        h.Expect(forgotten.ResumeAsync().GetAwaiter().GetResult() is null && forgotten.Step == SetupStep.Welcome, "a credential the server does not know: the welcome, to enter a code again");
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

        public Task<EnrolmentResult> RedeemAsync(string code) => Task.FromResult(Enrolment);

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
