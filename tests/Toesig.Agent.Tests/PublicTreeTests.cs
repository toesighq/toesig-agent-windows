using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC7) What must never be in this public repository: an IPv4 address, key or certificate material, or a
/// <c>.env</c> file; and the protocol schema must be exactly the copy the refresh wrote, so a hand edit or a stale copy fails.
/// The private server's own names cannot be listed in a public check; the refresh's guard and the review before each push keep
/// those out.
/// </summary>
internal static partial class PublicTreeTests
{
    private static readonly string[] _skippedDirectories = ["bin", "obj", ".git", ".vs", ".vscode", ".idea", "TestResults", "artifacts"];

    public static void Run(Harness h)
    {
        h.Section("the checks themselves can fail (planted, never written to a file)");

        // Assembled from parts, so this source file never holds the shapes it looks for.
        string address = string.Join('.', 10, 0, 0, 7);
        string key = "-----BEGIN " + "PRIVATE KEY-----";
        string certificate = "-----BEGIN " + "CERTIFICATE-----";
        h.Expect(Refusals(address).Count == 1, "an IPv4 address is found");
        h.Expect(Refusals(key).Count == 1, "private key material is found");
        h.Expect(Refusals(certificate).Count == 1, "a certificate is found");
        h.Expect(Refusals("version 10.0.404 and protocol 1.16").Count == 0, "a version number is not an address");
        h.Expect(IsEnvFile(".env") && IsEnvFile(".env.local"), "a .env file is found by its name");

        h.Section("the repository's own tree");

        string root = RepositoryRoot();
        var problems = new List<string>();
        foreach (string file in TrackedLookingFiles(root))
        {
            string relative = Path.GetRelativePath(root, file);
            if (IsEnvFile(Path.GetFileName(file)))
            {
                problems.Add($"{relative}: a .env file");
                continue;
            }

            if (ReadText(file) is { } text)
            {
                problems.AddRange(Refusals(text).Select(why => $"{relative}: {why}"));
            }
        }

        h.Expect(problems.Count == 0, problems.Count == 0 ? "no address, key, certificate or .env file anywhere" : string.Join("; ", problems));

        h.Section("the schema copy is the one the refresh wrote");

        string protocol = Path.Combine(root, "protocol");
        string recorded = File.ReadAllText(Path.Combine(protocol, "SHA256")).Trim();
        string actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(protocol, "schema.json"))));
        h.Equal(actual, recorded, "protocol/schema.json's SHA-256 is the one in protocol/SHA256");
    }

    private static List<string> Refusals(string text)
    {
        var found = new List<string>();
        if (Ipv4().IsMatch(text))
        {
            found.Add("an IPv4 address");
        }

        if (KeyMaterial().IsMatch(text))
        {
            found.Add("key or certificate material");
        }

        return found;
    }

    private static bool IsEnvFile(string name) => name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Toesig.Agent.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("the repository root (Toesig.Agent.slnx) was not found above the tests");
    }

    private static IEnumerable<string> TrackedLookingFiles(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            foreach (string child in Directory.EnumerateDirectories(directory))
            {
                if (!_skippedDirectories.Contains(Path.GetFileName(child)))
                {
                    pending.Push(child);
                }
            }

            foreach (string file in Directory.EnumerateFiles(directory))
            {
                yield return file;
            }
        }
    }

    // Text files only: a file with a NUL byte in its first 8 KB is treated as binary and skipped.
    private static string? ReadText(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        return bytes.AsSpan(0, Math.Min(bytes.Length, 8192)).Contains((byte)0) ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    // Four dotted numbers of up to three digits, not part of a longer dotted run.
    [GeneratedRegex(@"(?<![0-9.])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?![0-9.])")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"BEGIN [A-Z ]*(?:PRIVATE KEY|CERTIFICATE)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyMaterial();
}
