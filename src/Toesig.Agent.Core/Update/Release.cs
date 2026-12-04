using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toesig.Agent.Core.Update;

/// <summary>A build the release feed offers: its version, where to download it, and its SHA-256.</summary>
public sealed record OfferedRelease(Version Version, Uri Url, string Sha256);

/// <summary>
/// The release feed's answer (W35-S15-AC1, ADR-0085 decision 2), read as the protocol package's schema says: either no build
/// (<c>{"version": null}</c>) or a version of three numbers, an https address with no user part (checked again here, ADR-0077 decision 6)
/// and a SHA-256 of sixty-four lower-case hex characters, and nothing else.
/// </summary>
public static partial class ReleaseFeed
{
    /// <summary>The release offered, null when the feed offers none; false when the answer is not as the protocol says.</summary>
    public static bool TryRead(ReadOnlyMemory<byte> json, out OfferedRelease? release)
    {
        release = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement version))
            {
                return false;
            }

            if (version.ValueKind == JsonValueKind.Null)
            {
                return root.EnumerateObject().Count() == 1;
            }

            if (root.EnumerateObject().Count() != 3 || version.ValueKind != JsonValueKind.String || !VersionText().IsMatch(version.GetString()!)
                || !root.TryGetProperty("url", out JsonElement url) || url.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("sha256", out JsonElement sha) || sha.ValueKind != JsonValueKind.String || !HashText().IsMatch(sha.GetString()!)
                || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out Uri? address) || address.Scheme != Uri.UriSchemeHttps
                || address.UserInfo.Length > 0 || address.Host.Length == 0 || url.GetString()!.Length > 2048
                || !Version.TryParse(version.GetString(), out Version? number))
            {
                return false;
            }

            release = new OfferedRelease(number, address, sha.GetString()!);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="text"/> is a version as the feed writes it: three numbers, nothing else.</summary>
    public static bool IsVersion(string? text) => text is { Length: <= 32 } && VersionText().IsMatch(text);

    [GeneratedRegex(@"^[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}\z")]
    private static partial Regex VersionText();

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex HashText();
}

/// <summary>
/// A downloaded build (ADR-0085 decision 4): its SHA-256 compared with the feed's, and the zip unpacked into its version's folder only if
/// it holds nothing but programs, libraries, their settings and licences, every entry inside the folder, within the size allowed.
/// </summary>
public static class ReleasePackage
{
    /// <summary>The most a download may be.</summary>
    public const long LargestDownload = 200L * 1024 * 1024;

    /// <summary>The most a package may hold once unpacked.</summary>
    public const long LargestUnpacked = 600L * 1024 * 1024;

    private static readonly HashSet<string> _packaged = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".json", ".pdb", ".ico", ".config", ".xml", ".txt" };

    /// <summary>The most entries a package may hold.</summary>
    public const int MostEntries = 5000;

    private static readonly HashSet<string> _devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$",
    };

    // A name Windows reads as only a file's name: no stream, no control character, no device, no part ending in a dot or space.
    private static bool PlainName(string name) =>
        name.Length is > 0 and <= 260 && !name.Any(c => c == ':' || char.IsControl(c))
        && name.Split('/', '\\').All(part => part.Length > 0 && !part.EndsWith('.') && !part.EndsWith(' ') && !_devices.Contains(part.Split('.')[0].TrimEnd()));

    /// <summary>Removes a folder as far as Windows lets it (a file held open by an antivirus scan, say), never throwing.</summary>
    public static void RemoveQuietly(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // What is left is removed by the next try, or by the uninstaller.
        }
    }

    /// <summary>Whether the file at <paramref name="path"/> has the SHA-256 <paramref name="expected"/>, compared in fixed time.</summary>
    public static bool Matches(string path, string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        using FileStream file = File.OpenRead(path);
        byte[] actual = SHA256.HashData(file);
        byte[] wanted;
        try
        {
            wanted = Convert.FromHexString(expected);
        }
        catch (FormatException)
        {
            return false;
        }

        return wanted.Length == actual.Length && CryptographicOperations.FixedTimeEquals(actual, wanted);
    }

    /// <summary>
    /// Unpacks the zip at <paramref name="zip"/> into <paramref name="folder"/>, which must not exist yet; refused, and nothing left, for an
    /// entry outside the folder, one that is not a program, library, setting or licence, or a package larger than allowed. Returns why, or
    /// null.
    /// </summary>
    public static string? Unpack(string zip, string folder)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(folder);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        if (Directory.Exists(root))
        {
            return "the version's folder exists already";
        }

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zip);
            if (archive.Entries.Count > MostEntries)
            {
                return "the package holds more entries than allowed";
            }

            long total = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    continue;
                }

                if (!PlainName(entry.FullName))
                {
                    return "the package holds a name Windows would read as more than a file's";
                }

                string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                total += entry.Length;
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !_packaged.Contains(Path.GetExtension(target)) || total > LargestUnpacked)
                {
                    return "the package holds something outside its folder, something other than programs and libraries, or more than allowed";
                }
            }

            if (!archive.Entries.Any(entry => string.Equals(entry.FullName, "Toesig.Agent.exe", StringComparison.OrdinalIgnoreCase)))
            {
                return "the package does not hold the agent's program";
            }

            Directory.CreateDirectory(root);
            foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\')))
            {
                string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: false);
            }

            return null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            RemoveQuietly(root);
            return $"the package could not be unpacked ({error.GetType().Name})";
        }
    }
}

/// <summary>
/// The pointer to the version the supervisor starts (ADR-0085 decision 1): <c>current</c> and <c>previous</c> beside the supervisor, each a
/// version number written whole. A pointer that is not a version, or names a folder that is missing, is a link or lacks the agent, is not
/// followed, and the agent at the folder's root is started instead.
/// </summary>
public static class VersionPointer
{
    /// <summary>The folder the versions are unpacked into, under the program folder.</summary>
    public static string VersionsOf(string programs) => Path.Combine(programs, "versions");

    /// <summary>The version a pointer names, or null.</summary>
    public static string? Read(string programs, string name = "current")
    {
        string path = Path.Combine(programs, name);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64)
            {
                return null;
            }

            string text = File.ReadAllText(path).Trim();
            return ReleaseFeed.IsVersion(text) ? text : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Points <c>current</c> at <paramref name="version"/>, and <c>previous</c> at what current named, each written whole.</summary>
    public static void Point(string programs, string version)
    {
        if (!ReleaseFeed.IsVersion(version))
        {
            throw new ArgumentException("not a version", nameof(version));
        }

        if (Read(programs) is { } was && was != version)
        {
            Write(programs, "previous", was);
        }

        Write(programs, "current", version);
    }

    /// <summary>
    /// Points <c>current</c> back at <c>previous</c> when it names a sound version, or, when there is none (the first update from the agent at
    /// the folder's root), removes <c>current</c> so the root's agent is started again. True when it went back.
    /// </summary>
    public static bool Back(string programs)
    {
        if (Read(programs, "previous") is { } previous && previous != Read(programs) && Start(programs, previous) is not null)
        {
            Write(programs, "current", previous);
            return true;
        }

        string current = Path.Combine(programs, "current");
        if (!File.Exists(current))
        {
            return false;
        }

        File.Delete(current);
        return true;
    }

    /// <summary>The agent the supervisor starts: the current version's, when the pointer names a sound folder, else the root's.</summary>
    public static string AgentToStart(string programs) => Resolve(programs).Agent;

    /// <summary>The agent to start and the version it is, from one read of the pointer: the version is null for the root's agent.</summary>
    public static (string Agent, string? Version) Resolve(string programs) =>
        Read(programs) is { } version && Start(programs, version) is { } agent ? (agent, version) : (Path.Combine(programs, "Toesig.Agent.exe"), null);

    /// <summary>Removes every version folder but the current, the previous and <paramref name="running"/> (the one the agent runs from), as far as Windows lets it.</summary>
    public static void Prune(string programs, string? running = null)
    {
        string versions = VersionsOf(programs);
        if (!Directory.Exists(versions))
        {
            return;
        }

        string?[] keep = [Read(programs), Read(programs, "previous"), running];
        foreach (string folder in Directory.EnumerateDirectories(versions))
        {
            if (!keep.Contains(Path.GetFileName(folder)) && !new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                ReleasePackage.RemoveQuietly(folder);
            }
        }
    }

    // A version's agent, when its folder exists, is not a link, and holds the agent.
    private static string? Start(string programs, string version)
    {
        string folder = Path.Combine(VersionsOf(programs), version);
        string agent = Path.Combine(folder, "Toesig.Agent.exe");
        return Directory.Exists(folder) && !new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint) && File.Exists(agent) ? agent : null;
    }

    private static void Write(string programs, string name, string version)
    {
        string path = Path.Combine(programs, name);

        // Written through to the disk before it replaces the old one, so a power cut never leaves an empty pointer.
        using (var file = new FileStream(path + ".new", FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes(version));
            file.Flush(flushToDisk: true);
        }

        File.Move(path + ".new", path, overwrite: true);
    }
}
