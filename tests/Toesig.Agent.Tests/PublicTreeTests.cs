using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S1-AC7) What must never be in this public repository, checked over exactly the files Git tracks: an IPv4 address, key
/// or certificate material, an email address other than GitHub's no-reply addresses, a URL to a host not on the short public list
/// (or to an IP address), a <c>.env</c>-like file or a key or certificate file; nor a direction-changing or invisible character in
/// any file, nor a character outside ASCII in code or configuration. The protocol schema must also be the copy the refresh
/// wrote: an edit of the schema alone fails (an edit of both files together is for the review to catch). The private server's own
/// names cannot be listed in a public check; the refresh's guard and the review before each push keep those out.
/// </summary>
internal static partial class PublicTreeTests
{
    private const string UrlRefusal = "a URL to a host not on the public list";
    private const string UserPartRefusal = "a URL with a user part other than the tests' reserved one";
    private const string IpUrlRefusal = "a URL to an IP address";

    // Hosts a URL in this repository may name: all public, and each here for a reason a reader can see.
    private static readonly string[] _publicHosts =
    [
        "github.com",         // links to this repository and GitHub's own pages
        "api.nuget.org",      // the one package source, in nuget.config
        "json-schema.org",    // the schema's own $schema
        "www.apache.org",     // the licence's own text
        "learn.microsoft.com", // documentation links in comments
        "schemas.microsoft.com", // the XML namespaces of a Windows application manifest
        "scripts.sil.org",    // the SIL Open Font Licence's own address, in the two typefaces' licences (ADR-0086)
        "www.toesig.co.za",   // the company's own website, which PRIVACY.md names for questions (W35-S18-AC1)
    ];

    // The tests' made-up server, under the reserved .invalid domain (RFC 2606, RFC 6761), which can never resolve. Named exactly,
    // not as "anything under .invalid", so a real name cannot pass by having .invalid put after it; the same for the one user part
    // and the one address the tests use.
    private static readonly string[] _reservedHosts = ["api.example.invalid"];
    private const string ReservedUserPart = "user";
    private const string ReservedAddress = "user@api.example.invalid";

    // A binary file is refused unless it is one of these kinds, or one of the two typefaces the setup window and the chat panel carry,
    // known by the digest the agent compiles in (ADR-0086): any other font, or a font changed, is refused.
    private static readonly string[] _binaryAllowed = [".png", ".ico"];
    private static readonly string[] _typefaces = [Toesig.Agent.Surfaces.Typefaces.SansDigest, Toesig.Agent.Surfaces.Typefaces.MonoDigest];

    // Prose, which may hold characters beyond ASCII (a name, a word in Afrikaans or isiZulu); every other kind of file may not.
    private static readonly string[] _proseExtensions = [".md", ".txt"];

    public static void Run(Harness h)
    {
        h.Section("the checks themselves can fail (planted, never written to a file)");

        // Assembled from parts, so this source file never holds the shapes it looks for.
        string address = string.Join('.', 10, 0, 0, 7);
        string key = "-----BEGIN " + "PRIVATE KEY-----";
        string certificate = "-----BEGIN " + "CERTIFICATE-----";
        string email = "someone" + "@" + "example.org";
        string privateUrl = "https://" + "relay.example.org" + "/ws";
        h.Expect(Refusals(address).Count == 1, "an IPv4 address is found");
        h.Expect(Refusals($"{address}.1").Count == 1, "and one with a fifth part");
        h.Expect(Refusals(key).Count == 1, "private key material is found");
        h.Expect(Refusals(certificate).Count == 1, "a certificate is found");
        h.Expect(Refusals(email).Count == 1, "an email address is found");
        h.Expect(Refusals(privateUrl).Count == 1, "a URL to a host not on the list is found");
        h.Expect(Refusals("https://" + "github.com" + "@" + "relay.example.org/ws").Contains(UrlRefusal), "and one hiding behind a listed host as its user part");
        h.Expect(Refusals("https://" + "relay.example.org" + "@" + "github.com/toesighq").Contains(UserPartRefusal), "and a name hidden in the user part of a URL to a listed host");
        h.Expect(Refusals("https://" + "github.com%2eprivate.example/").Contains(UrlRefusal), "and a listed host with more after it, escaped");
        h.Expect(Refusals("https://" + "github.com" + (char)0x3002 + "private.example/").Contains(UrlRefusal), "or joined by a full stop from another script");
        h.Expect(Refusals("https://" + "[fd00::1]/ws").Contains(IpUrlRefusal), "a URL to an IPv6 address is found");
        h.Expect(Refusals("https://" + "private-name.invalid/ws").Contains(UrlRefusal), "a name made to look reserved by putting .invalid after it is found");
        h.Expect(Refusals("https://" + "secret-name" + "@" + "api.example.invalid").Contains(UserPartRefusal), "and a name in the user part before the reserved host");
        h.Expect(Refusals("someone" + "@" + "private.invalid").Contains("an email address"), "and an address at a name made to look reserved");
        h.Expect(Refusals("https://user@api.example.invalid").Count == 0, "while the tests' own user part before the reserved host passes");
        h.Expect(Refusals("version 10.0.404, net10.0-windows10.0.19041.0 and protocol 1.16").Count == 0, "version numbers are not addresses");
        h.Expect(Refusals("1+name" + "@" + "users.noreply.github.com and https://github.com/toesighq").Count == 0, "a no-reply address and a listed host pass");
        h.Expect(Refusals("see https://github.com. Or (https://github.com), or https://github.com, and so on").Count == 0, "and a listed host followed by ordinary punctuation");
        h.Expect(Refusals("https://api.example.invalid/ws and user" + "@" + "api.example.invalid").Count == 0, "the tests' reserved host and address pass");
        h.Expect(IsSensitiveName(".env") && IsSensitiveName(".ENV") && IsSensitiveName("prod.env") && IsSensitiveName(".envrc"), "a .env-like file is found by its name, in any case");
        h.Expect(IsSensitiveName("server.pfx") && IsSensitiveName("id_rsa") && IsSensitiveName("agent.key"), "a key or certificate file is found by its name");
        h.Expect(!IsSensitiveName("README.md") && !IsSensitiveName("environment.cs"), "an ordinary name is not");
        byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"server {address}")];
        h.Expect(Decode(utf16) is { } text && Refusals(text).Count == 1, "a UTF-16 file is read, not skipped as binary");
        h.Expect(Decode([0x41, 0x00, 0x42]) is null, "a binary file that is not an allowed kind is not read as text");
        string[] hidden = ["text" + (char)0x202E + "txet", "zero" + (char)0x200B + "width", "soft" + (char)0x00AD + "hyphen", "mark" + (char)0x061C, "tag" + char.ConvertFromUtf32(0xE0041), "selector" + (char)0xFE0F, "filler" + (char)0x3164, "joiner" + (char)0x034F, "bell" + (char)0x07];
        h.Expect(hidden.All(Hidden) && !Hidden("plain\ttext\r\n"), "a direction-changing, invisible or control character is found, beyond the first plane too (planted), and a tab or line break is not");
        h.Expect(BadName("src/" + (char)0x202E + "sc.evil") && BadName("src/caf" + (char)0xE9 + ".cs") && !BadName("src/Program.cs"), "a file name holding a hidden or non-ASCII character is found (planted)");
        h.Expect(!AsciiOnly("Program.cs", "caf" + (char)0xE9) && !AsciiOnly("build.sh", "caf" + (char)0xE9) && AsciiOnly("README.md", "caf" + (char)0xE9) && AsciiOnly("Program.cs", "plain"), "and so is any character outside ASCII in anything but prose");

        h.Section("the repository's own tracked files");

        string root = Repository.Root();
        List<string>? tracked = Repository.TrackedFiles(root);
        if (tracked is null)
        {
            h.Skip("git could not list the tracked files here");
        }
        else
        {
            h.Expect(tracked.Contains("LICENSE") && tracked.Contains("protocol/schema.json"), $"git lists the tracked files ({tracked.Count})");
            var problems = new List<string>();
            foreach (string relative in tracked)
            {
                if (IsSensitiveName(Path.GetFileName(relative)))
                {
                    problems.Add($"{relative}: a file of a kind that must never be here");
                    continue;
                }

                if (BadName(relative))
                {
                    problems.Add("a tracked file whose name holds a hidden or non-ASCII character");
                    continue;
                }

                string full = Path.Combine(root, relative);
                if (!File.Exists(full))
                {
                    continue; // a deletion not yet committed
                }

                byte[] bytes = File.ReadAllBytes(full);
                string? content = Decode(bytes);
                if (content is null && !_binaryAllowed.Contains(Path.GetExtension(relative).ToLowerInvariant()) && !Typeface(relative, bytes))
                {
                    problems.Add($"{relative}: a binary file of a kind not allowed here");
                }
                else if (content is not null)
                {
                    problems.AddRange(Refusals(content).Select(why => $"{relative}: {why}"));
                    if (Hidden(content))
                    {
                        // Trojan Source: text that reads one way to a reviewer and another to the compiler.
                        problems.Add($"{relative}: a direction-changing or invisible character");
                    }

                    if (!AsciiOnly(relative, content))
                    {
                        problems.Add($"{relative}: a character outside ASCII in source; write it as (char)0x... instead");
                    }
                }
            }

            h.Expect(problems.Count == 0, problems.Count == 0 ? "nothing that must never be public, in any tracked file" : string.Join("; ", problems));
        }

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

        if (Email().Matches(text).Any(m =>
            !m.Value.EndsWith("@users.noreply.github.com", StringComparison.OrdinalIgnoreCase)
            && !m.Value.Equals(ReservedAddress, StringComparison.OrdinalIgnoreCase)))
        {
            found.Add("an email address");
        }

        MatchCollection urls = Url().Matches(text);
        if (urls.Any(m => m.Groups["host"].Value.StartsWith('[')))
        {
            found.Add(IpUrlRefusal);
        }

        if (urls.Any(m => !m.Groups["host"].Value.StartsWith('[') && !IsPublicHost(Host(m))))
        {
            found.Add(UrlRefusal);
        }

        // A user part names something too, so a private name could sit there in front of a listed host: only the tests' one,
        // before their reserved host, may appear.
        if (urls.Any(m => m.Groups["user"].Success && !(m.Groups["user"].Value == ReservedUserPart && IsReservedHost(Host(m)))))
        {
            found.Add(UserPartRefusal);
        }

        return found;
    }

    // The host as written, up to the first character that ends it, less any full stop that ends the sentence around it.
    private static string Host(Match url) => url.Groups["host"].Value.TrimEnd('.');

    private static bool IsPublicHost(string host) =>
        _publicHosts.Any(listed => host.Equals(listed, StringComparison.OrdinalIgnoreCase)) || IsReservedHost(host);

    private static bool IsReservedHost(string host) => _reservedHosts.Any(reserved => host.Equals(reserved, StringComparison.OrdinalIgnoreCase));

    // What makes text read one way to a reviewer and another to a compiler, judged on whole characters (so a tag character beyond the
    // first plane counts as one): the format characters (the bidirectional controls, zero-width characters, the soft hyphen and the
    // like), control characters but tab, carriage return and line feed, the Unicode line and paragraph separators, variation selectors,
    // and the characters that look like nothing (the combining grapheme joiner and the Hangul fillers).
    private static bool Hidden(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int value = rune.Value;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || (category == UnicodeCategory.Control && value is not ('\t' or '\r' or '\n'))
                || value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF
                || value is 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0)
            {
                return true;
            }
        }

        return false;
    }

    // Everything but prose holds ASCII only, so every character in it is one a reviewer can see for what it is; prose (the README
    // and the like) may hold more, and nothing hidden.
    // A tracked file's name holds ASCII only and nothing hidden, since a name is read in review as much as a file is.
    private static bool BadName(string relative) => Hidden(relative) || !relative.All(char.IsAscii);

    private static bool AsciiOnly(string relative, string content) =>
        _proseExtensions.Contains(Path.GetExtension(relative).ToLowerInvariant()) || content.All(char.IsAscii);

    private static bool IsSensitiveName(string name)
    {
        string lower = name.ToLowerInvariant();
        return lower is ".env" or ".envrc" or "id_rsa" or "id_dsa" or "id_ecdsa" or "id_ed25519"
            || lower.StartsWith(".env.", StringComparison.Ordinal)
            || lower.EndsWith(".env", StringComparison.Ordinal)
            || new[] { ".pfx", ".p12", ".pem", ".key", ".snk", ".crt", ".cer", ".der", ".jks", ".keystore" }.Contains(Path.GetExtension(lower));
    }

    // Text by its byte-order mark (UTF-8, UTF-16 either way), else UTF-8; null for anything else with a NUL byte in it.
    private static string? Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        return bytes.AsSpan().Contains((byte)0) ? null : Encoding.UTF8.GetString(bytes);
    }

    private const string Octet = "(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])";

    // Four dotted octets of 0 to 255, so a version such as 10.0.19041.0 is not one.
    [GeneratedRegex($@"(?<![0-9]){Octet}(?:\.{Octet}){{3}}(?![0-9])")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"BEGIN [A-Z ]*(?:PRIVATE KEY|CERTIFICATE)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyMaterial();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    // The user part and the host are captured apart, so neither can hide behind the other. The host runs to the first character
    // that ends a host in a URL or in the prose around one, so anything joined to a listed host is part of what is compared; a
    // bracketed host is an IPv6 address.
    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9+.-]*://(?:(?<user>[^\s/?#@""'<>]*)@)?(?<host>\[[^\]\s]*\]?|[^\s/?#:@""'<>()\[\]{}|\\^`,;!*]+)")]
    private static partial Regex Url();

    // One of the two typefaces, by name and by the digest compiled into the agent.
    private static bool Typeface(string relative, byte[] bytes) =>
        relative.StartsWith("src/Toesig.Agent.Surfaces/Fonts/", StringComparison.Ordinal) && relative.EndsWith(".ttf", StringComparison.Ordinal)
        && _typefaces.Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
}
