using System.Globalization;
using System.Text;

namespace Toesig.Agent.Core.Diagnostics;

/// <summary>
/// The agent's own log (W35-S4-AC11), under the user's <c>%LOCALAPPDATA%\Toesig</c>: one line an entry, each stamped with the time
/// in UTC. Bounded as the macOS agent bounds its log: past 5,000,000 bytes it is cut down to its newest 1,000,000, starting at a whole
/// line; the agent owns the file, so it does this whenever a write crosses the limit, not only at a start. An entry cannot forge
/// another or hide anything: line breaks, control, format and other invisible characters in it are written as visible escapes, and
/// an entry is cut at 2,000 characters.
/// What goes in is the callers' to keep clean (no secret, enrolment code or picture), and their tests show it.
/// </summary>
public sealed class AgentLog
{
    public const long DefaultLimit = 5_000_000;

    public const int DefaultKeep = 1_000_000;

    public const int EntryLimit = 2_000;

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    public AgentLog(string path, long limit = DefaultLimit, int keep = DefaultKeep, Func<DateTimeOffset>? clock = null)
    {
        if (keep <= 0 || keep >= limit)
        {
            throw new ArgumentOutOfRangeException(nameof(keep), "the part kept must be smaller than the limit, and more than nothing");
        }

        Path = path;
        Limit = limit;
        Keep = keep;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The agent's own folder, %LOCALAPPDATA%\Toesig for the user it runs as, which uninstall removes (ADR-0072).</summary>
    public static string Folder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig");

    /// <summary>Where the agent keeps its log: agent.log in <see cref="Folder"/>. The supervisor's is supervisor.log beside it.</summary>
    public static string DefaultPath => System.IO.Path.Combine(Folder, "agent.log");

    public string Path { get; }

    public long Limit { get; }

    public int Keep { get; }

    /// <summary>The first entry of every start: the version, and whether this is a development build (ADR-0076 decision 3).</summary>
    public void Started(string version) =>
        Write(BuildKind.IsDevelopment
            ? $"started, version {version}: a development build, which may use the dev stack's plain addresses and trust anchor"
            : $"started, version {version}");

    /// <summary>Appends one entry. Never throws: a log that cannot be written must not stop the agent.</summary>
    public void Write(string entry)
    {
        string line = $"{_clock().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)} {Clean(entry)}\n";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                using (var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    stream.Write(bytes, 0, bytes.Length);
                }

                Trim(Path, Limit, Keep);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // A full disk, a file someone else holds or this user may not write, a path that is no path: the entry is lost, and
                // the agent goes on.
            }
        }
    }

    /// <summary>Cuts a file over <paramref name="limit"/> bytes down to its newest <paramref name="keep"/>, from a whole line.</summary>
    internal static bool Trim(string path, long limit, int keep)
    {
        byte[] tail = new byte[keep];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length <= limit)
            {
                return false;
            }

            stream.Seek(-keep, SeekOrigin.End);
            stream.ReadExactly(tail);
        }

        int start = Array.IndexOf(tail, (byte)'\n') + 1;
        SweepLeftovers(path);

        // The part kept is written to a file of its own beside the log, named afresh each time so that nothing can be waiting at its
        // name (the second look, N3), and that file then replaces the log: a crash half-way leaves the old log whole, and a writer
        // still holding the old file writes into that, losing its entry rather than leaving a run of zeros in the new one (the
        // reviews' L3 and L6).
        string kept = $"{path}.{Guid.NewGuid():N}.trim";
        try
        {
            using (var keeping = new FileStream(kept, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                keeping.Write(tail, start, tail.Length - start);
            }

            File.Replace(kept, path, destinationBackupFileName: null);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The folder would not take the file, or something holds the log without letting it be replaced (a viewer, say): the log
            // is cut where it is instead, so it stays bounded however long that lasts.
            Remove(kept);
        }

        using var inPlace = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        inPlace.SetLength(0);
        inPlace.Write(tail, start, tail.Length - start);
        return true;
    }

    // What a trim that stopped half-way left beside the log goes once it is ten minutes old, so a trim running now is let be. Only
    // a file named as a trim names its own (the log's name, a GUID, .trim) is ever touched (the third look, Q1).
    private static void SweepLeftovers(string path)
    {
        try
        {
            string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
            string prefix = System.IO.Path.GetFileName(path) + ".";
            DateTime before = DateTime.UtcNow - TimeSpan.FromMinutes(10);
            foreach (string leftover in Directory.EnumerateFiles(folder, prefix + "*.trim"))
            {
                string name = System.IO.Path.GetFileName(leftover);
                int middle = name.Length - prefix.Length - ".trim".Length;
                if (middle == 32 && Guid.TryParseExact(name.AsSpan(prefix.Length, middle), "N", out _) && File.GetLastWriteTimeUtc(leftover) < before)
                {
                    Remove(leftover);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Remove(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // One entry, one line, nothing hidden: a backslash is doubled, and control and format characters (line breaks, the
    // bidirectional marks, overrides and isolates, the zero-width characters), Unicode's line and paragraph separators, every space
    // but the plain one, private-use, unassigned and broken characters become visible escapes, so nothing written can look like a
    // second entry, look like an escape it is not, or reorder or hide the text around it. Cut at EntryLimit characters, never
    // between the two halves of a character.
    private static string Clean(string entry)
    {
        var clean = new StringBuilder(Math.Min(entry.Length, EntryLimit) + 16);
        for (int i = 0; i < entry.Length;)
        {
            if (clean.Length >= EntryLimit)
            {
                clean.Append(" [cut]");
                break;
            }

            if (char.IsSurrogatePair(entry, i))
            {
                int value = char.ConvertToUtf32(entry[i], entry[i + 1]);
                if (Hidden(CharUnicodeInfo.GetUnicodeCategory(value)))
                {
                    clean.Append(CultureInfo.InvariantCulture, $"\\U{value:x8}");
                }
                else
                {
                    clean.Append(entry, i, 2);
                }

                i += 2;
                continue;
            }

            char c = entry[i++];
            if (c == '\\')
            {
                clean.Append(@"\\");
            }
            else if (c != ' ' && Hidden(CharUnicodeInfo.GetUnicodeCategory(c)))
            {
                clean.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            }
            else
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    private static bool Hidden(UnicodeCategory category) => category is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator
        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate;
}
