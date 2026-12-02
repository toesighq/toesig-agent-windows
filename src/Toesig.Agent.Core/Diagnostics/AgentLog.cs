using System.Globalization;
using System.Text;

namespace Toesig.Agent.Core.Diagnostics;

/// <summary>
/// The agent's own log (W35-S4-AC11), under the user's <c>%LOCALAPPDATA%\Toesig</c>: one line an entry, each stamped with the time
/// in UTC. Bounded as the macOS agent bounds its log: past 5,000,000 bytes it is cut down to its newest 1,000,000, starting at a whole
/// line; the agent owns the file, so it does this whenever a write crosses the limit, not only at a start. An entry cannot forge
/// another: line breaks and other control characters in it are written as visible escapes, and an entry is cut at 2,000 characters.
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
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length <= limit)
        {
            return false;
        }

        byte[] tail = new byte[keep];
        stream.Seek(-keep, SeekOrigin.End);
        stream.ReadExactly(tail);
        int start = Array.IndexOf(tail, (byte)'\n') + 1;
        stream.SetLength(0);
        stream.Write(tail, start, tail.Length - start);
        return true;
    }

    // One entry, one line: control characters (line breaks among them) and the bidirectional overrides become visible escapes, so
    // nothing written can look like a second entry or reorder the text around it, and the whole is cut at EntryLimit characters.
    private static string Clean(string entry)
    {
        var clean = new StringBuilder(Math.Min(entry.Length, EntryLimit) + 16);
        foreach (char c in entry)
        {
            if (clean.Length >= EntryLimit)
            {
                clean.Append(" [cut]");
                break;
            }

            if (char.IsControl(c) || IsDirectional(c))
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

    // The bidirectional embeddings, overrides and isolates, and Unicode's own line and paragraph separators: written as
    // escapes, so nothing in an entry can reorder the text around it or start a line of its own.
    private static bool IsDirectional(char c) =>
        c is >= (char)0x202A and <= (char)0x202E or >= (char)0x2066 and <= (char)0x2069 or (char)0x2028 or (char)0x2029;
}
