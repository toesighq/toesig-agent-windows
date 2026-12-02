using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Toesig.Agent.Core.Protocol;

/// <summary>What became of one message from the relay.</summary>
public abstract record InboundResult;

/// <summary>
/// A message that passed its schema, for the agent to act on. <paramref name="Body"/> holds only what the schema declares (a field a
/// newer relay added is dropped) and is independent of any buffer.
/// </summary>
public sealed record AcceptedMessage(string Type, string Schema, JsonElement Body) : InboundResult;

/// <summary>
/// A message left alone: a type this agent does not know (from a newer relay, ADR-0012), counted; or one it knows and deliberately
/// ignores. <paramref name="Type"/> is reduced to letters, digits, hyphens and underscores, since the relay chose it.
/// </summary>
public sealed record IgnoredMessage(string Type, bool Known) : InboundResult;

/// <summary>
/// A message refused before anything acted on it. <paramref name="Reason"/> names what failed (the keyword and a path built from the
/// schema's own names, and the type when it is known) and never holds a value from the message; logging it is the receive loop's.
/// </summary>
public sealed record RefusedMessage(string Reason) : InboundResult;

/// <summary>
/// The check every text message from the relay passes before anything acts on it (W35-S2-AC3, ADR-0077): no larger than 1 MiB, UTF-8,
/// JSON that repeats no property and holds no broken text and a <c>type</c>; then, for a type the agent knows, its schema, with a property
/// the schema does not declare passed over and dropped. Nothing here throws on what the relay sends. The receive loop that calls it
/// must bound its own buffer too: this refuses a message over the limit, but only once it holds one.
/// </summary>
public sealed class InboundMessages
{
    /// <summary>The macOS agent's socket takes no message larger than this, its platform's default.</summary>
    public const int MaximumBytes = 1024 * 1024;

    private const int TypeShownLength = 64;

    private static readonly JsonDocumentOptions _parsing = new() { AllowDuplicateProperties = false };

    private readonly Dictionary<string, List<(string Name, SchemaNode Schema)>> _byType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _actedOn = new(StringComparer.Ordinal);
    private long _unknown;
    private long _refused;

    /// <summary>The check for the given schema and classification; a received message the schema lacks refuses to build.</summary>
    public InboundMessages(ProtocolSchema schema, IReadOnlyDictionary<string, MessageRole> roles)
    {
        foreach ((string name, MessageRole role) in roles)
        {
            if (role is not (MessageRole.Receives or MessageRole.ReceivesAndIgnores))
            {
                continue;
            }

            if (!schema.Messages.TryGetValue(name, out SchemaNode? node))
            {
                throw new SchemaLoadException($"{name} is classified as received, and the schema has no such message");
            }

            // What Known() cannot narrow, it would pass to the handler whole, undeclared properties and all.
            if (node.Unnarrowable() is { } shape)
            {
                throw new SchemaLoadException($"{name} is classified as received and holds {shape}, which the check cannot narrow to what it declares");
            }

            string[] types = [.. node.WireTypes().Distinct(StringComparer.Ordinal)];
            if (types.Length == 0)
            {
                throw new SchemaLoadException($"{name} is classified as received, and its schema names no type");
            }

            foreach (string type in types)
            {
                // A type the copy gives more than one schema (a full and a reduced form, say) is accepted by either; both must be
                // acted on, or both ignored, or the classification says two things at once.
                bool actedOn = role == MessageRole.Receives;
                if (_actedOn.TryGetValue(type, out bool already) && already != actedOn)
                {
                    throw new SchemaLoadException($"the type {type} is classified both as acted on and as ignored");
                }

                _actedOn[type] = actedOn;
                if (!_byType.TryGetValue(type, out List<(string Name, SchemaNode Schema)>? schemas))
                {
                    schemas = [];
                    _byType[type] = schemas;
                }

                schemas.Add((name, node));
            }
        }
    }

    /// <summary>The check for this build's embedded schema and the agent's own classification.</summary>
    public static InboundMessages ForThisAgent() => new(ProtocolSchema.Embedded, ProtocolMessages.Roles);

    /// <summary>Messages of a type this agent does not know, ignored and counted.</summary>
    public long UnknownTypes => Interlocked.Read(ref _unknown);

    /// <summary>Messages refused before anything acted on them.</summary>
    public long Refused => Interlocked.Read(ref _refused);

    /// <summary>The types the agent acts on, for the code that hands each to its handler.</summary>
    public IEnumerable<string> ActedOnTypes => _actedOn.Where(entry => entry.Value).Select(entry => entry.Key);

    public InboundResult Accept(string text)
    {
        // A UTF-16 unit is never less than one UTF-8 byte, so a text this long is over the limit before it is encoded.
        return text.Length > MaximumBytes
            ? Refuse($"a message of at least {text.Length} bytes, over the limit of {MaximumBytes}")
            : Accept(Encoding.UTF8.GetBytes(text));
    }

    public InboundResult Accept(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.Length > MaximumBytes)
        {
            return Refuse($"a message of {utf8.Length} bytes, over the limit of {MaximumBytes}");
        }

        // JSON's parser checks the structure, not the text inside strings, so a broken byte would surface later as a throw.
        if (!Utf8.IsValid(utf8.Span))
        {
            return Refuse("a message that is not UTF-8");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8, _parsing);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return Refuse("a message that is not valid JSON, or repeats a property");
        }

        using (document)
        {
            // A lone surrogate escape (a high half with no low half after it) is valid JSON and not valid text, and reading it throws.
            // Refused, where JavaScript would carry it: nothing the relay sends needs one. Found by reading every name and string first,
            // so nothing else that goes wrong can pass for it.
            if (HoldsBrokenText(document.RootElement))
            {
                return Refuse("a message holding text that is not valid Unicode");
            }

            try
            {
                return Check(document.RootElement);
            }
            catch (Exception)
            {
                // Not something a message should be able to cause; refused and counted rather than thrown, and named for what it is.
                return Refuse("a message the check could not handle");
            }
        }
    }

    private static bool HoldsBrokenText(JsonElement element)
    {
        try
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    _ = element.GetString();
                    return false;
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        _ = property.Name;
                        if (HoldsBrokenText(property.Value))
                        {
                            return true;
                        }
                    }

                    return false;
                case JsonValueKind.Array:
                    return element.EnumerateArray().Any(HoldsBrokenText);
                default:
                    return false;
            }
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private InboundResult Check(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            return Refuse("a message with no type");
        }

        string type = typeElement.GetString()!;
        if (!_byType.TryGetValue(type, out List<(string Name, SchemaNode Schema)>? schemas))
        {
            Interlocked.Increment(ref _unknown);
            return new IgnoredMessage(Shown(type), Known: false);
        }

        // Of the schemas the message passes, the one that declares the most of what it holds: with undeclared properties passed
        // over, a reduced form would otherwise take a full message and drop half of it.
        SchemaProblem? first = null;
        (string Name, SchemaNode Schema)? best = null;
        int bestKept = -1;
        foreach ((string name, SchemaNode schema) in schemas)
        {
            if (schema.ValidateInbound(root) is { } problem)
            {
                first ??= problem;
                continue;
            }

            int kept = root.EnumerateObject().Count(p => schema.Properties?.ContainsKey(p.Name) ?? false);
            if (kept > bestKept)
            {
                (best, bestKept) = ((name, schema), kept);
            }
        }

        if (best is not { } chosen)
        {
            return Refuse($"a {type} message that fails its schema: {first}");
        }

        if (!_actedOn[type])
        {
            return new IgnoredMessage(type, Known: true);
        }

        using JsonDocument known = JsonDocument.Parse(chosen.Schema.Known(root)!.ToJsonString());
        return new AcceptedMessage(type, chosen.Name, known.RootElement.Clone());
    }

    private RefusedMessage Refuse(string reason)
    {
        Interlocked.Increment(ref _refused);
        return new RefusedMessage(reason);
    }

    // A type the relay chose, made safe to log: letters, digits, hyphens and underscores, and not too long.
    private static string Shown(string type)
    {
        string safe = new([.. type.Take(TypeShownLength).Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')]);
        return safe.Length == 0 ? "(unprintable)" : safe;
    }
}
