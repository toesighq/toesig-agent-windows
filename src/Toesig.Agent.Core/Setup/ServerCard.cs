using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;

namespace Toesig.Agent.Core.Setup;

/// <summary>Why a card was not taken: for the log, since a parent is told the same of every one.</summary>
public enum CardRefusal
{
    None,

    /// <summary>Not a card, or one of a kind this agent does not know.</summary>
    Unreadable,

    /// <summary>Signed by nobody whose key is in this agent.</summary>
    NotSigned,

    /// <summary>A good card, for another school.</summary>
    AnotherSchool,

    /// <summary>Not yet good, or no longer.</summary>
    OutOfDate,
}

/// <summary>
/// How a computer knows its own school's server (W61-S10, ADR-0121, as the macOS agent's ServerCard). Every school has a server of its own
/// and one agent serves them all, so a parent who installs alone says which with what is in the email and nothing else: the school's short
/// name in front of the code. The computer makes the address itself, always under <see cref="Domain"/>, and asks that server for its card,
/// which says the keys its certificate may carry and is signed by Toesig with a key that is on no server. Nothing that anybody types, sends
/// or answers can take a child's computer to another place: the end of the address is here, and a server that cannot show a card for the
/// name that was typed is sent nothing.
/// </summary>
public sealed record ServerCard(string School, IReadOnlyList<string> Pins, DateTimeOffset Expires)
{
    /// <summary>Where every school's server is. Read from nowhere else.</summary>
    public const string Domain = "toesig.co.za";

    private const string DateForm = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // How far behind a family's clock may be on the day a card is made.
    private static readonly TimeSpan _clockAllowance = TimeSpan.FromDays(1);

    /// <summary>
    /// The public halves of the keys that may sign a card, base64 of the DER form: the product owner's one key, whose private half is on no
    /// server and in no repository, the same as the macOS agent's. A second may stand beside the first, so that one can be put in before
    /// the other goes. An agent with none could find no server and would open setup only with an address and a pin from whoever installs it.
    /// </summary>
    public static IReadOnlyList<string> TrustedKeys { get; } =
        ["MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE3VBmxN4KFO+cw0q7AShNP5oAsjgRAn3ca/ERfbkt7jIbQzMJ5rBdQRI8zS/7xB0ASwF4Ofzmds9qKmfUeyYZ+g=="];

    /// <summary>
    /// Reads a card for the school that was typed, or says why it is not one. The signature is checked before anything in it is looked at.
    /// </summary>
    public static ServerCard? Open(string? text, string school, IReadOnlyList<string> keys, DateTimeOffset now, out CardRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(keys);
        string[] parts = (text ?? "").Split('.');
        if (parts.Length != 2 || Exactly(parts[0]) is not { Length: > 0 } bytes || Exactly(parts[1]) is not { Length: > 0 } signature)
        {
            refusal = CardRefusal.Unreadable;
            return null;
        }

        if (!keys.Any(key => Signed(key, bytes, signature)))
        {
            refusal = CardRefusal.NotSigned;
            return null;
        }

        if (Said(bytes) is not { } says)
        {
            refusal = CardRefusal.Unreadable;
            return null;
        }

        if (!IsShortName(school) || !string.Equals(says.School, school, StringComparison.Ordinal))
        {
            refusal = CardRefusal.AnotherSchool;
            return null;
        }

        if (now < says.Issued - _clockAllowance || now >= says.Expires)
        {
            refusal = CardRefusal.OutOfDate;
            return null;
        }

        refusal = CardRefusal.None;
        return new ServerCard(school, says.Pins, says.Expires);
    }

    /// <summary>Whether a text is a key that a card can be checked with.</summary>
    public static bool IsKey(string? key)
    {
        using ECDsa? read = Key(key);
        return read is not null;
    }

    /// <summary>
    /// Two to fifteen small letters and digits beginning with a letter, and nothing else: what goes into an address is this or it goes
    /// nowhere. The same rule as the server's.
    /// </summary>
    public static bool IsShortName([NotNullWhen(true)] string? text) =>
        text is { Length: >= 2 and <= 15 } && char.IsAsciiLetterLower(text[0]) && text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));

    /// <summary>The server's address, or null for what is not a school's short name.</summary>
    public static Uri? Address(string? school) => IsShortName(school) ? new UriBuilder(Uri.UriSchemeHttps, $"api.{school}.{Domain}").Uri : null;

    /// <summary>Whether a configuration is the one that <paramref name="school"/>'s name makes: its server and its relay, and no other.</summary>
    public static bool IsFor(string school, LaunchConfiguration where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return Address(school) is { } server && where.Server == server && where.Relay == Relay(server);
    }

    /// <summary>What setup is given when an installer knows the server, made from the card instead; it names no school's id, which the code decides.</summary>
    public LaunchConfiguration? Configuration() => Configuration(trustAnchor: null);

    /// <summary>As the public one; a trust anchor is refused by a release build, and only the tests give one.</summary>
    internal LaunchConfiguration? Configuration(string? trustAnchor) =>
        Address(School) is { } server
            ? LaunchConfiguration.CreateForSetup(server.GetLeftPart(UriPartial.Authority), Relay(server).AbsoluteUri, null, [.. Pins], trustAnchor).Configuration
            : null;

    private static Uri Relay(Uri server) => new($"wss://{server.Host}/ws");

    // Base64 in its one canonical spelling, or null: .NET's reader skips whitespace, which no card has.
    private static byte[]? Exactly(string text)
    {
        byte[] buffer = new byte[(text.Length / 4 * 3) + 3];
        return Convert.TryFromBase64String(text, buffer, out int written) && string.Equals(Convert.ToBase64String(buffer, 0, written), text, StringComparison.Ordinal)
            ? buffer[..written]
            : null;
    }

    private static bool Signed(string key, byte[] bytes, byte[] signature)
    {
        using ECDsa? read = Key(key);
        try
        {
            return read is not null && read.VerifyData(bytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // A P-256 public key and nothing after it, or null: a key that cannot be read signs nothing and stops no other from being tried.
    private static ECDsa? Key(string? key)
    {
        if (key is null || Exactly(key) is not { } der)
        {
            return null;
        }

        var read = ECDsa.Create();
        try
        {
            read.ImportSubjectPublicKeyInfo(der, out int taken);
            if (taken == der.Length && read.ExportParameters(includePrivateParameters: false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value)
            {
                return read;
            }
        }
        catch (CryptographicException)
        {
            // Not a key: said by the null below.
        }

        read.Dispose();
        return null;
    }

    private static (string School, IReadOnlyList<string> Pins, DateTimeOffset Issued, DateTimeOffset Expires)? Said(byte[] bytes)
    {
        try
        {
            using JsonDocument card = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = card.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "kind") != "toesig-server-card"
                || !root.TryGetProperty("v", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1
                || Text(root, "school") is not { } school
                || Date(root, "issued") is not { } issued || Date(root, "expires") is not { } expires
                || !root.TryGetProperty("pins", out JsonElement pins) || pins.ValueKind != JsonValueKind.Array || pins.GetArrayLength() == 0)
            {
                return null;
            }

            var read = new List<string>();
            foreach (JsonElement pin in pins.EnumerateArray())
            {
                if (pin.ValueKind != JsonValueKind.String || pin.GetString() is not { Length: 44 } text || Exactly(text) is not { Length: 32 })
                {
                    return null;
                }

                read.Add(text);
            }

            return (school, read, issued, expires);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Date(JsonElement root, string name) =>
        DateTimeOffset.TryParseExact(Text(root, name), DateForm, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset date) ? date : null;
}

/// <summary>
/// A code with its school's short name in front, as a school's own server gives it out and as a parent copies it: the name, a dash and the
/// code's eight characters, in one group or in two.
/// </summary>
public sealed record NamedCode(string School, string Code)
{
    /// <summary>What is sent to the server.</summary>
    public string Text => $"{School}-{Code}";

    /// <summary>
    /// Reads one, or says that it is not one, a code with no name in front among them. The eight come back in capitals; whether each can be
    /// in a code is the cells' to say.
    /// </summary>
    public static bool TryRead(string? text, [NotNullWhen(true)] out NamedCode? named)
    {
        named = null;
        if (text is null || text.Length > EnrolmentCodeEntry.LongestInput)
        {
            return false;
        }

        string[] parts = [.. text.Trim().Split('-').Select(part => part.Trim())];
        if (parts.Length is not (2 or 3) || parts[0].ToLowerInvariant() is not { } school || !ServerCard.IsShortName(school))
        {
            return false;
        }

        string code = string.Concat(parts.Skip(1)).ToUpperInvariant();
        if (code.Length != EnrolmentCodeEntry.Length || !code.All(char.IsLetterOrDigit) || (parts.Length == 3 && parts[1].Length != EnrolmentCodeEntry.GroupLength))
        {
            return false;
        }

        named = new NamedCode(school, code);
        return true;
    }
}
