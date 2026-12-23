using System.Buffers.Text;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W50-S8-AC1) @ac(W50-S8-AC2) The enrolment code decides the school on Windows (D149, the Windows half of W43-S1, as the Mac's
/// SetupAssembly): setup and install take the school as optional; the school the server names when the code is redeemed is the one the
/// computer is set up for, written into the agent's configuration before the credential is kept and so before the agent first runs; a
/// school the installer named that differs is replaced by the code's, which the log says; and with no school from the server and none
/// given, setup is refused in words a parent can act on and nothing is kept. What passes a school keeps working, and the configuration
/// the agent reads at its start always names one: setup keeps what the installer gave it in a record of its own. The server is a test's
/// own under the reserved name; nothing here touches the agent's real folders or the user's real registry keys.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SchoolFromCodeTests
{
    // Made up: the school an installer named, the school a code belongs to and a school the server names later.
    private static readonly Guid _installers = Guid.Parse("0b6f1c2e-4d3a-4f5b-8c7d-9e0f1a2b3c4d");
    private static readonly Guid _codes = Guid.Parse("7e8d9c0b-1a2f-4e3d-9c4b-5a6f7e8d9c0b");
    private static readonly Guid _moved = Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e6f");
    private static readonly string _pin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("a test key")));
    private static readonly string _otherPin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("another test key")));
    private static readonly string _server = "https" + "://" + "relay.example.invalid";
    private static readonly string _relay = "wss" + "://" + "relay.example.invalid/ws";

    public static void Run(Harness h)
    {
        Arguments(h);
        Deciding(h);
        Words(h);
        Flow(h);
        Installing(h);
        string folder = Path.Combine(Path.GetTempPath(), "toesig-school-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            AgentsOwn(h, folder);
            Starting(h, folder);
#if TOESIG_DEVELOPMENT
            Redeeming(h, folder);
            OnWindows(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // @ac(W50-S8-AC1) The school is optional on setup's command line, as it is on the Mac's (TOESIG_TENANT_ID, W43-S1); the server, the
    // relay and the pins are not, and are held to every rule they were.
    private static void Arguments(Harness h)
    {
        h.Section("setup's command line: the school optional, as the Mac's setup command; the server, the relay and a pin still required (W50-S8-AC1)");

        LaunchConfigurationResult? none = SetupArguments.Parse(["setup", "--server", _server, "--relay", _relay, "--pin", _pin]);
        h.Expect(none is { Configuration.NamedTenant: null, Problems.Count: 0 }, "with no school named, the installer's server, relay and pin are taken, and no school is made up");
        h.Expect(SetupArguments.Parse(["setup", "--server", _server, "--relay", _relay, "--tenant", _installers.ToString("D"), "--pin", _pin])?.Configuration?.NamedTenant == _installers, "a school named is kept as the installer's, for the code to confirm or replace");
        h.Expect(
            Refused(["setup", "--server", _server, "--relay", _relay, "--tenant", "", "--pin", _pin])
            && Refused(["setup", "--server", _server, "--relay", _relay, "--tenant", "a-school", "--pin", _pin])
            && Refused(["setup", "--server", _server, "--relay", _relay, "--tenant", Guid.Empty.ToString("D"), "--pin", _pin])
            && Refused(["setup", "--server", _server, "--relay", _relay, "--tenant", _installers.ToString("N"), "--pin", _pin]),
            "but one that is named is still a UUID: empty, a name, the nil UUID or another UUID format is refused, as before");
        h.Expect(
            Refused(["setup", "--server", _server, "--relay", _relay])
            && Refused(["setup", "--relay", _relay, "--pin", _pin])
            && Refused(["setup", "--server", _server, "--pin", _pin]),
            "and the school's server, its relay and a pin are still required: none of them is left to the code");
#if !TOESIG_DEVELOPMENT
        h.Expect(
            Refused(["setup", "--server", "http" + "://" + "relay.example.invalid", "--relay", _relay, "--pin", _pin])
            && Refused(["setup", "--server", _server, "--relay", "ws" + "://" + "relay.example.invalid/ws", "--pin", _pin]),
            "a release build still refuses a plain server or relay, with or without a school");
#endif
    }

    // @ac(W50-S8-AC1) Whose school this computer joins, as the Mac's SetupAssembly.school: the code's, whatever setup was given, with a
    // difference said in the log; the installer's only when the server names none (a server before W43); and none at all with neither.
    private static void Deciding(Harness h)
    {
        h.Section("the school this computer joins: the code's, whatever setup was given; the installer's only when the server names none (W50-S8-AC1)");

        var said = new List<string>();
        h.Equal(EnrolmentClient.School(_codes, _installers, said.Add), _codes, "the code's school wins over the one setup was given");
        h.Expect(said.Count == 1 && said[0].Contains(_installers.ToString("D"), StringComparison.Ordinal) && said[0].Contains(_codes.ToString("D"), StringComparison.Ordinal) && said[0].Contains("joins the code's school", StringComparison.Ordinal), "and the difference is said in the log, in the Mac's words, never resolved in silence");
        said.Clear();
        h.Expect(EnrolmentClient.School(_codes, null, said.Add) == _codes && EnrolmentClient.School(_codes, _codes, said.Add) == _codes && said.Count == 0, "setup given no school, or the same one, joins the code's with nothing to say");
        h.Expect(EnrolmentClient.School(null, _installers, said.Add) == _installers && said.Count == 1 && said[0].Contains("did not say which school", StringComparison.Ordinal), "a server that names none, one from before W43, leaves the school setup was given, and the log says so");
        said.Clear();
        h.Expect(EnrolmentClient.School(null, null, said.Add) is null, "and with neither there is none");

        h.Section("the school in the server's answer, read strictly, never refusing the answer for it (W50-S8-AC1)");

        Guid device = Guid.NewGuid();
        string credential = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        byte[] Answer(string? school) =>
            Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{device}\",{(school is null ? "" : $"\"tenantId\":{school},")}\"credential\":\"{credential}\",\"reEnrolled\":false}}");
        h.Expect(EnrolmentClient.TryReadAnswer(Answer($"\"{_codes:D}\""), out Guid id, out _, out _, out Guid? named, out bool unread) && id == device && named == _codes && !unread, "the code's school as the server writes it, a UUID with hyphens, is read with the device and the credential");
        h.Expect(EnrolmentClient.TryReadAnswer(Answer(null), out _, out _, out _, out named, out unread) && named is null && !unread, "an answer that names no school, as a server before W43 gives it, is read with none");
        h.Expect(EnrolmentClient.TryReadAnswer(Answer("null"), out _, out _, out _, out named, out unread) && named is null && !unread, "and so is one that names null");
        h.Expect(EnrolmentClient.TryReadAnswer(Answer("\"a-school\""), out _, out _, out _, out named, out unread) && named is null && unread, "a school that is not a UUID is no school, told apart for the log");
        bool otherForms = EnrolmentClient.TryReadAnswer(Answer($"\"{_codes:N}\""), out _, out _, out _, out Guid? braced, out bool bracedUnread) && braced is null && bracedUnread
            && EnrolmentClient.TryReadAnswer(Answer($"\"{Guid.Empty:D}\""), out _, out _, out _, out Guid? nil, out bool nilUnread) && nil is null && nilUnread
            && EnrolmentClient.TryReadAnswer(Answer("5"), out _, out _, out _, out Guid? number, out bool numberUnread) && number is null && numberUnread;
        h.Expect(otherForms, "and so is one in another UUID format, the nil UUID or a number");
        h.Expect(EnrolmentClient.TryReadAnswer(Answer($"\"{_codes:D}\""), out Guid again, out _, out _) && again == device, "while the answer is still read as before where the school is not asked for");
    }

    // @ac(W50-S8-AC1) The refusal when neither the server nor setup names the school, in words a parent can act on: the Mac's sentence for
    // a setup that could not finish once its code was accepted (launchAgentFailed), then the school, never trying the used code again.
    private static void Words(Harness h)
    {
        h.Section("the parent's words when no school is named: the Mac's, then what to do (W50-S8-AC1)");

        string said = SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.NoSchool));
        h.Equal(said, SetupCopy.NoSchool, "the refusal is a sentence of its own");
        h.Expect(said.StartsWith("Your code was accepted, but Toesig could not finish installing itself on this computer, so it is not running yet.", StringComparison.Ordinal), "opening with the Mac's words for a setup that could not finish once its code was accepted");
        h.Expect(said.Contains("Please tell the school and show them this message.", StringComparison.Ordinal) && said.Contains("new one", StringComparison.Ordinal), "and sending the parent to the school, with the message, for a new code");
        h.Expect(!said.Contains("try again", StringComparison.OrdinalIgnoreCase) && !said.Contains("Press", StringComparison.Ordinal) && !said.Contains(SetupCopy.NothingSetUpYet, StringComparison.Ordinal), "never to try the used code again, and never saying nothing has been set up: the school's server took the code");
        string[] others = [.. Enum.GetValues<EnrolmentOutcome>().Where(outcome => outcome != EnrolmentOutcome.NoSchool).Select(outcome => SetupCopy.ForEnrolment(new EnrolmentResult(outcome)))];
        h.Expect(!others.Contains(said), "and no other outcome says it");
        h.Expect(!Overclaim.Rule.IsMatch(said) && !said.Contains((char)0x2014, StringComparison.Ordinal) && !said.Contains((char)0x2013, StringComparison.Ordinal), "claiming nothing more than is true, with no dash the house style forbids");
    }

    // @ac(W50-S8-AC2) The startup entry is what makes the agent run at sign-in, so the configuration it reads is made to name its school
    // first, and nothing is set to start when it cannot be.
    private static void Flow(Harness h)
    {
        h.Section("setup keeps the agent's configuration before the startup entry, and sets nothing to start without it (W50-S8-AC2)");

        var steps = new OrderSteps { ConfigurationFails = true };
        var flow = new SetupFlow(steps);
        _ = flow.ResumeAsync().GetAwaiter().GetResult();
        flow.BrowsersDone();
        h.Expect(flow.Step == SetupStep.Indicator, "a computer enrolled and agreed to comes to the indicator");
        h.Expect(flow.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() == SetupCopy.StartupNotWritten && flow.Step == SetupStep.Indicator, "the agent's configuration not kept: said, and setup stays at the indicator");
        h.Expect(steps.Calls.SequenceEqual(["configuration"]), "and nothing is set to start");
        steps.ConfigurationFails = false;
        h.Expect(flow.ConfirmIndicatorAsync(seen: true).GetAwaiter().GetResult() is null && flow.Step == SetupStep.Done, "kept: setup is done");
        h.Expect(steps.Calls.SequenceEqual(["configuration", "configuration", "startup"]), "the agent's configuration kept first, then the startup entry written, last");
    }

    // @ac(W50-S8-AC1) Install takes the school as optional because setup does: it hands setup every argument after its own first word,
    // unread. It cannot run in a test (it installs for the signed-in user), so its source is read.
    private static void Installing(Harness h)
    {
        h.Section("install hands setup its arguments unread, so it takes the school as optional as setup does (W50-S8-AC1)");

        string source = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "InstallMode.cs"));
        h.Expect(source.Contains("foreach (string given in args.Skip(1))", StringComparison.Ordinal) && source.Contains("setup.ArgumentList.Add(given);", StringComparison.Ordinal), "every argument after install's first word goes to setup as it was given");
        h.Expect(!source.Contains("--tenant", StringComparison.Ordinal) && !source.Contains("SetupArguments", StringComparison.Ordinal), "and install reads none of them itself, so it asks for no school of its own");
    }

    // @ac(W50-S8-AC2) The configuration the agent reads at its start always names a school: nothing writes the agent's file naming none,
    // and its reader refuses one without one. Setup's own record of what the installer gave it may name none.
    private static void AgentsOwn(Harness h, string folder)
    {
        h.Section("the agent's own configuration always names a school; setup's record of the installer's may name none (W50-S8-AC2)");

        LaunchConfiguration? setup = LaunchConfiguration.CreateForSetup(_server, _relay, null, [_pin], null).Configuration;
        h.Expect(setup is { NamedTenant: null }, "setup's configuration may name no school");
        h.Expect(LaunchConfiguration.Create(_server, _relay, null, [_pin], null).Configuration is null, "while the agent's is refused without one, as it always was");
        if (setup is null)
        {
            return;
        }

        h.Expect(Throws<InvalidOperationException>(() => _ = setup.Tenant), "and asking setup's for the school the agent runs as is a mistake said by an exception, never a school made up");
        LaunchConfiguration joined = setup.WithTenant(_codes);
        h.Expect(joined.NamedTenant == _codes && joined.Server == setup.Server && joined.Relay == setup.Relay && joined.Pins.SequenceEqual(setup.Pins) && joined.TrustAnchor == setup.TrustAnchor, "named for a school, it is the same server, relay and pins, for that school");
        h.Expect(joined == LaunchConfiguration.Create(_server, _relay, _codes.ToString("D"), [_pin], null).Configuration && joined != setup, "equal to the agent's configuration made with that school, and not to setup's, which names none");
        h.Expect(Throws<ArgumentException>(() => setup.WithTenant(Guid.Empty)), "and the nil UUID names no school");

        string launch = Path.Combine(folder, "own", "launch.json");
        h.Expect(Throws<ArgumentException>(() => LaunchConfigurationFile.Write(launch, setup)) && !File.Exists(launch), "the agent's file is never written naming no school: refused, and nothing written");
        string record = LaunchConfigurationFile.SetupPathBeside(launch);
        h.Equal(record, Path.Combine(folder, "own", "setup.json"), "setup's record of the installer's configuration is setup.json, beside the agent's");
        LaunchConfigurationFile.WriteForSetup(record, setup);
        h.Expect(LaunchConfigurationFile.ReadForSetup(record).Configuration == setup, "it keeps the installer's values naming no school, and reads them back");
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(record)))
        {
            string keys = string.Join(',', document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            h.Equal(keys, "pins,relay,server,version", "holding the values and its version, no school made up and nothing else");
        }

        h.Expect(LaunchConfigurationFile.Read(record).Configuration is null, "while the agent's own reader refuses a file that names no school");
        LaunchConfigurationFile.WriteForSetup(record, joined);
        h.Expect(LaunchConfigurationFile.ReadForSetup(record).Configuration == joined, "and setup's record keeps a school when the installer named one");
    }

    // @ac(W50-S8-AC1) @ac(W50-S8-AC2) Setup's start: the installer's configuration kept in setup's own record, school or none; the agent's
    // written at the start only when a school is known (the one its code decided, else the installer's, as before W50); an update by hand
    // reaches the agent's at once and never takes its school away or moves it to another.
    private static void Starting(Harness h, string folder)
    {
        h.Section("setup's start: the installer's configuration kept apart, and the agent's written only naming a school (W50-S8-AC1, AC2)");

        var notice = new Notices();
        var lines = new List<string>();
        string[] noSchool = ["setup", "--server", _server, "--relay", _relay, "--pin", _pin];
        string first = Path.Combine(folder, "first", "launch.json");
        LaunchConfiguration? started = SetupStart.Configuration(noSchool, first, notice, lines.Add);
        h.Expect(started is { NamedTenant: null } && notice.Shown.Count == 0, "the installer's configuration naming no school starts setup, and nothing is said");
        h.Expect(File.Exists(LaunchConfigurationFile.SetupPathBeside(first)) && !File.Exists(first), "kept in setup's own record; the agent's is not written, since no school is known until the code is redeemed");
        h.Expect(started is not null && SetupStart.Configuration(["setup"], first, notice, lines.Add) == started && notice.Shown.Count == 0, "reopened with nothing, setup finds the installer's configuration again, still naming no school");

        string named = Path.Combine(folder, "named", "launch.json");
        LaunchConfiguration? given = SetupStart.Configuration([.. noSchool, "--tenant", _installers.ToString("D")], named, notice, lines.Add);
        h.Expect(given?.NamedTenant == _installers && LaunchConfigurationFile.Read(named).Configuration?.NamedTenant == _installers, "a school named is written into the agent's configuration at the start, as before, for the code to replace once it is redeemed");

        // An update by hand (the in-person runbook, section 6): install again, the computer already set up for the school its code decided.
        string update = Path.Combine(folder, "update", "launch.json");
        LaunchConfiguration kept = LaunchConfiguration.Create(_server, _relay, _codes.ToString("D"), [_pin], null).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
        LaunchConfigurationFile.Write(update, kept);
        lines.Clear();
        _ = SetupStart.Configuration(["setup", "--server", _server, "--relay", _relay, "--tenant", _installers.ToString("D"), "--pin", _otherPin], update, notice, lines.Add);
        LaunchConfiguration? after = LaunchConfigurationFile.Read(update).Configuration;
        h.Expect(after?.NamedTenant == _codes && after.Pins.SequenceEqual([_otherPin]), "the agent's configuration already kept takes the installer's new pin at once and keeps the school its code decided, not the one the installer named");
        h.Expect(lines.Any(line => line.Contains(_codes.ToString("D"), StringComparison.Ordinal) && line.Contains(_installers.ToString("D"), StringComparison.Ordinal)), "and the log says which it kept");
        _ = SetupStart.Configuration(noSchool, update, notice, lines.Add);
        after = LaunchConfigurationFile.Read(update).Configuration;
        h.Expect(after?.NamedTenant == _codes && after.Pins.SequenceEqual([_pin]), "and an update that names no school never takes the agent's school away");

        // A computer set up before setup kept a record of its own: the agent's configuration was its only one.
        string older = Path.Combine(folder, "older", "launch.json");
        LaunchConfigurationFile.Write(older, kept);
        h.Expect(SetupStart.Configuration(["setup"], older, notice, lines.Add) == kept && notice.Shown.Count == 0, "a computer set up before W50 is reopened from the agent's configuration, as it was");
    }

#if TOESIG_DEVELOPMENT
    // @ac(W50-S8-AC1) A code redeemed against a server inside the test: the code's school is the computer's, given to setup's keeper of the
    // agent's configuration before the credential is kept; a school setup was given that differs is replaced and said; the installer's
    // used only when the server names none; and with neither, nothing at all is kept, the parent told in words. The serial is the school's
    // when setup was given one, as before, and the server's when it was given none (the builder's decision, for the owner).
    private static void Redeeming(Harness h, string folder)
    {
        h.Section("a code redeemed: its school is the computer's, written into the agent's configuration before the credential is kept (W50-S8-AC1, development build)");

        using var authority = new TestAuthority();
        string anchor = authority.WriteRoot(folder);
        string server = "https" + "://" + TestAuthority.Host;
        string relay = "wss" + "://" + TestAuthority.Host + "/ws";
        string pin = TestAuthority.PinOf(authority.Server);
        Guid device = Guid.NewGuid();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        string credential = Base64Url.EncodeToString(secret);
        string? school = null;
        using var stub = new TestHttpsServer(authority.Server, _ => new ServedAnswer(201, $"{{\"deviceId\":\"{device}\",{school}\"credential\":\"{credential}\",\"reEnrolled\":false}}"));

        Redeemed Redeem(string? given, string? answered, string name, bool blockConfiguration = false, bool blockCredential = false, LaunchConfiguration? before = null)
        {
            school = answered is null ? "" : $"\"tenantId\":{answered},";
            string place = Path.Combine(folder, "redeem-" + name);
            Directory.CreateDirectory(place);
            string launch = Path.Combine(place, "launch.json");
            if (blockConfiguration)
            {
                // A folder where the agent's configuration should be, so writing it fails after the server has taken the code.
                Directory.CreateDirectory(launch);
            }

            if (before is not null)
            {
                // A computer already set up, for another school, before this code (the security review of W50, S3).
                LaunchConfigurationFile.Write(launch, before);
            }

            if (blockCredential)
            {
                // A folder where the credential should be, so keeping it fails after the configuration was written.
                Directory.CreateDirectory(Path.Combine(place, "credential"));
            }

            var store = new CredentialStore(Path.Combine(place, "credential"));
            LaunchConfiguration where = LaunchConfiguration.CreateForSetup(server, relay, given, [pin], anchor).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
            var said = new List<string>();
            var kept = new List<LaunchConfiguration>();
            bool keptFirst = true;
            var verdicts = new HandshakeVerdicts();
            int requestsBefore = stub.Requests.Count;
            using var http = new HttpClient(AgentConnections.Handler(where, said.Add, stub.Connect, verdicts));
            var client = new EnrolmentClient(where, store, http, "0.1.0", said.Add, verdicts)
            {
                KeepJoined = joined =>
                {
                    keptFirst &= store.Load(joined, out _, out _) == CredentialState.None;
                    kept.Add(joined);
                    return LaunchConfigurationFile.WriteUndoably(launch, joined);
                },
            };
            EnrolmentResult result = client.RedeemAsync("ABCD-EFGH").GetAwaiter().GetResult();
            string? serial = null;
            if (stub.Requests.Count > requestsBefore)
            {
                using JsonDocument body = JsonDocument.Parse(stub.Requests[^1].Body);
                serial = body.RootElement.TryGetProperty("serial", out JsonElement sent) ? sent.GetString() : null;
            }

            return new Redeemed(result, said, kept, keptFirst, launch, store, where, serial);
        }

        Redeemed plain = Redeem(null, $"\"{_codes:D}\"", "none-given");
        h.Expect(plain.Result is { Outcome: EnrolmentOutcome.Enrolled } && plain.Result.School == _codes, $"setup given no school joins the school the server names for the code ({plain.Result.Outcome})");
        h.Expect(plain.Kept.Count == 1 && plain.Kept[0] == plain.Where.WithTenant(_codes) && plain.KeptFirst, "the agent's configuration naming it, for the server setup was given, is kept before the credential is");
        h.Expect(LaunchConfigurationFile.Read(plain.Launch).Configuration == plain.Where.WithTenant(_codes) && plain.Store.Load(plain.Where, out Guid keptDevice, out _) == CredentialState.Kept && keptDevice == device, "so the agent's own configuration names the code's school, and the credential is kept with its device");
        h.Expect(!plain.Said.Any(line => line.Contains("joins the code's school", StringComparison.Ordinal)), "with nothing to say, since nothing differed");
        h.Equal(plain.Serial, DeviceIdentity.SerialForServer(plain.Where.Server), "the serial sent is the computer's for the school's server, since no school was known before the answer");

        Redeemed differs = Redeem(_installers.ToString("D"), $"\"{_codes:D}\"", "differs");
        h.Expect(differs.Result.School == _codes && LaunchConfigurationFile.Read(differs.Launch).Configuration?.NamedTenant == _codes, "setup given another school joins the code's, which replaces it in the agent's configuration");
        h.Expect(differs.Said.Any(line => line.Contains(_installers.ToString("D"), StringComparison.Ordinal) && line.Contains(_codes.ToString("D"), StringComparison.Ordinal) && line.Contains("joins the code's school", StringComparison.Ordinal)), "and the log says so");
        h.Equal(differs.Serial, DeviceIdentity.Serial(_installers), "the serial is the one for the school setup was given, as before (ADR-0078 decision 6)");

        Redeemed older = Redeem(_installers.ToString("D"), null, "older-server");
        h.Expect(older.Result is { Outcome: EnrolmentOutcome.Enrolled } && older.Result.School == _installers && LaunchConfigurationFile.Read(older.Launch).Configuration?.NamedTenant == _installers, "a server that names no school, one before W43, leaves the school setup was given");
        h.Expect(older.Said.Any(line => line.Contains("did not say which school", StringComparison.Ordinal)), "and the log says the server named none");

        Redeemed unread = Redeem(_installers.ToString("D"), "\"a-school\"", "unread-given");
        h.Expect(unread.Result.School == _installers && unread.Said.Any(line => line.Contains("in a form the agent does not take", StringComparison.Ordinal)), "a school the server names in a form the agent does not take is none: setup's is used, and the log says why");

        foreach ((string? answered, string name, string what) in new (string?, string, string)[] { (null, "neither", "names none"), ("null", "neither-null", "names null"), ("\"a-school\"", "neither-unread", "names one that is not a UUID") })
        {
            Redeemed neither = Redeem(null, answered, name);
            h.Expect(neither.Result is { Outcome: EnrolmentOutcome.NoSchool, School: null }, $"a server that {what}, with setup given none: refused ({neither.Result.Outcome})");
            h.Expect(neither.Kept.Count == 0 && !File.Exists(neither.Launch) && neither.Store.Load(neither.Where, out _, out _) == CredentialState.None, "and nothing is half-written: no configuration for the agent, no credential");
        }

        // @ac(W50-S8-AC1) The credential cannot be kept after the configuration was written: the configuration from before is put back, or the
        // new one taken away where there was none, so the agent never starts with an old credential and the school just named (the security
        // review of W50, S3).
        LaunchConfiguration earlier = LaunchConfiguration.CreateForSetup(server, relay, _installers.ToString("D"), [pin], anchor).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
        Redeemed unkept = Redeem(null, $"\"{_codes:D}\"", "credential-blocked", blockCredential: true, before: earlier);
        h.Expect(unkept.Result is { Outcome: EnrolmentOutcome.NotKept } && unkept.Kept.Count == 1, $"the credential that cannot be kept is said as not kept ({unkept.Result.Outcome})");
        h.Expect(LaunchConfigurationFile.Read(unkept.Launch).Configuration == earlier, "and the agent's configuration from before, naming its own school, is put back");
        Redeemed fresh = Redeem(null, $"\"{_codes:D}\"", "credential-blocked-fresh", blockCredential: true);
        h.Expect(fresh.Result is { Outcome: EnrolmentOutcome.NotKept } && !File.Exists(fresh.Launch), "and where there was none, the one written for this enrolment is taken away");

        // @ac(W50-S8-AC1) And where the configuration from before cannot be put back either (held by another program, as a scanner may hold
        // it), the credential from before is taken away, so the agent never starts with the school just named and a credential from before,
        // and reads as not enrolled until the school enrols it again (the second round of the security review, T1). The credential's folder
        // refuses new files, so the new credential cannot be kept while the one from before can still be deleted.
        string heldPlace = Path.Combine(folder, "redeem-undo-held");
        string heldCredentials = Path.Combine(heldPlace, "credentials");
        Directory.CreateDirectory(heldCredentials);
        string heldLaunch = Path.Combine(heldPlace, "launch.json");
        var heldStore = new CredentialStore(Path.Combine(heldCredentials, "credential"));
        LaunchConfiguration before = LaunchConfiguration.CreateForSetup(server, relay, _installers.ToString("D"), [pin], anchor).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
        LaunchConfigurationFile.Write(heldLaunch, before);
        heldStore.Save(before, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        var heldFolder = new DirectoryInfo(heldCredentials);
        System.Security.AccessControl.DirectorySecurity security = heldFolder.GetAccessControl();
        var refuseNewFiles = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        security.AddAccessRule(refuseNewFiles);
        heldFolder.SetAccessControl(security);
        try
        {
            school = $"\"tenantId\":\"{_codes:D}\",";
            LaunchConfiguration given = LaunchConfiguration.CreateForSetup(server, relay, null, [pin], anchor).Configuration ?? throw new InvalidOperationException("the test's configuration is refused");
            var heldSaid = new List<string>();
            var heldVerdicts = new HandshakeVerdicts();
            using var heldHttp = new HttpClient(AgentConnections.Handler(given, heldSaid.Add, stub.Connect, heldVerdicts));
            var held = new EnrolmentClient(given, heldStore, heldHttp, "0.1.0", heldSaid.Add, heldVerdicts)
            {
                KeepJoined = joined =>
                {
                    _ = LaunchConfigurationFile.WriteUndoably(heldLaunch, joined);
                    return () => throw new IOException("held by another program");
                },
            };
            EnrolmentResult heldResult = held.RedeemAsync("ABCD-EFGH").GetAwaiter().GetResult();
            h.Expect(heldResult.Outcome == EnrolmentOutcome.NotKept && heldStore.Load(before, out _, out _) == CredentialState.None, $"the configuration from before that cannot be put back: the credential from before is taken away, so nothing pairs the school just named with it ({heldResult.Outcome})");
            h.Expect(heldSaid.Any(line => line.Contains("could not be put back", StringComparison.Ordinal) && line.Contains("the credential from before is taken away", StringComparison.Ordinal)), "and the log says so");
        }
        finally
        {
            security.RemoveAccessRule(refuseNewFiles);
            heldFolder.SetAccessControl(security);
        }

        Redeemed refused = Redeem(null, null, "neither-said");
        h.Expect(refused.Said.Any(line => line.Contains("the school's server did not say which school this computer belongs to", StringComparison.Ordinal)), "the log gives the reason in the Mac's words");
        h.Equal(SetupCopy.ForEnrolment(refused.Result), SetupCopy.NoSchool, "and the parent is told in words of their own");
        h.Expect(!refused.Said.Concat(plain.Said).Concat(differs.Said).Any(line => line.Contains("ABCD", StringComparison.Ordinal) || line.Contains("EFGH", StringComparison.Ordinal) || line.Contains(credential, StringComparison.Ordinal)), "and no log line holds the code or the credential");

        Redeemed blocked = Redeem(null, $"\"{_codes:D}\"", "blocked", blockConfiguration: true);
        h.Expect(blocked.Result.Outcome == EnrolmentOutcome.NotKept && blocked.Store.Load(blocked.Where, out _, out _) == CredentialState.None, "the agent's configuration that cannot be written keeps nothing, the credential included, and is said as an enrolment not kept");
        h.Expect(blocked.Said.Any(line => line.Contains("configuration could not be written", StringComparison.Ordinal)), "with the reason in the log");
    }

    // @ac(W50-S8-AC1) @ac(W50-S8-AC2) Setup's steps on Windows, as setup's program wires them: the agent's configuration and the school's
    // branding follow the code's school; reopened, setup takes the server's word on the device's status (W43-S1, as the Mac's resume);
    // and the step before the startup entry refuses when no school is known.
    private static void OnWindows(Harness h, string folder)
    {
        h.Section("setup on Windows: the agent's configuration and the branding follow the code's school, and a reopened setup the server's word (W50-S8-AC1, AC2, development build)");

        using var authority = new TestAuthority();
        string anchor = authority.WriteRoot(folder);
        Guid device = Guid.NewGuid();
        string credential = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        Guid status = _codes;
        using var stub = new TestHttpsServer(authority.Server, request => request.Path switch
        {
            "/api/enrol/redeem" => new ServedAnswer(201, $"{{\"deviceId\":\"{device}\",\"tenantId\":\"{_codes:D}\",\"credential\":\"{credential}\",\"reEnrolled\":false}}"),
            "/api/device/status" => new ServedAnswer(200, $"{{\"deviceId\":\"{device}\",\"tenantId\":\"{status:D}\",\"serial\":\"s\",\"platform\":\"WINDOWS\"}}"),
            "/api/agent/theme" => new ServedAnswer(200, "{\"displayName\":\"Riverside Primary\",\"accentColour\":\"#2f6f4e\",\"foregroundColour\":\"#ffffff\",\"hasLogo\":false,\"version\":3}", ETag: "W/\"riverside-3\""),
            _ => new ServedAnswer(404),
        });
        LaunchConfiguration where = LaunchConfiguration.CreateForSetup("https" + "://" + TestAuthority.Host, "wss" + "://" + TestAuthority.Host + "/ws", null, [TestAuthority.PinOf(authority.Server)], anchor).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        string place = Path.Combine(folder, "windows");
        Directory.CreateDirectory(place);
        string launch = Path.Combine(place, "launch.json");
        var store = new CredentialStore(Path.Combine(place, "credential"));
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            using var http = new HttpClient(AgentConnections.Handler(where, _ => { }, stub.Connect));
            var said = new List<string>();
            var branding = new SetupBranding(Path.Combine(place, "branding"));
            var steps = new WindowsSetupSteps(where, store, http, "0.1.0", place, Path.Combine(place, "native"), root, launch, branding, said.Add);
            h.Expect(branding.Cache is null && branding.Read() is null, "before the code, setup knows no school, so there is no school's branding to show");
            steps.RefreshBrandingAsync().GetAwaiter().GetResult();
            h.Expect(!stub.Requests.Any(request => request.Path == "/api/agent/theme"), "and none is asked for");

            EnrolmentResult enrolled = steps.RedeemAsync("ABCD-EFGH").GetAwaiter().GetResult();
            h.Expect(enrolled.Outcome == EnrolmentOutcome.Enrolled && LaunchConfigurationFile.Read(launch).Configuration == where.WithTenant(_codes), $"the code redeemed, the agent's own configuration names the code's school, for the server setup was given ({enrolled.Outcome})");
            h.Expect(branding.Cache?.Tenant == _codes, "and the branding setup shows is the code's school's");
            steps.RefreshBrandingAsync().GetAwaiter().GetResult();
            h.Expect(branding.Read() is { DisplayName: "Riverside Primary" } && File.Exists(Path.Combine(place, "branding", $"theme-{_codes:D}.json")), "fetched for the code's school, and kept as that school's");
            steps.KeepConfiguration();
            h.Expect(LaunchConfigurationFile.Read(launch).Configuration == where.WithTenant(_codes), "and kept so before the startup entry");

            // Setup reopened, the school's server now saying the credential belongs to another school.
            status = _moved;
            var reopenedBranding = new SetupBranding(Path.Combine(place, "branding"));
            var reopened = new WindowsSetupSteps(where, store, http, "0.1.0", place, Path.Combine(place, "native"), root, launch, reopenedBranding, said.Add);
            h.Expect(reopenedBranding.Cache?.Tenant == _codes, "reopened, setup's branding is the school the computer was set up for");
            said.Clear();
            h.Expect(reopened.StatusAsync().GetAwaiter().GetResult() == DeviceAnswer.Ok && LaunchConfigurationFile.Read(launch).Configuration == where.WithTenant(_moved), "the server's status naming another school: the agent's configuration follows the server's word, as the Mac's resume does");
            h.Expect(reopenedBranding.Cache?.Tenant == _moved && said.Any(line => line.Contains(_codes.ToString("D"), StringComparison.Ordinal) && line.Contains(_moved.ToString("D"), StringComparison.Ordinal)), "and so does the branding, the log saying what changed");
            reopened.KeepConfiguration();
            h.Expect(LaunchConfigurationFile.Read(launch).Configuration == where.WithTenant(_moved), "kept so before the startup entry");

            // @ac(W50-S8-AC1) Through setup's own wiring, not the test's: a credential that cannot be kept after the agent's configuration
            // was written puts the configuration from before back, naming its own school (the security review of W50, S3).
            string blockedPlace = Path.Combine(place, "blocked");
            Directory.CreateDirectory(Path.Combine(blockedPlace, "credential"));
            string blockedLaunch = Path.Combine(blockedPlace, "launch.json");
            LaunchConfiguration earlier = where.WithTenant(_installers);
            LaunchConfigurationFile.Write(blockedLaunch, earlier);
            var blockedSteps = new WindowsSetupSteps(where, new CredentialStore(Path.Combine(blockedPlace, "credential")), http, "0.1.0", place, Path.Combine(place, "native"), root, blockedLaunch, new SetupBranding(Path.Combine(blockedPlace, "branding")), said.Add);
            EnrolmentResult unkept = blockedSteps.RedeemAsync("ABCD-EFGH").GetAwaiter().GetResult();
            h.Expect(unkept.Outcome == EnrolmentOutcome.NotKept && LaunchConfigurationFile.Read(blockedLaunch).Configuration == earlier, $"through setup's own steps, a credential that cannot be kept puts the agent's configuration from before back ({unkept.Outcome})");

            string empty = Path.Combine(place, "empty", "launch.json");
            var unknown = new WindowsSetupSteps(where, new CredentialStore(Path.Combine(place, "empty", "credential")), http, "0.1.0", place, Path.Combine(place, "native"), root, empty, new SetupBranding(Path.Combine(place, "branding")), said.Add);
            h.Expect(Throws<IOException>(unknown.KeepConfiguration) && !File.Exists(empty), "with no school known at all, the step before the startup entry refuses and writes nothing, so nothing is set to start");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
        }
    }

    private sealed record Redeemed(EnrolmentResult Result, List<string> Said, List<LaunchConfiguration> Kept, bool KeptFirst, string Launch, CredentialStore Store, LaunchConfiguration Where, string? Serial);
#endif

    private static bool Refused(string[] args) => SetupArguments.Parse(args) is { Configuration: null, Problems.Count: > 0 };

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

    // What a launch's notice would show, kept for the test.
    private sealed class Notices : ILaunchNotice
    {
        public List<(string Title, string Message)> Shown { get; } = [];

        public void Show(string title, string message) => Shown.Add((title, message));
    }

    // Setup's steps for a computer enrolled and agreed to, recording the order of the two steps that end setup.
    private sealed class OrderSteps : ISetupSteps
    {
        public List<string> Calls { get; } = [];

        public bool ConfigurationFails { get; set; }

        public bool CredentialKept() => true;

        public Task<EnrolmentResult> RedeemAsync(string code) => Task.FromResult(new EnrolmentResult(EnrolmentOutcome.Enrolled));

        public Task<DeviceAnswer> StatusAsync() => Task.FromResult(DeviceAnswer.Ok);

        public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() => Task.FromResult<(DeviceAnswer, Disclosure?)>((DeviceAnswer.Ok, new Disclosure(1, "The notice.", true)));

        public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) => Task.FromResult(DeviceAnswer.Ok);

        public IReadOnlyList<BrowserCoverage> AddToBrowsers() => [];

        public void KeepConfiguration()
        {
            Calls.Add("configuration");
            if (ConfigurationFails)
            {
                throw new IOException("the test's configuration refuses");
            }
        }

        public void WriteStartupEntry() => Calls.Add("startup");

        public void ForgetCredential()
        {
        }

        public Task RefreshBrandingAsync() => Task.CompletedTask;
    }
}
