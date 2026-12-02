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

            h.Section("nothing hidden in an entry, and nothing that looks like an escape it is not (the reviews' L2)");

            string hidden = Path.Combine(directory, "hidden.log");
            var plain = new AgentLog(hidden, clock: () => fixedTime);
            string smile = char.ConvertFromUtf32(0x1F600);
            plain.Write("marks" + (char)0x200E + (char)0x200F + (char)0x061C + (char)0x2066 + (char)0x2028 + " zero" + (char)0x200B + (char)0x2060 + (char)0xFEFF + (char)0x180E
                + " spaces" + (char)0x00A0 + (char)0x3000 + " private" + (char)0xE000 + " tag" + char.ConvertFromUtf32(0xE0001)
                + " broken" + (char)0xD800 + " kept " + smile + " a b");
            string escaped = File.ReadAllText(hidden);
            string[] expected = ["\\u200e", "\\u200f", "\\u061c", "\\u2066", "\\u2028", "\\u200b", "\\u2060", "\\ufeff", "\\u180e", "\\u00a0", "\\u3000", "\\ue000", "\\U000e0001", "\\ud800"];
            h.Expect(expected.All(e => escaped.Contains(e, StringComparison.Ordinal)), "direction marks, zero-width and other format characters, any space but the plain one, private-use and broken characters are written as escapes");
            h.Expect(escaped.Contains(" kept " + smile + " a b", StringComparison.Ordinal) && escaped.All(c => c is '\n' or >= ' ' and < (char)0x7F || char.IsSurrogate(c)), "while a visible character beyond the first plane and the plain space are kept, and nothing invisible is left");
            plain.Write(@"C:\path and a literal \u000a");
            h.Expect(File.ReadAllLines(hidden)[1].EndsWith(@"C:\\path and a literal \\u000a", StringComparison.Ordinal), "a backslash is doubled, so text that reads like an escape cannot pass for one");
            plain.Write(new string('y', AgentLog.EntryLimit - 1) + smile + "z");
            string cut = File.ReadAllLines(hidden)[2];
            h.Expect(cut.EndsWith("[cut]", StringComparison.Ordinal) && !Enumerable.Range(0, cut.Length).Any(i => char.IsSurrogate(cut[i]) && !char.IsSurrogatePair(cut, i) && (i == 0 || !char.IsSurrogatePair(cut, i - 1))), "and an entry is cut between characters, never between the two halves of one");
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
            h.Expect(!Directory.EnumerateFiles(directory, "trim.log*.trim").Any(), "by a kept part written beside it that then replaces it, leaving nothing behind (the reviews' L3 and L6)");
            string exact = Path.Combine(directory, "exact.log");
            File.WriteAllText(exact, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            h.Expect(!AgentLog.Trim(exact, limit: 400, keep: 100) && new FileInfo(exact).Length == 400, "a log of exactly its limit is left as it is");

            string stale = Path.Combine(directory, "stale.log");
            File.WriteAllText(stale, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            using (var behind = new FileStream(stale, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                bool cutStale = AgentLog.Trim(stale, limit: 200, keep: 100);
                behind.Write("late entry\n"u8);
                behind.Flush();
                h.Expect(cutStale && !ReadShared(stale).Contains((byte)0), "a writer still holding the log from before a cut cannot leave a run of zeros in the new one");
            }

            string sharedLog = Path.Combine(directory, "shared.log");
            var sharing = new AgentLog(sharedLog);
            sharing.Write("first");
            using (var otherWriter = new FileStream(sharedLog, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                sharing.Write("while another writes");
            }

            h.Expect(File.ReadAllText(sharedLog).Contains("while another writes", StringComparison.Ordinal), "an entry is written while another program has the log open to write, as a second agent may");

            string viewed = Path.Combine(directory, "viewed.log");
            File.WriteAllText(viewed, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            using (var viewer = new FileStream(viewed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                h.Expect(AgentLog.Trim(viewed, limit: 200, keep: 100) && new FileInfo(viewed).Length <= 100, "a log held open by something that will not let it be replaced is cut where it is instead, so it stays bounded");
            }

            // The kept part is named afresh each time (the second look, N3): a file waiting at a fixed name, read-only or held, cannot
            // stop a trim; what a trim that stopped half-way left is cleared at the next, once it is old enough not to be a running one.
            string squatted = Path.Combine(directory, "squatted.log");
            File.WriteAllText(squatted, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            File.WriteAllText(squatted + ".trim", "");
            File.SetAttributes(squatted + ".trim", FileAttributes.ReadOnly);
            using (var held = new FileStream(squatted + ".trim", FileMode.Open, FileAccess.Read, FileShare.None))
            {
                h.Expect(AgentLog.Trim(squatted, limit: 200, keep: 100) && new FileInfo(squatted).Length <= 100, "a file waiting at a fixed name beside the log, read-only and held, does not stop a trim");
            }

            File.SetAttributes(squatted + ".trim", FileAttributes.Normal);
            string old = $"{squatted}.{Guid.NewGuid():N}.trim";
            string fresh = $"{squatted}.{Guid.NewGuid():N}.trim";
            File.WriteAllText(old, "left by a trim that stopped");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow - TimeSpan.FromHours(1));
            File.WriteAllText(fresh, "a trim that may still be running");
            string stranger = $"{squatted}.not-a-trim-of-ours.trim";
            File.WriteAllText(stranger, "someone else's file");
            File.SetLastWriteTimeUtc(stranger, DateTime.UtcNow - TimeSpan.FromHours(1));
            File.AppendAllText(squatted, string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i:00}\n")));
            h.Expect(AgentLog.Trim(squatted, limit: 200, keep: 100) && !File.Exists(old) && File.Exists(fresh), "what a trim that stopped half-way left is cleared at the next, and what a running one is writing is let be");
            h.Expect(File.Exists(stranger), "and a file not named as a trim names its own is never touched, however old (the third look, Q1)");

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

    // Read while a writer may still hold the file, with the sharing the log itself uses.
    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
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
