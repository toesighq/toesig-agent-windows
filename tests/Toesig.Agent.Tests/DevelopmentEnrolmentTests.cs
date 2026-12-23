using System.Diagnostics;
using System.Runtime.Versioning;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC5) A development build's <c>dev-enrol</c>, the live runs' way to enrol (ADR-0079 as amended on 2026-12-07): the real
/// program, started as a live run starts it, refuses to run unless the live run's own paths for the configuration and the credential are
/// given, so it never writes the agent's own, and refuses a configuration it cannot use before writing anything. Its enrolment against
/// the server is the live suite's (scripts/test-e2e-windows.sh in the monorepo). A release build has no such mode, and the run-model
/// suite's search of the release binaries for every hook's name covers its words.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DevelopmentEnrolmentTests
{
    public static void Run(Harness h)
    {
#if TOESIG_DEVELOPMENT
        h.Section("a development build's dev-enrol refuses to run without the live run's paths, or with a configuration it cannot use (W35-S2-AC5)");
        string agent = Path.Combine(Repository.Root(), "src", "Toesig.Agent", "bin", "Debug", "net10.0-windows", "Toesig.Agent.exe");
        if (!File.Exists(agent))
        {
            h.Expect(false, "the development agent is built beside the tests");
            return;
        }

        string folder = Path.Combine(Path.GetTempPath(), "toesig-dev-enrol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string[] usable = ["dev-enrol", "--server", "https" + "://" + TestAuthority.Host, "--relay", "wss" + "://" + TestAuthority.Host + "/ws", "--tenant", Guid.NewGuid().ToString("D"), "--pin", Convert.ToBase64String(new byte[32])];
            (int code, string said) = Start(agent, usable, folder, paths: false);
            h.Expect(code == 4 && said.Contains("needs TOESIG_TEST_CONFIGURATION and TOESIG_TEST_CREDENTIAL", StringComparison.Ordinal), $"with neither test path it stops with its own code and says why (code {code})");

            string configuration = Path.Combine(folder, "launch.json");
            (code, said) = Start(agent, ["dev-enrol", "--server", "http" + "://" + TestAuthority.Host + ":1", "--relay", "wss" + "://" + TestAuthority.Host + "/ws"], folder, paths: true);
            h.Expect(code == 2 && said.Contains("no configuration it can use", StringComparison.Ordinal) && !File.Exists(configuration), $"with them, a configuration it cannot use is refused and nothing is written (code {code})");
            h.Expect(!File.Exists(Path.Combine(folder, "credential")), "and no credential is made either");

            // @ac(W50-S8-AC1) @ac(W50-S8-AC2) As setup's: the school optional, the agent's configuration written only naming one. No code is
            // given (standard input is closed), so each run stops at the code, before anything is sent.
            h.Section("a development build's dev-enrol takes the school as optional, and writes the agent's configuration only naming one (W50-S8-AC1, AC2)");
            string[] schoolless = ["dev-enrol", "--server", "https" + "://" + TestAuthority.Host, "--relay", "wss" + "://" + TestAuthority.Host + "/ws", "--pin", Convert.ToBase64String(new byte[32])];
            (code, said) = Start(agent, schoolless, folder, paths: true);
            h.Expect(code == 5 && said.Contains("not enrolled: setup stopped at Code", StringComparison.Ordinal), $"with no school named it is taken, and goes on to the code (code {code})");
            h.Expect(!File.Exists(configuration) && !File.Exists(Path.Combine(folder, "credential")), "writing no configuration for the agent, since no school is known until a code is redeemed, and no credential");
            (code, said) = Start(agent, usable, folder, paths: true);
            h.Expect(code == 5 && Toesig.Agent.Core.Configuration.LaunchConfigurationFile.Read(configuration).Configuration?.NamedTenant == Guid.Parse(usable[6]), $"with a school named, as the live suite names it, the agent's configuration names it from the start, as before (code {code})");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#else
        // The release program, read as bytes: the mode's name is in neither spelling .NET might keep it in, so the mode is not there.
        h.Section("dev-enrol is a development build's alone (W35-S2-AC5)");
        string program = Path.Combine(Repository.Root(), "src", "Toesig.Agent", "bin", "Release", "net10.0-windows", "Toesig.Agent.dll");
        if (!File.Exists(program))
        {
            h.Expect(false, "the release agent is built beside the tests");
            return;
        }

        byte[] bytes = File.ReadAllBytes(program);
        bool named = bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes("dev-enrol")) >= 0 || bytes.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("dev-enrol")) >= 0;
        h.Expect(!named, "the release agent's program does not carry the mode");
#endif
    }

#if TOESIG_DEVELOPMENT
    // The real program, its log in the test's folder, the live run's paths given or taken away whatever the test process carries, and no
    // standard input, so a mode that asked for the code would read nothing.
    private static (int Code, string Said) Start(string agent, string[] args, string folder, bool paths)
    {
        var start = new ProcessStartInfo(agent) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["TOESIG_TEST_LOG_DIRECTORY"] = folder;
        start.Environment.Remove("TOESIG_TEST_CONFIGURATION");
        start.Environment.Remove("TOESIG_TEST_CREDENTIAL");
        if (paths)
        {
            start.Environment["TOESIG_TEST_CONFIGURATION"] = Path.Combine(folder, "launch.json");
            start.Environment["TOESIG_TEST_CREDENTIAL"] = Path.Combine(folder, "credential");
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("the agent did not start");
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill();
            return (-1, "it did not stop within 30 seconds");
        }

        return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }
#endif
}
