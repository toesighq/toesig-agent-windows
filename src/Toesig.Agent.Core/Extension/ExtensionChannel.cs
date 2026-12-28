using System.Text.Json;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Extension;

/// <summary>What one frame from the extension said, once it met the protocol.</summary>
public abstract record ExtensionInbound
{
    private protected ExtensionInbound()
    {
    }
}

/// <summary>
/// A browser's extension said hello: which browser it thinks it is in, a label for a person reading the record and never what the agent
/// counts (W50-S2-AC1), and, since local protocol 1.1, whether the browser lets it run in private windows: true only when the hello says
/// JSON true, so a hello from an extension before 1.1, which does not say, reads as not allowed (W50-S3-AC1).
/// </summary>
public sealed record ExtensionHello(string Browser, string Version, bool PrivateWindows = false) : ExtensionInbound;

/// <summary>Layer 3: the VPN extensions the browser holds that are on the server's list, matched inside the browser (ADR-0036).</summary>
public sealed record ExtensionMatches(IReadOnlyList<(string Id, string Name)> Matches) : ExtensionInbound;

/// <summary>Something the extension did or saw: a request it blocked, a visit to an AI site.</summary>
public sealed record ExtensionActivity(string Kind, string Domain, string? Url, string At) : ExtensionInbound;

/// <summary>The extension's tabs, in the shape the server's tabList takes, its own fields only.</summary>
public sealed record ExtensionTabs(JsonElement Tabs) : ExtensionInbound;

/// <summary>An egress check's result: that it ran, which is all the agent needs of it.</summary>
public sealed record ExtensionEgress(string Nonce, bool Ok) : ExtensionInbound;

/// <summary>A frame that did not meet the protocol, or a type this build does not know; counted, and the connection goes on.</summary>
public sealed record ExtensionRefused(string Reason) : ExtensionInbound;

/// <summary>
/// The browser that started a connection's bridge, as Windows says (W50-S2-AC1): a browser Toesig can cover, by its program.
/// </summary>
/// <param name="Token">Which browser: chrome, edge, brave, chromium, opera, vivaldi, arc or firefox.</param>
/// <param name="Identity">The full path of the program that started the bridge, which a running browser's must be for it to be covered.</param>
/// <param name="Name">The name that program is said by ("Google Chrome", "Firefox Nightly").</param>
public sealed record BrowserOrigin(string Token, string Identity, string Name);

/// <summary>A connection that counts: a browser started it, its extension has said hello, and in a room it has spoken inside the lease.</summary>
/// <param name="Origin">The browser that started it.</param>
/// <param name="PrivateWindows">Whether its last hello said the browser lets it run in private windows.</param>
public sealed record Attachment(BrowserOrigin Origin, bool PrivateWindows);

/// <summary>
/// The agent's half of the extension's channel (W35-S14-AC3, as the macOS agent's ExtensionChannel and ExtensionServer, ADR-0037). The
/// extension is a peripheral on hardware the student owns: everything it says is an assertion, checked against the protocol's schema copy
/// before the agent acts on any of it, refused rather than repaired, and an unknown type ignored, as the two update on their own schedules.
/// Which browser a connection is from is Windows' answer, never the extension's hello, which names every Chromium browser "chrome": the
/// program that started the bridge, by its program's path (<see cref="BrowserLauncher"/>, <see cref="BrowserIdentity"/>), and only a
/// client that is the installed bridge counts (W50-S2-AC1). A connection anything else started, another edition of a browser or Tor Browser
/// included, or one whose starter has gone, is nobody's: it covers nothing, is given no room's policy and what it says is not carried. A
/// connection counts while it is open and its extension has said hello; in a room, once the room's policy has been sent for thirty seconds,
/// only while its extension has spoken in the last thirty (the Mac's lease: the extension answers every policy, renewed every ten seconds,
/// so one that stops answering is no longer counted). Whether private windows are allowed is each connection's last hello's (W50-S3-AC1);
/// the layer-3 matches are kept per connection, so two profiles of one browser never overwrite each other's. This tells an honest
/// computer's browsers apart; it is not proof against a student who controls their own computer (CLAUDE.md section 11), who can start the
/// bridge from a program of their own shown as a browser's child (BrowserLauncher; the security review of W50, S1).
/// </summary>
public sealed partial class ExtensionChannel(TimeProvider? time = null)
{
    /// <summary>The most matches one connection's finding is kept with: the report has room for a hundred findings in all.</summary>
    public const int MaximumMatches = 20;

    /// <summary>How long, in a room, a connection counts after its extension last spoke, as the Mac's lease.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, string[]> _schemas = new(StringComparer.Ordinal)
    {
        ["extHello"] = ["ExtensionHello"],
        ["extFinding"] = ["ExtensionFinding"],
        ["extActivity"] = ["ExtensionActivity"],
        ["extEgressResult"] = ["ExtensionEgressResult"],
        ["extTabs"] = ["ExtensionTabsFull", "ExtensionTabsReduced"],
    };

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Peer> _peers = [];
    private int _refused;
    private DateTimeOffset? _servingSince;
    private DateTimeOffset? _lastServed;

    /// <summary>Frames refused, for the tests and the log.</summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>A connection opened, started by <paramref name="origin"/>: null when no browser Toesig can cover started it.</summary>
    public void Opened(int connection, BrowserOrigin? origin)
    {
        lock (_gate)
        {
            _peers[connection] = new Peer(origin, _time.GetUtcNow());
        }
    }

    /// <summary>
    /// Reads one frame from connection <paramref name="connection"/>: checked against the schema copy, then remembered where it is a hello
    /// or a finding; every frame that meets the protocol is the extension speaking, for the lease.
    /// </summary>
    public ExtensionInbound Accept(int connection, byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ExtensionInbound inbound = Decode(frame);
        lock (_gate)
        {
            if (_peers.TryGetValue(connection, out Peer? peer) && inbound is not ExtensionRefused)
            {
                peer.Heard = _time.GetUtcNow();
                if (inbound is ExtensionHello hello)
                {
                    peer.Greeted = true;
                    peer.PrivateWindows = hello.PrivateWindows;
                }
                else if (inbound is ExtensionMatches matches && peer.Greeted)
                {
                    peer.Matches = matches.Matches;
                }
            }
        }

        if (inbound is ExtensionRefused)
        {
            Interlocked.Increment(ref _refused);
        }

        return inbound;
    }

    /// <summary>Whether what connection <paramref name="connection"/> says may be carried: a browser started it and its extension has said hello.</summary>
    public bool Speaks(int connection)
    {
        lock (_gate)
        {
            return _peers.TryGetValue(connection, out Peer? peer) && peer.Greeted && peer.Origin is not null;
        }
    }

    /// <summary>The browser that started connection <paramref name="connection"/>, by its token, or null when it is nobody's (W50-S2-AC3).</summary>
    public string? TokenOf(int connection)
    {
        lock (_gate)
        {
            return _peers.TryGetValue(connection, out Peer? peer) ? peer.Origin?.Token : null;
        }
    }

    /// <summary>The same browser by the name a family knows it by, for the agent's log (W60-S5-AC4), or null when it is nobody's.</summary>
    public string? NameOf(int connection)
    {
        lock (_gate)
        {
            return _peers.TryGetValue(connection, out Peer? peer) ? peer.Origin?.Name : null;
        }
    }

    /// <summary>A connection ended: what it covered and matched goes with it at once.</summary>
    public void Ended(int connection)
    {
        lock (_gate)
        {
            _ = _peers.Remove(connection);
        }
    }

    /// <summary>
    /// The room's policy was sent to the browsers: a run of policies with no gap of more than the lease is a room, and once it has run for
    /// the lease, a connection counts only while its extension has spoken inside it.
    /// </summary>
    public void PolicySent()
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (_lastServed is not { } last || now - last > Lease)
            {
                _servingSince = now;
            }

            _lastServed = now;
        }
    }

    /// <summary>Whether <paramref name="frame"/>, a frame for the extension, is a room's policy (its type "policy").</summary>
    public static bool IsPolicy(byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            using JsonDocument document = JsonDocument.Parse(frame);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "policy";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The connections that count now (W50-S2-AC1, AC3): open, started by a browser, greeted, and in a room inside the lease.</summary>
    public IReadOnlyList<Attachment> Attached()
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            bool leased = _lastServed is { } last && now - last <= Lease && _servingSince is { } since && now - since >= Lease;
            return [.. _peers.Values
                .Where(peer => peer.Greeted && peer.Origin is not null && (!leased || now - peer.Heard <= Lease))
                .Select(peer => new Attachment(peer.Origin!, peer.PrivateWindows))];
        }
    }

    /// <summary>The layer-3 matches each counting connection last sent, by the name of the browser it is in, each extension once per browser.</summary>
    public IReadOnlyList<(string Browser, string Id, string Name)> Matches()
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            bool leased = _lastServed is { } last && now - last <= Lease && _servingSince is { } since && now - since >= Lease;
            return [.. _peers.Values.Where(peer => peer.Greeted && peer.Origin is not null && (!leased || now - peer.Heard <= Lease))
                .SelectMany(peer => peer.Matches.Select(match => (Browser: peer.Origin!.Name, match.Id, match.Name)))
                .DistinctBy(match => (match.Browser, match.Id))];
        }
    }

    private sealed class Peer(BrowserOrigin? origin, DateTimeOffset opened)
    {
        public BrowserOrigin? Origin { get; } = origin;

        public bool Greeted { get; set; }

        public bool PrivateWindows { get; set; }

        public DateTimeOffset Heard { get; set; } = opened;

        public IReadOnlyList<(string Id, string Name)> Matches { get; set; } = [];
    }

    private static ExtensionInbound Decode(byte[] frame)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(frame, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typed) || typed.ValueKind != JsonValueKind.String)
            {
                return new ExtensionRefused("not a JSON object with a type");
            }

            string type = typed.GetString()!;
            if (!_schemas.TryGetValue(type, out string[]? names))
            {
                return new ExtensionRefused($"a type this build does not know");
            }

            // An inventory arriving where ADR-0036 says only matches may: refused, never read past.
            if (type == "extFinding" && root.TryGetProperty("installed", out _))
            {
                return new ExtensionRefused("a finding that carried an inventory, which ADR-0036 forbids");
            }

            if (!names.Any(name => ProtocolSchema.Embedded.Messages.TryGetValue(name, out SchemaNode? schema) && schema.ValidateInbound(root) is null))
            {
                return new ExtensionRefused($"a {type} that does not meet the schema");
            }

            return type switch
            {
                // Private windows allowed only where the hello says JSON true: absent (before local protocol 1.1) or anything else is not.
                "extHello" => new ExtensionHello(root.GetProperty("browser").GetString()!, root.GetProperty("extensionVersion").GetString()!, root.TryGetProperty("privateWindows", out JsonElement allowed) && allowed.ValueKind == JsonValueKind.True),
                "extFinding" => new ExtensionMatches(Matched(root.GetProperty("matches"))),
                "extActivity" => new ExtensionActivity(root.GetProperty("kind").GetString()!, root.GetProperty("domain").GetString()!, Text(root, "url"), root.GetProperty("at").GetString()!),
                "extEgressResult" => new ExtensionEgress(root.GetProperty("nonce").GetString()!, root.GetProperty("ok").GetBoolean()),
                _ => new ExtensionTabs(root.GetProperty("tabs").Clone()),
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return new ExtensionRefused("not JSON the protocol knows");
        }
    }

    // A finding's matches, each an extension id as the browsers make them (a Chromium store's thirty-two letters a to p; a Firefox add-on's
    // {uuid} or name@domain, as the extension's own check matches them, W50-S5-AC1), matched to the very end of the id (\z, since $ lets a
    // final line break through) and in ASCII letters alone, never by case folding, which takes the Kelvin sign for k (the second round, T3);
    // and a name a proctor reads, its surrogates dropped and then cleaned as the school's name is (ThemeBranding.CleanedText: format characters
    // dropped, so a character that reverses the text's direction cannot reorder the proctor's sentence, the security review of W50, S2; a
    // name of characters that draw nothing is none, so the finding names the match by its id, as the Mac's does, the second round, T4) and
    // its length held to layer 3's own (100, as the Mac's); anything else left out, each id once, at most twenty kept.
    private static List<(string Id, string Name)> Matched(JsonElement matches) =>
        [.. matches.EnumerateArray()
            .Select(m => (Id: Text(m, "id") ?? "", Name: Theme.ThemeBranding.CleanedText(new string([.. (Text(m, "name") ?? "").Where(c => !char.IsSurrogate(c))])) ?? ""))
            .Where(m => m.Id.Length <= 128 && (ChromiumId().IsMatch(m.Id) || FirefoxUuid().IsMatch(m.Id) || FirefoxNamed().IsMatch(m.Id)))
            .Select(m => (m.Id, LayerThree.Fitted(m.Name, LayerThree.NameLimit)))
            .DistinctBy(m => m.Id)
            .Take(MaximumMatches)];

    [System.Text.RegularExpressions.GeneratedRegex("^[a-p]{32}\\z")]
    private static partial System.Text.RegularExpressions.Regex ChromiumId();

    [System.Text.RegularExpressions.GeneratedRegex("^\\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\\}\\z")]
    private static partial System.Text.RegularExpressions.Regex FirefoxUuid();

    [System.Text.RegularExpressions.GeneratedRegex("^[a-zA-Z0-9-._]*@[a-zA-Z0-9-._]+\\z")]
    private static partial System.Text.RegularExpressions.Regex FirefoxNamed();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
