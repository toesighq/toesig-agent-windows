using System.Text;
using System.Text.Json;

namespace Toesig.Agent.Core.Protocol;

/// <summary>What became of one message from the relay.</summary>
public abstract record InboundResult;

/// <summary>A message that passed its schema, for the agent to act on. <paramref name="Body"/> is independent of any buffer.</summary>
public sealed record AcceptedMessage(string Type, string Schema, JsonElement Body) : InboundResult;

/// <summary>
/// A message left alone: a type this agent does not know (from a newer relay, ADR-0012), counted; or one it knows and deliberately
/// ignores. <paramref name="Type"/> is reduced to letters, digits, hyphens and underscores, since the relay chose it.
/// </summary>
public sealed record IgnoredMessage(string Type, bool Known) : InboundResult;

/// <summary>A message refused before anything acted on it, with the reason, which never holds a value from the message.</summary>
public sealed record RefusedMessage(string Reason) : InboundResult;

/// <summary>
/// The check every text message from the relay passes before anything acts on it (W35-S2-AC3, ADR-0077): no larger than 1 MiB, JSON
/// that repeats no property, a <c>type</c>, and for a type the agent knows, its schema. Nothing here throws on what the relay sends.
/// </summary>
public sealed class InboundMessages
{
    /// <summary>The macOS agent's socket takes no message larger than this, its platform's default.</summary>
    public const int MaximumBytes = 1024 * 1024;

    private const int TypeShownLength = 64;

    private static readonly JsonDocumentOptions _parsing = new() { AllowDuplicateProperties = false };

    private readonly Dictionary<string, (string Name, SchemaNode Schema, bool ActedOn)> _byType = new(StringComparer.Ordinal);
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

            string[] types = [.. node.WireTypes()];
            if (types.Length == 0)
            {
                throw new SchemaLoadException($"{name} is classified as received, and its schema names no type");
            }

            foreach (string type in types)
            {
                if (!_byType.TryAdd(type, (name, node, role == MessageRole.Receives)))
                {
                    throw new SchemaLoadException($"two received messages share the type {type}");
                }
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
    public IEnumerable<string> ActedOnTypes => _byType.Where(entry => entry.Value.ActedOn).Select(entry => entry.Key);

    public InboundResult Accept(string text) => Accept(Encoding.UTF8.GetBytes(text));

    public InboundResult Accept(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.Length > MaximumBytes)
        {
            return Refuse($"a message of {utf8.Length} bytes, over the limit of {MaximumBytes}");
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
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                return Refuse("a message with no type");
            }

            string type = typeElement.GetString()!;
            if (!_byType.TryGetValue(type, out (string Name, SchemaNode Schema, bool ActedOn) known))
            {
                Interlocked.Increment(ref _unknown);
                return new IgnoredMessage(Shown(type), Known: false);
            }

            if (known.Schema.Validate(root) is { } problem)
            {
                return Refuse($"a {type} message that fails its schema: {problem}");
            }

            return known.ActedOn ? new AcceptedMessage(type, known.Name, root.Clone()) : new IgnoredMessage(type, Known: true);
        }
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
