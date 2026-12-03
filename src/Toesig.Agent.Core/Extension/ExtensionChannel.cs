using System.Text.Json;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Core.Extension;

/// <summary>What one frame from the extension said, once it met the protocol.</summary>
public abstract record ExtensionInbound
{
    private protected ExtensionInbound()
    {
    }
}

/// <summary>A browser's extension said hello: which browser it is in.</summary>
public sealed record ExtensionHello(string Browser, string Version) : ExtensionInbound;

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
/// The agent's half of the extension's channel (W35-S14-AC3, as the macOS agent's ExtensionChannel, ADR-0037). The extension is a
/// peripheral on hardware the student owns: everything it says is an assertion, checked against the protocol's schema copy before the
/// agent acts on any of it, refused rather than repaired, and an unknown type ignored, as the two update on their own schedules. Which
/// browser a connection is from is Windows' answer (the program that started the bridge, <see cref="BrowserLauncher"/>), never the
/// extension's hello, which names every Chromium browser "chrome"; and only a client that is the installed bridge counts. This tells an
/// honest computer's browsers apart; it is not proof against a student who controls their own computer (a program renamed, or an extension
/// of their own registered to the same bridge, could still claim coverage), as ADR-0037 says of everything on student-owned hardware. A browser counts as covered while a connection it started is open and
/// its extension has said hello (half of the coverage answer; the other half is which browsers are running); the layer-3 matches are kept
/// per connection, so two profiles of one browser never overwrite each other's.
/// </summary>
public sealed partial class ExtensionChannel
{
    /// <summary>The most matches one connection's finding is kept with: the report has room for a hundred findings in all.</summary>
    public const int MaximumMatches = 20;

    private static readonly Dictionary<string, string[]> _schemas = new(StringComparer.Ordinal)
    {
        ["extHello"] = ["ExtensionHello"],
        ["extFinding"] = ["ExtensionFinding"],
        ["extActivity"] = ["ExtensionActivity"],
        ["extEgressResult"] = ["ExtensionEgressResult"],
        ["extTabs"] = ["ExtensionTabsFull", "ExtensionTabsReduced"],
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<int, Peer> _peers = [];
    private int _refused;

    /// <summary>Frames refused, for the tests and the log.</summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>A connection opened, started by browser program <paramref name="launcher"/> (null when no browser started it).</summary>
    public void Opened(int connection, string? launcher)
    {
        lock (_gate)
        {
            _peers[connection] = new Peer(launcher);
        }
    }

    /// <summary>Reads one frame from connection <paramref name="connection"/>: checked against the schema copy, then remembered where it is a hello or a finding.</summary>
    public ExtensionInbound Accept(int connection, byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ExtensionInbound inbound = Decode(frame);
        lock (_gate)
        {
            if (_peers.TryGetValue(connection, out Peer? peer))
            {
                if (inbound is ExtensionHello)
                {
                    peer.Greeted = true;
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
            return _peers.TryGetValue(connection, out Peer? peer) && peer.Greeted && peer.Launcher is not null;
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

    /// <summary>The browser programs covered now: each with an open connection it started whose extension has said hello.</summary>
    public IReadOnlyList<string> Covering()
    {
        lock (_gate)
        {
            return [.. _peers.Values.Where(peer => peer.Greeted && peer.Launcher is not null).Select(peer => peer.Launcher!).Distinct().Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>The layer-3 matches each covering connection last sent, by the browser it is in, each extension once per browser.</summary>
    public IReadOnlyList<(string Browser, string Id, string Name)> Matches()
    {
        lock (_gate)
        {
            return [.. _peers.Values.Where(peer => peer.Greeted && peer.Launcher is not null)
                .SelectMany(peer => peer.Matches.Select(match => (Browser: BrowserLauncher.ShownFor(peer.Launcher!), match.Id, match.Name)))
                .DistinctBy(match => (match.Browser, match.Id))];
        }
    }

    private sealed class Peer(string? launcher)
    {
        public string? Launcher { get; } = launcher;

        public bool Greeted { get; set; }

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
                "extHello" => new ExtensionHello(root.GetProperty("browser").GetString()!, root.GetProperty("extensionVersion").GetString()!),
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

    // A finding's matches, each an extension id as the browsers' stores make them (thirty-two letters a to p) and a name a proctor reads,
    // its control characters dropped and its length held; anything else left out, each id once, at most twenty kept.
    private static List<(string Id, string Name)> Matched(JsonElement matches) =>
        [.. matches.EnumerateArray()
            .Select(m => (Id: Text(m, "id") ?? "", Name: new string([.. (Text(m, "name") ?? "").Where(c => !char.IsControl(c) && !char.IsSurrogate(c))]).Trim()))
            .Where(m => StoreId().IsMatch(m.Id))
            .Select(m => (m.Id, m.Name.Length > 80 ? m.Name[..80] : m.Name))
            .DistinctBy(m => m.Id)
            .Take(MaximumMatches)];

    [System.Text.RegularExpressions.GeneratedRegex("^[a-p]{32}$")]
    private static partial System.Text.RegularExpressions.Regex StoreId();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
