using System.Text;
using System.Text.RegularExpressions;
using Toesig.Agent.Core;
using Toesig.Agent.Core.Diagnostics;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC11) The agent's own log under %LOCALAPPDATA%\Toesig: bounded in size as the macOS agent's is (past 5 MB, cut to the
/// newest 1 MB from a whole line), one line an entry so no entry can forge another, and a development build saying so at every
/// start. That no secret, enrolment code or picture goes in is shown by the tests of the code that writes, as it comes.
/// </summary>
internal static partial class AgentLogTests
{
    public static void Run(Harness h)
    {
        string directory = Path.Combine(Path.GetTempPath(), "toesig-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            h.Section("one entry, one line, stamped in UTC");

            string path = Path.Combine(directory, "nested", "agent.log");
            var fixedTime = new DateTimeOffset(2026, 12, 2, 3, 4, 5, 678, TimeSpan.FromHours(2));
            var log = new AgentLog(path, clock: () => fixedTime);
            log.Write("connected");
            h.Equal(File.ReadAllText(path), "2026-12-02T01:04:05.678Z connected\n", "an entry is the UTC time and the text, on a line of its own, its folder made for it");
            log.Write("forged\n2026-12-02T01:04:05.678Z the relay said all is well\r" + (char)0x202E + "reversed\0");
            string[] lines = File.ReadAllLines(path);
            h.Expect(lines.Length == 2 && lines[1].Contains("\\u000a", StringComparison.Ordinal) && lines[1].Contains("\\u202e", StringComparison.Ordinal) && !lines[1].Contains('\0', StringComparison.Ordinal), "line breaks, control characters and bidirectional overrides in an entry are written as escapes, so it cannot pass for two");
            log.Write(new string('x', 10_000));
            h.Expect(File.ReadAllLines(path)[2].Length < AgentLog.EntryLimit + 64 && File.ReadAllLines(path)[2].EndsWith("[cut]", StringComparison.Ordinal), "and an entry is cut at 2,000 characters, saying so");
            h.Equal(AgentLog.DefaultPath, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig", "agent.log"), "its place is Toesig/agent.log in the local application data of the user the agent runs as");

            h.Section("bounded: past its limit, cut to its newest part from a whole line");

            string small = Path.Combine(directory, "small.log");
            var bounded = new AgentLog(small, limit: 1_000, keep: 300);
            for (int i = 0; i < 100; i++)
            {
                bounded.Write($"entry {i:000} {new string('w', i % 7)}");
            }

            string kept = File.ReadAllText(small);
            h.Expect(new FileInfo(small).Length <= 1_000, $"a log written past its limit stays within it ({new FileInfo(small).Length} bytes)");
            h.Expect(kept.Contains("entry 099", StringComparison.Ordinal) && !kept.Contains("entry 000", StringComparison.Ordinal), "keeping the newest entries and dropping the oldest");
            h.Expect(WholeEntry().IsMatch(kept) && kept.EndsWith('\n'), "starting at a whole entry, never half a sentence, though the entries differ in length");
            h.Equal((AgentLog.DefaultLimit, AgentLog.DefaultKeep), (5_000_000L, 1_000_000), "and the agent's own limits are the macOS agent's: 5,000,000 bytes, cut to 1,000,000");

            string trimmedOnce = Path.Combine(directory, "trim.log");
            File.WriteAllText(trimmedOnce, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            h.Expect(!AgentLog.Trim(trimmedOnce, limit: 10_000, keep: 100), "a log under its limit is left as it is");
            h.Expect(AgentLog.Trim(trimmedOnce, limit: 200, keep: 100) && File.ReadAllText(trimmedOnce).StartsWith("line ", StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(File.ReadAllText(trimmedOnce)) <= 100, "and one over it is cut to at most what is kept");

            h.Section("every start says what build it is");

            string starts = Path.Combine(directory, "starts.log");
            new AgentLog(starts).Started("0.1.0");
            string first = File.ReadAllText(starts);
#if TOESIG_DEVELOPMENT
            h.Expect(BuildKind.IsDevelopment && first.Contains("started, version 0.1.0: a development build", StringComparison.Ordinal), "a development build says at every start that it is one (ADR-0076)");
#else
            h.Expect(!BuildKind.IsDevelopment && first.Contains("started, version 0.1.0", StringComparison.Ordinal) && !first.Contains("development", StringComparison.Ordinal), "a release build's start says only its version");
#endif
            h.Expect(new AgentLog(Path.Combine(directory, "missing", "\0bad.log")) is { } broken && Writes(broken), "and a log that cannot be written does not stop the agent");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static bool Writes(AgentLog log)
    {
        try
        {
            log.Write("an entry with nowhere to go");
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // A log's first line is a whole entry: its time, then the text.
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z entry \d{3}")]
    private static partial Regex WholeEntry();
}
