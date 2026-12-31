using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Transport;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W61-S10-AC1) @ac(W61-S10-AC2) How a computer finds its own school's server (ADR-0121, as the macOS agent's ServerCardTests): the
/// address is made here from the school's short name, a server is believed only on a card that Toesig signed for that school and in its
/// dates, and it is sent nothing before that; a name nobody answers to, a server that cannot prove itself and a code of another school are
/// each said in words a parent can act on. The school's name is made up and the keys are made here; where TOESIG_SERVER_CARD_EXAMPLES names
/// the folder of the example cards that the product's own script signed, those are read too, so both sides read the same card. The request is
/// the agent's own, over TLS, to a server inside the test; nothing here touches the agent's real folders or the user's real registry keys.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ServerCardTests
{
    private const string School = "riverside";
    private static readonly DateTimeOffset _issued = new(2027, 1, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _expires = _issued.AddDays(800);
    private static readonly DateTimeOffset _day = _issued.AddDays(20);
    private static readonly string _pin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("a server's key")));
    private static readonly string _nextPin = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("the server's next key")));

    public static void Run(Harness h)
    {
        using ECDsa toesig = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Reading(h, toesig, stranger);
        Examples(h);
        Addresses(h, toesig);
        Codes(h);
        Entering(h);
        Words(h);
        Finding(h, toesig, stranger);
        Asking(h, toesig, stranger);
        Closed(h, toesig);
        TheKey(h, stranger);
        Asked(h);
#if TOESIG_DEVELOPMENT
        Whole(h, toesig, stranger);
#endif
    }

    private static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    // A card's words as the script that signs them writes them, and the card itself.
    private static string Says(string school = School, params string[] pins) =>
        $"{{\"kind\":\"toesig-server-card\",\"v\":1,\"school\":\"{school}\",\"pins\":[{string.Join(",", (pins.Length == 0 ? [_pin, _nextPin] : pins).Select(pin => $"\"{pin}\""))}],\"issued\":\"{_issued:yyyy-MM-ddTHH:mm:ssZ}\",\"expires\":\"{_expires:yyyy-MM-ddTHH:mm:ssZ}\"}}";

    private static string Sign(ECDsa key, string says)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(says);
        return $"{Convert.ToBase64String(bytes)}.{Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))}";
    }

    private static CardRefusal Refusal(string? card, IReadOnlyList<string> keys, string school = School, DateTimeOffset? now = null)
    {
        ServerCard? opened = ServerCard.Open(card, school, keys, now ?? _day, out CardRefusal refusal);
        return opened is null == (refusal != CardRefusal.None) ? refusal : throw new InvalidOperationException("a card was opened and refused at once, or neither");
    }

    // @ac(W61-S10-AC1)
    private static void Reading(Harness h, ECDsa toesig, ECDsa stranger)
    {
        h.Section("a card is believed only when Toesig signed it, for this school, in its dates (W61-S10-AC1)");

        string[] keys = [Public(toesig)];
        string card = Sign(toesig, Says());
        ServerCard? opened = ServerCard.Open(card, School, keys, _day, out _);
        h.Expect(opened is { School: School } && opened.Pins.SequenceEqual([_pin, _nextPin]) && opened.Expires == _expires, "a card signed for this school is read, with both of its pins");
        h.Equal(Refusal(Sign(stranger, Says()), keys), CardRefusal.NotSigned, "a card that another key signed is not believed");
        h.Equal(Refusal(card, []), CardRefusal.NotSigned, "and with no key in the agent no card is");
        h.Equal(Refusal(Sign(stranger, Says()), [Public(toesig), "not a key"]), CardRefusal.NotSigned, "nor is a key that cannot be read a reason to believe one");
        h.Equal(Refusal(card, ["not a key", Public(stranger), Public(toesig)]), CardRefusal.None, "a second key may be in the agent beside the first");
        h.Equal(Refusal(card, keys, "lakeside"), CardRefusal.AnotherSchool, "a good card of another school does not pass for this one");
        h.Equal(Refusal(Sign(toesig, Says("Riverside")), keys, "Riverside"), CardRefusal.AnotherSchool, "nor does one for a name that no school can have");
        h.Equal(Refusal(card, keys, now: _expires), CardRefusal.OutOfDate, "nor one that has run out");
        h.Equal(Refusal(card, keys, now: _expires.AddSeconds(-1)), CardRefusal.None, "which it has not the second before");
        h.Equal(Refusal(card, keys, now: _issued.AddDays(-2)), CardRefusal.OutOfDate, "nor one from after today");
        h.Equal(Refusal(card, keys, now: _issued.AddHours(-12)), CardRefusal.None, "a computer whose clock is some hours behind is not turned away on the day a card is made");

        string[] parts = card.Split('.');
        string changed = Convert.ToBase64String(Encoding.UTF8.GetBytes(Says(School, Convert.ToBase64String(new byte[32]), _nextPin)));
        h.Equal(Refusal($"{changed}.{parts[1]}", keys), CardRefusal.NotSigned, "a card whose pin was changed is not the one that was signed");
        string[] junk = ["", ".", "card", $"{parts[0]}.", $".{parts[1]}", $"{card}.{card}", $" {card}", $"{parts[0]}.{Convert.ToBase64String([1, 2, 3])}", $"{parts[0]}\n.{parts[1]}"];
        h.Expect(Refusal(null, keys) == CardRefusal.Unreadable && junk.All(text => Refusal(text, keys) != CardRefusal.None), "and what is not a card is refused: nothing, a part of one, two of them, or one with anything added");

        // Signed by the right key, and still not a card of ours.
        (string From, string To)[] others =
        [
            ("toesig-server-card", "something-else"), ("\"v\":1", "\"v\":2"), ("\"v\":1", "\"v\":\"1\""), ("\"pins\":[", "\"pins\":[],\"was\":["), (_pin, "short"),
            (_pin, Convert.ToBase64String(new byte[31])), ("\"school\":", "\"college\":"), ("\"issued\":\"2027", "\"issued\":\"soon"), ("\"expires\":", "\"until\":"),
        ];
        string[] taken = [.. others.Where(other => Says().Replace(other.From, other.To, StringComparison.Ordinal) is var says && (says == Says() || Refusal(Sign(toesig, says), keys) != CardRefusal.Unreadable)).Select(other => other.To)];
        h.Expect(taken.Length == 0, "signed, and still not a card: another kind, a later version, no pin, a pin that is not one, no school or a date that is not one" + (taken.Length == 0 ? "" : ": " + string.Join(", ", taken)));

        using ECDsa larger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        h.Expect(!ServerCard.IsKey(Public(larger)) && !ServerCard.IsKey(Public(toesig) + " ") && !ServerCard.IsKey(null) && ServerCard.IsKey(Public(toesig)) && Refusal(Sign(larger, Says()), [Public(larger)]) == CardRefusal.NotSigned, "a key on another curve, one with anything after it and none at all are no keys");
    }

    // @ac(W61-S10-AC1) The cards that the product's own script signed, where a run is given their folder: this repository carries no school's name.
    private static void Examples(Harness h)
    {
        if (Environment.GetEnvironmentVariable("TOESIG_SERVER_CARD_EXAMPLES") is not { Length: > 0 } folder)
        {
            return;
        }

        h.Section("the example cards that the product's own script signed, as the macOS agent reads them (W61-S10-AC1)");

        string Example(string name) => File.ReadAllText(Path.Combine(folder, name)).Trim();
        string[] keys = [Example("public-key.txt")];
        using JsonDocument says = JsonDocument.Parse(Convert.FromBase64String(Example("card.txt").Split('.')[0]));
        string school = says.RootElement.GetProperty("school").GetString() ?? "";
        DateTimeOffset issued = says.RootElement.GetProperty("issued").GetDateTimeOffset(), expires = says.RootElement.GetProperty("expires").GetDateTimeOffset();
        ServerCard? opened = ServerCard.Open(Example("card.txt"), school, keys, issued.AddDays(35), out CardRefusal refusal);
        h.Expect(opened is { Pins.Count: 2 } && opened.Configuration() is { UsesTls: true }, $"the card is read, with its two pins, and gives a configuration ({refusal})");
        h.Expect(ServerCard.Open(Example("card-by-another-key.txt"), school, keys, issued.AddDays(35), out refusal) is null && refusal == CardRefusal.NotSigned, "the one that another key signed is not believed");
        h.Expect(Refusal(Example("card.txt"), keys, "other", issued.AddDays(35)) == CardRefusal.AnotherSchool && Refusal(Example("card.txt"), keys, school, expires) == CardRefusal.OutOfDate && Refusal(Example("card.txt"), keys, school, issued.AddDays(-2)) == CardRefusal.OutOfDate, "nor is it taken for another school, once it has run out or before its day");
        h.Expect(!ServerCard.TrustedKeys.Contains(keys[0]), "and the key that signed them is not in the agent");
        h.Expect(Refusal(Example("card.txt"), ServerCard.TrustedKeys, school, issued.AddDays(35)) == CardRefusal.NotSigned && Refusal(Example("card-by-another-key.txt"), ServerCard.TrustedKeys, school, issued.AddDays(35)) == CardRefusal.NotSigned, "with the key that is in the agent every one of them is refused");
    }

    // @ac(W61-S10-AC1)
    private static void Addresses(Harness h, ECDsa toesig)
    {
        h.Section("the address is made here, always under the product's own domain (W61-S10-AC1)");

        LaunchConfiguration? where = ServerCard.Open(Sign(toesig, Says()), School, [Public(toesig)], _day, out _)?.Configuration();
        h.Expect(where is not null && where.Server.AbsoluteUri == "https" + "://api.riverside.toesig.co.za/" && where.Relay.AbsoluteUri == "wss" + "://api.riverside.toesig.co.za/ws", $"the server and the relay are the ones the school's name makes ({where?.Server}, {where?.Relay})");
        h.Expect(where is { NamedTenant: null } && where.Pins.SequenceEqual([_pin, _nextPin]), "pinned to the keys on the card, and naming no school's id, which the code decides");
        string[] names = ["", "a", "1a", "Riverside", "river-side", "river.side", "river/side", "river@side", "river side", "riverside ", "abcdefghijklmnop", "rivi" + (char)0xE8 + "re", "river" + (char)0x661, "x.example.com/#"];
        string[] made = [.. names.Where(name => ServerCard.IsShortName(name) || ServerCard.Address(name) is not null)];
        h.Expect(made.Length == 0 && !ServerCard.IsShortName(null) && ServerCard.IsShortName("ab") && ServerCard.IsShortName("abcdefghijklmn1"), "and what is not a school's short name makes no address: a capital, a dot, a slash, a letter of another script, too short or too long" + (made.Length == 0 ? "" : ": " + string.Join(", ", made)));
        h.Expect(ServerCard.TrustedKeys.All(ServerCard.IsKey), "every key in the agent, once there is one, is a key that a card can be checked with");
    }

    // @ac(W61-S10-AC1)
    private static void Codes(Harness h)
    {
        h.Section("a code names its school (W61-S10-AC1)");

        foreach (string written in new[] { "riverside-ABCD-EFGH", "Riverside-abcd-efgh", " riverside - ABCD - EFGH ", "riverside-ABCDEFGH", "RIVERSIDE-ABCD-EFGH" })
        {
            h.Expect(NamedCode.TryRead(written, out NamedCode? named) && named == new NamedCode("riverside", "ABCDEFGH") && named.Text == "riverside-ABCDEFGH" && EnrolmentClient.Sent(written) == "riverside-ABCDEFGH", $"'{written}' is Riverside's code, sent with the school in front");
        }

        string[] none = ["", "ABCD-EFGH", "ABCDEFGH", "riverside", "riverside-", "riverside-ABCD", "riverside-ABCD-EFG", "riverside-ABC-DEFGH", "riverside-ABCD-EFGH-JKLM", "river side-ABCD-EFGH", "r-ABCD-EFGH", "riverside-ABCD-EF.H", new string('a', 2000)];
        string[] read = [.. none.Where(text => NamedCode.TryRead(text, out _))];
        h.Expect(read.Length == 0 && !NamedCode.TryRead(null, out _), "and what is not a name, a dash and eight characters names none, a code alone among them" + (read.Length == 0 ? "" : ": " + string.Join(", ", read)));
        h.Expect(EnrolmentClient.Sent("abcd-efgh") == "ABCDEFGH" && EnrolmentClient.Sent("riverside-ABCD-EFG0") is null && EnrolmentClient.Sent("riverside-ABCD") is null, "a code with no name is sent as it always was, and a character no code has is sent with neither");
    }

    // @ac(W61-S10-AC1)
    private static void Entering(Harness h)
    {
        h.Section("the whole code pasted into the cells: the eight in them, the school's name kept beside them (W61-S10-AC1)");

        var entry = new EnrolmentCodeEntry();
        h.Expect(entry.Paste("Riverside-ABCD-EFGH") is null && entry.Value == "ABCDEFGH" && entry.Complete && entry.School == "riverside" && entry.Sent == "riverside-ABCDEFGH", "a paste with the name in front fills the cells and is sent with it, a phone's capital and all");
        entry.Backspace();
        _ = entry.Type("J");
        h.Expect(entry.Sent == "riverside-ABCDEFGJ", "one character put right keeps the school");
        h.Expect(entry.Paste("JKMN-PQRS") is null && entry.School is null && entry.Sent == "JKMNPQRS", "another code pasted with no name has none");
        _ = entry.Paste("riverside-ABCD-EFGH");
        for (int i = 0; i < 16; i++)
        {
            entry.Backspace();
        }

        _ = entry.Type("JKMNPQRS");
        h.Expect(entry.School is null && entry.Sent == "JKMNPQRS", "and so has one typed after the cells were emptied");
        _ = entry.Paste("riverside-ABCD-EFGH");
        h.Expect(entry.Paste("riverside-ABCD-EFG0") is { Kind: EnrolmentCodeEntry.RefusalKind.Excluded, Character: "0" } && entry.Sent == "riverside-ABCDEFGH", "a character no code has is refused after a name too, and leaves what was there");
        h.Expect(entry.Paste("WXYZ-F8FG-7R23") is { Kind: EnrolmentCodeEntry.RefusalKind.TooLong }, "three groups that are all capitals are a paste that is too long, as they always were, and not a school");
        h.Expect(entry.Paste("riverside-ABCD-EFGH-JK") is { Kind: EnrolmentCodeEntry.RefusalKind.TooLong } or { Kind: EnrolmentCodeEntry.RefusalKind.Excluded } && entry.Sent == "riverside-ABCDEFGH", "and one with more after it is refused whole");
    }

    // @ac(W61-S10-AC2) The Mac's words, each its own and none claiming that a code was used or a computer set up when it was not.
    private static void Words(Harness h)
    {
        h.Section("a name nobody answers to, a server that is not proven and another school's code, each in the Mac's words (W61-S10-AC2)");

        string Said(EnrolmentOutcome outcome, string? reason = null) => SetupCopy.ForEnrolment(new EnrolmentResult(outcome, reason));
        h.Equal(Said(EnrolmentOutcome.SchoolNotFound), "Toesig could not find a school with that short name. It is the first part of the code in the email, before the first dash. Please check it, and that this computer is connected to the internet. If it still does not work, ask the school to send the code again.", "no school by that name: what the name is, and what to check");
        h.Equal(Said(EnrolmentOutcome.ServerNotProven), "Toesig found a server for that school, but the server could not prove that it belongs to Toesig, so nothing was sent to it. Your code has not been used. Please check the short name at the front of the code. If it is right, tell the school that Toesig said this, and do not carry on until they answer.", "a server that is not proven: nothing was sent, and the school is told");
        h.Equal(Said(EnrolmentOutcome.Refused, "code_for_another_school"), "This code is from a different school from the one this computer is being set up for. The code has not been used. Please check that you have the email from the right school. If you have, ask that school how to set Toesig up for them.", "another school's code: which school to ask");
        h.Expect(EnrolmentClient.ToldApart.Contains("code_for_another_school"), "which the server's own refusal reaches");
        h.Equal(Said(EnrolmentOutcome.CardNotInTime), $"{SetupCopy.ServerTimedOut} Your code has not been sent, so it can be used again.", "a server that gave no card in time: the code never left this computer, and nothing says that it may have been used");
        h.Equal(SetupCopy.CodeBodyWithSchool, "The school emailed a code to the parent or guardian. It begins with a short name for the school, then a dash, then eight characters. It works once. You can copy the whole of it and paste it here.", "the step says what the code looks like");
        h.Equal(SetupCopy.SchoolFieldLabel, "The school's short name", "and names the field");
        string[] all = [Said(EnrolmentOutcome.SchoolNotFound), Said(EnrolmentOutcome.ServerNotProven), Said(EnrolmentOutcome.CardNotInTime), SetupCopy.CodeForAnotherSchool, SetupCopy.CodeBodyWithSchool];
        h.Expect(all.All(said => !Overclaim.Rule.IsMatch(said) && !said.Contains((char)0x2014, StringComparison.Ordinal) && !said.Contains((char)0x2013, StringComparison.Ordinal)), "none claiming more than is true, with no dash the house style forbids");
    }

    // @ac(W61-S10-AC1) @ac(W61-S10-AC2) What becomes of asking, the request's failures the ones .NET gives.
    private static void Finding(Harness h, ECDsa toesig, ECDsa stranger)
    {
        h.Section("a school's server is asked for its card and nothing else, and every way of not having one is told apart (W61-S10-AC2)");

        var said = new List<string>();
        var asked = new List<Uri>();
        (ServerCard? Card, EnrolmentOutcome Refused) Find(Func<CardAnswer> answer, string school = School)
        {
            var clock = new FixedClock(_day);
            var finder = new SchoolFinder([Public(toesig)], clock, (address, _) =>
            {
                asked.Add(address);
                return Task.FromResult(answer());
            }, said.Add);
            return finder.FindAsync(school).GetAwaiter().GetResult();
        }

        CardAnswer Card(string card, int status = 200) => new(status, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string> { ["card"] = card })));
        h.Expect(Find(() => Card(Sign(toesig, Says()))).Card is { School: School } && asked.Single().AbsoluteUri == "https" + "://api.riverside.toesig.co.za/api/enrol/server-card" && said.Single().Contains("proved that it is Toesig's", StringComparison.Ordinal), "a server with a good card is found, asked at the one address its name makes, and the log says that it proved itself");
        asked.Clear();
        h.Expect(Find(() => throw new InvalidOperationException("nobody is asked"), "river.side") == (null, EnrolmentOutcome.SchoolNotFound) && asked.Count == 0, "what is not a school's short name is asked of nobody");

        (string What, Func<CardAnswer> Answer, EnrolmentOutcome Refused)[] ways =
        [
            ("no server has that name", () => throw new HttpRequestException(HttpRequestError.NameResolutionError), EnrolmentOutcome.SchoolNotFound),
            ("no way to it", () => throw new HttpRequestException(HttpRequestError.ConnectionError), EnrolmentOutcome.Unreachable),
            ("a connection that broke in the answer", () => throw new HttpIOException(HttpRequestError.ResponseEnded), EnrolmentOutcome.Unreachable),
            ("a certificate Windows does not find good", () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "", new AuthenticationException()), EnrolmentOutcome.CertificateRefused),
            ("a handshake broken off", () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "", new IOException()), EnrolmentOutcome.ConnectionNotSetUp),
            ("no answer in time", () => throw new TaskCanceledException(), EnrolmentOutcome.CardNotInTime),
            ("a server that failed", () => Card(Sign(toesig, Says()), 503), EnrolmentOutcome.ServerError),
            ("a server asked too often", () => Card(Sign(toesig, Says()), 429), EnrolmentOutcome.TooManyTries),
            ("a server with no card", () => Card("", 404), EnrolmentOutcome.ServerNotProven),
            ("a redirect", () => Card(Sign(toesig, Says()), 302), EnrolmentOutcome.ServerNotProven),
            ("a stranger's card", () => Card(Sign(stranger, Says())), EnrolmentOutcome.ServerNotProven),
            ("another school's card", () => Card(Sign(toesig, Says("lakeside"))), EnrolmentOutcome.ServerNotProven),
            ("a page and no card", () => new CardAnswer(200, "<html></html>"u8.ToArray()), EnrolmentOutcome.ServerNotProven),
            ("an answer that is not one", () => new CardAnswer(200, "[\"card\"]"u8.ToArray()), EnrolmentOutcome.ServerNotProven),
            ("an empty answer", () => new CardAnswer(200, ReadOnlyMemory<byte>.Empty), EnrolmentOutcome.ServerNotProven),
        ];
        foreach ((string what, Func<CardAnswer> answer, EnrolmentOutcome refused) in ways)
        {
            said.Clear();
            h.Expect(Find(answer) is (null, var got) && got == refused && said.Count == 1 && said[0].Contains("api.riverside.toesig.co.za", StringComparison.Ordinal), $"{what}: {refused}, and the log says so");
        }
    }

    // @ac(W61-S10-AC1) The request itself, over TLS to a server inside the test.
    private static void Asking(Harness h, ECDsa toesig, ECDsa stranger)
    {
        h.Section("the request for a card: over TLS that Windows finds good, no redirect followed, nothing about this computer in it (W61-S10-AC1)");

        using var authority = new TestAuthority(serverName: "api.riverside.toesig.co.za");
        ServedAnswer next = new(200, "{}");
        using var server = new TestHttpsServer(authority.Server, _ => next);
        var address = new Uri("https" + "://api.riverside.toesig.co.za/api/enrol/server-card");
        CardAnswer Ask(CardRequest? request = null, Uri? at = null) => (request ?? new CardRequest(server.Connect, authority.Root)).SendAsync(at ?? address, CancellationToken.None).GetAwaiter().GetResult();

        next = new ServedAnswer(200, $"{{\"card\":\"{Sign(toesig, Says())}\"}}");
        CardAnswer good = Ask();
        ServedRequest sent = server.Requests.Single();
        h.Expect(good.Status == 200 && Encoding.UTF8.GetString(good.Body.Span) == next.Body, "the answer comes back as the server gave it");
        h.Expect(sent.Path == "/api/enrol/server-card" && sent.Headers.Count == 1 && sent.Headers["Host"] == "api.riverside.toesig.co.za", $"and the request says the server's own name and nothing else ({string.Join(", ", sent.Headers.Keys)})");
        next = new ServedAnswer(302, Location: "https" + "://api.example.invalid/");
        h.Expect(Ask().Status == 302 && server.Requests.Count == 2, "a redirect is an answer, and is not followed");
        next = new ServedAnswer(200, new string('a', CardRequest.Most + 1), NoLength: true);
        h.Expect(Ask() is { Status: 200, Body.Length: 0 }, "an answer too long to be a card is no card, and is read no further");
        next = new ServedAnswer(200, new string('a', CardRequest.Most));
        h.Equal(Ask().Body.Length, CardRequest.Most, "one of the most that is read is read whole");

        HttpRequestException? Refused(Func<CardAnswer> ask)
        {
            try
            {
                _ = ask();
                return null;
            }
            catch (HttpRequestException error)
            {
                return error;
            }
        }

        int before = server.Requests.Count;
        using var others = new TestAuthority(serverName: "api.riverside.toesig.co.za");
        h.Expect(Refused(() => Ask(new CardRequest(server.Connect, others.Root))) is { HttpRequestError: HttpRequestError.SecureConnectionError, InnerException: AuthenticationException } && server.Requests.Count == before, "a certificate from an authority that is not known is refused, and nothing is asked over that connection");
        h.Expect(Refused(() => Ask(at: new Uri("https" + "://api.lakeside.toesig.co.za/api/enrol/server-card"))) is { HttpRequestError: HttpRequestError.SecureConnectionError, InnerException: AuthenticationException } && server.Requests.Count == before, "and so is one for another name");
        next = new ServedAnswer(0);
        bool ended = false;
        try
        {
            _ = Ask(new CardRequest(server.Connect, authority.Root) { Wait = TimeSpan.FromMilliseconds(400) });
        }
        catch (OperationCanceledException)
        {
            ended = true;
        }

        h.Expect(ended && new CardRequest().Wait == TimeSpan.FromSeconds(15), "a server that says nothing is waited for no longer than the wait, fifteen seconds outside the tests");
        h.Expect(Refused(() => new CardRequest().SendAsync(new Uri("https" + "://api.example.invalid/"), CancellationToken.None).GetAwaiter().GetResult()) is { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ProxyTunnelError }, "and the request as setup makes it, for a name that nobody has, fails as a name that nobody has");
    }

    // @ac(W61-S10-AC1) The key that Toesig signs cards with is in the agent, so a setup that nobody gave a server asks for the school.
    private static void TheKey(Harness h, ECDsa stranger)
    {
        h.Section("with Toesig's key in the agent, setup opened with nothing asks for a code with the school's name in front, and a card that it did not sign is refused (W61-S10-AC1)");

        const string Toesigs = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE3VBmxN4KFO+cw0q7AShNP5oAsjgRAn3ca/ERfbkt7jIbQzMJ5rBdQRI8zS/7xB0ASwF4Ofzmds9qKmfUeyYZ+g==";
        h.Expect(ServerCard.TrustedKeys is [Toesigs] && ServerCard.IsKey(Toesigs), "the agent holds one key, Toesig's, the same as the macOS agent's");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var shown = new Notices();
            var enrolledAt = new List<LaunchConfiguration>();
            var said = new List<string>();
            string At(string name) => Path.Combine(folder, name, "launch.json");
            SetupPlace? Place(string[] args, string name) => SetupStart.Place(args, At(name), ServerCard.TrustedKeys, enrolledAt.Contains, shown, said.Add);

            h.Expect(Place(["setup"], "nothing") == new SetupPlace(null, true, null) && shown.Shown.Count == 0, "setup opened with nothing opens, and will ask for the school");
            string server = "https" + "://relay.example.invalid", relay = "wss" + "://relay.example.invalid/ws";
            h.Expect(Place(["setup", "--server", server, "--relay", relay, "--pin", _pin], "given") is { FindsServer: false, Where.Server.Host: "relay.example.invalid" }, "an address and a pin given to setup, as an installer's kit gives them, go on working");
            h.Expect(Place(["setup"], "given") == new SetupPlace(null, true, null), "an address found on the disk with no credential for it is not used: setup asks for the school");
            enrolledAt.Add(LaunchConfigurationFile.ReadForSetup(LaunchConfigurationFile.SetupPathBeside(At("given"))).Configuration!);
            h.Expect(Place(["setup"], "given") is { FindsServer: false, Where.Server.Host: "relay.example.invalid" }, "and with one it is, as before");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // The window over the steps that setup builds: the finder with the agent's own keys, and a server that shows a card a stranger signed.
        var log = new List<string>();
        var finder = new SchoolFinder(ServerCard.TrustedKeys, new FixedClock(_day), (_, _) => Task.FromResult(new CardAnswer(200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string> { ["card"] = Sign(stranger, Says()) })))), log.Add);
        var steps = new FindingSteps(finder, null, null, _ => throw new InvalidOperationException("no server was proven"), (_, _) => throw new InvalidOperationException("nothing is kept"), log.Add);
        using var ui = new InterfaceThread();
        SetupWindow window = Open(ui, steps);
        try
        {
            h.Expect(ui.Run(() => window.ControlsShown.Contains(window.SchoolField.Parent!)), "setup's window asks for the school's short name before the code");
            ui.Run(() =>
            {
                window.SchoolField.Text = School;
                window.Cells.PasteText("ABCD-EFGH");
            });
            Press(ui, window);
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.ServerNotProven && ui.Run(() => window.SchoolField.Text) == School && ui.Run(() => window.Cells.Entry.Value) == "ABCDEFGH", "a server whose card Toesig did not sign is said to be unproven, what was typed staying to be put right");
            Press(ui, window);
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.ServerNotProven && log.Count(line => line.Contains("api.riverside.toesig.co.za", StringComparison.Ordinal)) == 2, "and trying again asks the school's server again and says the same");
        }
        finally
        {
            ui.Run(window.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    // @ac(W61-S10-AC1) The way in stays closed for an agent that holds no key, and an address that was given goes on being used.
    private static void Closed(Harness h, ECDsa toesig)
    {
        h.Section("an agent that holds no key opens setup as it did; with one, only a setup that nobody gave a server finds it (W61-S10-AC1)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-place-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var shown = new Notices();
            string[] keys = [Public(toesig)];
            string server = "https" + "://relay.example.invalid", relay = "wss" + "://relay.example.invalid/ws";
            string At(string name) => Path.Combine(folder, name, "launch.json");
            var enrolledAt = new List<LaunchConfiguration>();
            var said = new List<string>();
            SetupPlace? Place(string[] args, string name, string[] held) => SetupStart.Place(args, At(name), held, enrolledAt.Contains, shown, said.Add);

            h.Expect(Place(["setup"], "nothing", []) is null && shown.Shown.SequenceEqual([(SetupLaunchCopy.CannotStartTitle, SetupLaunchCopy.CannotStart)]), "opened with nothing by an agent that holds no key, setup says that it cannot start, as it always has");
            h.Expect(Place(["setup"], "nothing", ["not a key"]) is null && shown.Shown.Count == 2, "and so with one that is not a key");
            shown.Shown.Clear();
            h.Expect(Place(["setup"], "nothing", keys) == new SetupPlace(null, true, null) && shown.Shown.Count == 0, "with a key, it opens and asks for the school");
            h.Expect(Place(["setup", "--server", server, "--relay", relay, "--pin", _pin], "given", keys) is { FindsServer: false, Where.Server.Host: "relay.example.invalid" }, "an address and a pin given to setup go on working");
            h.Expect(Place(["setup"], "given", []) is { FindsServer: false, Where.Server.Host: "relay.example.invalid" }, "and so, by an agent that holds no key, when it is opened again with nothing");
            said.Clear();
            h.Expect(Place(["setup"], "given", keys) == new SetupPlace(null, true, null) && said is [string why] && why.Contains("not enrolled there", StringComparison.Ordinal) && !why.Contains("relay.example", StringComparison.Ordinal),
                "one that holds a key goes on with an address it only finds on the disk when this computer is enrolled there: until then a parent's code would go to it unseen, so setup asks for the school, and the log says why");
            enrolledAt.Add(LaunchConfigurationFile.ReadForSetup(LaunchConfigurationFile.SetupPathBeside(At("given"))).Configuration!);
            h.Expect(Place(["setup"], "given", keys) is { FindsServer: false, Where.Server.Host: "relay.example.invalid" } && said.Count == 1, "and enrolled there, it is opened again with that server");
            h.Expect(Place(["setup", "--server", server], "half", keys) is null && shown.Shown.Count == 1, "an address with no pin is refused, and is no reason to go and find another");

            LaunchConfiguration older = LaunchConfiguration.Create(server, relay, Guid.NewGuid().ToString("D"), [_pin], null).Configuration!;
            LaunchConfigurationFile.Write(At("older"), older);
            h.Expect(Place(["setup"], "older", keys) == new SetupPlace(null, true, null), "nor does the agent's own configuration do, with no credential for its server");
            enrolledAt.Add(older);
            h.Expect(Place(["setup"], "older", keys) is { FindsServer: false } kept && kept.Where == older, "a computer set up before setup kept a record is reopened with its own server");

            LaunchConfiguration where = new ServerCard(School, [_pin], _expires).Configuration()!;
            string record = LaunchConfigurationFile.SetupPathBeside(At("found"));
            Action undo = LaunchConfigurationFile.WriteFoundUndoably(record, where, School);
            h.Expect(Place(["setup"], "found", keys) is { FindsServer: true, School: School } found && found.Where == where, "a server that an earlier setup found is known again, with the school's name");
            LaunchConfiguration lakeside = new ServerCard("lakeside", [_pin], _expires).Configuration()!;
            LaunchConfigurationFile.WriteFoundUndoably(record, lakeside, "lakeside")();
            h.Equal(LaunchConfigurationFile.ReadForSetup(record).School, School, "another school's, put back, leaves the one before");
            undo();
            h.Expect(!File.Exists(record), "and the first, put back, leaves nothing");
            _ = LaunchConfigurationFile.WriteFoundUndoably(record, where, School);
            File.WriteAllText(record, File.ReadAllText(record).Replace("api.riverside.", "api.lakeside.", StringComparison.Ordinal));
            h.Expect(LaunchConfigurationFile.ReadForSetup(record) is { Configuration: null, School: null, Problems.Count: 1 } && Place(["setup"], "found", keys) == new SetupPlace(null, true, null), "a record whose address is not the one its school's name makes was changed: it is not used, and setup asks again");
            bool refused = false;
            try
            {
                _ = LaunchConfigurationFile.WriteFoundUndoably(record, older, School);
            }
            catch (ArgumentException)
            {
                refused = true;
            }

            h.Expect(refused, "nor is one ever written");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        string setup = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "SetupMode.cs"));
        h.Expect(setup.Contains("SetupStart.Place(args, LaunchConfigurationFile.DefaultPath, ServerCard.TrustedKeys, new CredentialStore(CredentialStore.DefaultPath, log.Write).IsKept, notice, log.Write)", StringComparison.Ordinal) && setup.Contains("new SchoolFinder(log.Write)", StringComparison.Ordinal), "and setup's program asks with the keys in the agent and no others");
    }

    // @ac(W61-S10-AC1) @ac(W61-S10-AC2) Setup's own window over the flow.
    private static void Asked(Harness h)
    {
        h.Section("the code's step asks for the school where nobody gave a server, and either field takes the whole code (W61-S10-AC1)");

        using var ui = new InterfaceThread();
        var steps = new FakeSteps { Finds = true };
        SetupWindow window = Open(ui, steps);
        try
        {
            string School() => ui.Run(() => window.SchoolField.Text);
            string Cells() => ui.Run(() => window.Cells.Entry.Value);
            bool Ready() => ui.Run(() => window.ActionEnabled);
            void Put(string text) => ui.Run(() => window.SchoolField.Text = text);

            h.Expect(ui.Run(() => window.ControlsShown.Contains(window.SchoolField.Parent!) && window.KeyboardOn == window.SchoolField) || !ui.Run(() => window.SchoolField.CanFocus), "the school's short name is asked for, and the keyboard starts there");
            h.Expect(ui.Run(() => window.ControlsShown.Any(control => control.Text == SetupCopy.CodeBodyWithSchool)), "under words that say what the code looks like");
            ui.Run(() => window.Cells.PasteText("ABCD-EFGH"));
            h.Expect(!Ready(), "a whole code with no school does not open Continue");
            Put("r");
            h.Expect(!Ready(), "nor does a name that no school can have");
            Put(" Riverside ");
            h.Expect(Ready(), "a name that one can have does, a capital and spaces round it or not");
            Press(ui, window);
            h.Expect(steps.Codes.SequenceEqual(["riverside-ABCDEFGH"]), $"and the two are sent as one code ({string.Join(", ", steps.Codes)})");
            h.Expect(ui.Run(() => window.Problem) == SetupCopy.SchoolNotFound && School() == " Riverside " && Cells() == "ABCDEFGH", "a refusal is said, and what was typed stays to be put right");

            Put("lakeside-JKMN-PQRS");
            h.Expect(School() == "lakeside" && Cells() == "JKMNPQRS" && Ready(), "the whole code pasted into the school's field is taken apart");
            ui.Run(() => window.Cells.PasteText("riverside-ABCD-EFGH"));
            h.Expect(School() == "riverside" && Cells() == "ABCDEFGH" && Ready(), "and so is one pasted into the cells");
            Put("lakeside");
            ui.Run(() => window.Cells.PasteText("JKMN-PQRS"));
            Press(ui, window);
            h.Expect(School() == "lakeside" && steps.Codes[^1] == "lakeside-JKMNPQRS", "a name typed over the pasted one is the one that is sent");
            Put("riverside-ABCD-EFG0");
            h.Expect(School() == "riverside" && Cells() == "JKMNPQRS" && ui.Run(() => window.Refusal).Length > 0, "a whole code with a character no code has says so under the cells, and leaves them");
        }
        finally
        {
            ui.Run(window.Close);
        }

        steps = new FakeSteps { Finds = true, School = School };
        window = Open(ui, steps);
        try
        {
            h.Expect(ui.Run(() => window.SchoolField.Text) == School && ui.Run(() => window.KeyboardOn == window.Cells || !window.Cells.CanFocus), "a school that an earlier setup found is there already, and the keyboard starts on the code");
        }
        finally
        {
            ui.Run(window.Close);
        }

        steps = new FakeSteps();
        window = Open(ui, steps);
        try
        {
            h.Expect(!ui.Run(() => window.ControlsShown.Contains(window.SchoolField.Parent!)) && ui.Run(() => window.ControlsShown.Any(control => control.Text == SetupCopy.CodeBody)), "a setup that was given a server asks for no school");
            ui.Run(() => window.Cells.PasteText("lakeside-ABCD-EFGH"));
            Press(ui, window);
            h.Expect(steps.Codes.SequenceEqual(["lakeside-ABCDEFGH"]), "and sends the name that a pasted code had, so its server can say that it is another school's");
        }
        finally
        {
            ui.Run(window.Close);
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

#if TOESIG_DEVELOPMENT
    // @ac(W61-S10-AC1) @ac(W61-S10-AC2) The whole of it, with a server inside the test for the network and nothing else stood in for: the
    // window's flow over the finding steps, the agent's own request for the card, and Windows' own steps for the server that was found.
    private static void Whole(Harness h, ECDsa toesig, ECDsa stranger)
    {
        h.Section("from the code to the agent's own configuration, over TLS: nothing is sent before the card is good (W61-S10-AC1, development build)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-found-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var authority = new TestAuthority(serverName: "api.riverside.toesig.co.za");
        string anchor = authority.WriteRoot(folder);
        string pin = TestAuthority.PinOf(authority.Server);
        var tenant = Guid.NewGuid();
        string card = Sign(stranger, Says(School, pin)), secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var refusal = new ServedAnswer(400, "{\"error\":\"enrolment_failed\",\"reason\":\"code_for_another_school\"}");
        ServedAnswer? redeem = refusal;
        using var server = new TestHttpsServer(authority.Server, request => request.Path switch
        {
            "/api/enrol/server-card" => new ServedAnswer(200, JsonSerializer.Serialize(new Dictionary<string, string> { ["card"] = card })),
            "/api/enrol/redeem" => redeem ?? new ServedAnswer(201, $"{{\"deviceId\":\"{Guid.NewGuid()}\",\"tenantId\":\"{tenant}\",\"credential\":\"{secret}\",\"reEnrolled\":false}}"),
            _ => new ServedAnswer(404),
        });
        string launch = Path.Combine(folder, "launch.json"), record = LaunchConfigurationFile.SetupPathBeside(launch);
        string keyName = @"Software\Toesig\Tests\" + Guid.NewGuid().ToString("N");
        string[] keys = [Public(toesig)];
        var said = new List<string>();
        var connections = new List<HttpMessageInvoker>();
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(keyName);
            ISetupSteps For(LaunchConfiguration where)
            {
                var http = new HttpMessageInvoker(AgentConnections.Handler(where, said.Add, server.Connect));
                connections.Add(http);
                return new WindowsSetupSteps(where, new CredentialStore(Path.Combine(folder, "credential")), http, "0.1.0", folder, Path.Combine(folder, "native"), root, launch, new SetupBranding(Path.Combine(folder, "branding")), said.Add);
            }

            FindingSteps Steps()
            {
                SetupPlace place = SetupStart.Place(["setup"], launch, keys, new CredentialStore(Path.Combine(folder, "credential")).IsKept, new Notices(), said.Add) ?? throw new InvalidOperationException("setup does not start");
                return place.FindsServer
                    ? new FindingSteps(new SchoolFinder(keys, new FixedClock(_day), new CardRequest(server.Connect, authority.Root).SendAsync, said.Add), place.Where, place.School, For, (where, school) => LaunchConfigurationFile.WriteFoundUndoably(record, where, school), said.Add, found => found.Configuration(anchor))
                    : throw new InvalidOperationException("setup was given a server");
            }

            int Asked(string path) => server.Requests.Count(request => request.Path == path);
            var flow = new SetupFlow(Steps());
            string? Submit(string code) => flow.SubmitCodeAsync(code).GetAwaiter().GetResult();
            h.Expect(flow.ResumeAsync().GetAwaiter().GetResult() is null && flow.Step == SetupStep.Welcome && flow.Begin() && flow is { Step: SetupStep.Code, FindsServer: true, School: null } && server.Connections == 0, "setup opens at the welcome and goes on to the code, asking nobody");
            h.Expect(Submit("ABCD-EFGH") == SetupCopy.SchoolNotFound && Submit("riverside-ABCD-EFG0") == SetupCopy.ForEnrolment(new EnrolmentResult(EnrolmentOutcome.CodeNotValid)) && server.Connections == 0, "a code with no school, or with a character no code has, is asked of nobody");
            h.Expect(Submit("riverside-ABCD-EFGH") == SetupCopy.ServerNotProven && Asked("/api/enrol/server-card") == 1 && Asked("/api/enrol/redeem") == 0 && !File.Exists(record), "a server whose card a stranger signed is sent no code, and is not kept");

            card = Sign(toesig, Says(School, _nextPin));
            h.Expect(Submit("riverside-ABCD-EFGH") is { } unpinned && unpinned.StartsWith(SetupCopy.ServerNotRecognised, StringComparison.Ordinal) | unpinned.StartsWith(SetupCopy.CertificateNotAccepted, StringComparison.Ordinal) && Asked("/api/enrol/redeem") == 0 && !File.Exists(record), "a good card copied by a server that has not the key on it is no use to that server: the code does not leave, and it is not kept");

            card = Sign(toesig, Says(School, pin));
            flow = new SetupFlow(Steps());
            _ = flow.Begin();
            int cards = Asked("/api/enrol/server-card");
            h.Expect(Submit("riverside-ABCD-EFGH") == SetupCopy.CodeForAnotherSchool && Asked("/api/enrol/redeem") == 1 && !File.Exists(record), "a server that is proven is sent the code, and a refusal is said and leaves nothing behind");
            h.Expect(Submit("lakeside-ABCD-EFGH") is { } other && other.StartsWith(SetupCopy.CertificateNotAccepted, StringComparison.Ordinal) && Asked("/api/enrol/redeem") == 1, "a code of another school is not sent to the school already found: that one's own server is asked, which here has no certificate for its name");
            redeem = null;
            _ = Submit("Riverside-JKMN-PQRS");
            h.Expect(flow is { Step: SetupStep.Disclosure, School: School } && Asked("/api/enrol/server-card") == cards + 1, $"the next code is accepted, the same school's card not asked for again ({flow.Step})");
            LaunchConfiguration? agents = LaunchConfigurationFile.Read(launch).Configuration;
            h.Expect(agents is not null && agents.NamedTenant == tenant && ServerCard.IsFor(School, agents) && agents.Pins.SequenceEqual([pin]), "and the agent's own configuration names the school's server, the card's key and the school that the code decided");
            h.Expect(!said.Any(line => line.Contains("ABCD", StringComparison.OrdinalIgnoreCase) || line.Contains("JKMN", StringComparison.OrdinalIgnoreCase)), "nothing in the log holds a code");

            FindingSteps again = Steps();
            h.Expect(again.CredentialKept() && again.School == School && Asked("/api/enrol/server-card") == cards + 1, "setup opened again goes on with that server and its credential, asking for no card");
            again.ForgetCredential();
            again = Steps();
            redeem = refusal;
            card = Sign(stranger, Says(School, pin));
            int redeemed = Asked("/api/enrol/redeem");
            h.Expect(!again.CredentialKept() && again.RedeemAsync("riverside-ABCD-EFGH").GetAwaiter().GetResult().Outcome == EnrolmentOutcome.ServerNotProven && Asked("/api/enrol/redeem") == redeemed && LaunchConfigurationFile.ReadForSetup(record).School == School, "and with no credential kept, it asks for the card again before any code is sent, the school it knew still known");
        }
        finally
        {
            connections.ForEach(http => http.Dispose());
            Registry.CurrentUser.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            Directory.Delete(folder, recursive: true);
        }
    }
#endif

    // Setup's window at the code's step.
    private static SetupWindow Open(InterfaceThread ui, ISetupSteps steps)
    {
        SetupWindow window = ui.Run(() => new SetupWindow(new SetupFlow(steps), _ => { }, null, () => null, new IndicatorSettings(() => false, () => 100, () => true), () => Environment.TickCount64));
        if (!ui.Run(window.StartAsync).Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("the setup window did not start");
        }

        Press(ui, window);
        return window;
    }

    private static void Press(InterfaceThread ui, SetupWindow window)
    {
        if (!ui.Run(window.PressAsync).Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("the setup window's action did not finish");
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // What a launch's notice would show, kept for the test.
    private sealed class Notices : ILaunchNotice
    {
        public List<(string Title, string Message)> Shown { get; } = [];

        public void Show(string title, string message) => Shown.Add((title, message));
    }

    // Steps at the code, with nothing found, keeping what was sent.
    private sealed class FakeSteps : ISetupSteps
    {
        public bool Finds { get; init; }

        public string? School { get; init; }

        public bool FindsServer => Finds;

        public List<string> Codes { get; } = [];

        public bool CredentialKept() => false;

        public Task<EnrolmentResult> RedeemAsync(string code)
        {
            Codes.Add(code);
            return Task.FromResult(new EnrolmentResult(EnrolmentOutcome.SchoolNotFound));
        }

        public Task<DeviceAnswer> StatusAsync() => Task.FromResult(DeviceAnswer.NoCredential);

        public Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync() => Task.FromResult<(DeviceAnswer, Disclosure?)>((DeviceAnswer.NoCredential, null));

        public Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version) => Task.FromResult(DeviceAnswer.NoCredential);

        public IReadOnlyList<BrowserCoverage> AddToBrowsers() => [];

        public void KeepConfiguration()
        {
        }

        public void WriteStartupEntry()
        {
        }

        public void ForgetCredential()
        {
        }

        public Task RefreshBrandingAsync() => Task.CompletedTask;
    }
}
