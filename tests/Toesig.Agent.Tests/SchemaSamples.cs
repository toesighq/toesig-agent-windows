using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// Builds a valid instance of a message from its schema, and every way of breaking it once (ADR-0077): each required property
/// removed, one unexpected property added, and each value replaced by one its own schema refuses (a wrong type, a value outside
/// its const or enum, a string that misses its pattern or its lengths, a number past its bounds, an array of the wrong length).
/// Each break names the path where it was made, which is where the validator must say it failed.
/// </summary>
internal static class SchemaSamples
{
    // A string sample is the first of these its schema accepts. A pattern none of them meets fails the tests: a new pattern in
    // the copy needs a sample here before the agent can be shown to follow it.
    private static readonly string[] _strings =
    [
        "7b0c9f3e-1d2a-4c5b-9e8f-0a1b2c3d4e5f", // a UUID
        "2026-12-02T01:23:45.678Z",             // a date-time
        "https://api.example.invalid/feed",     // an http or https URL
        "api.example.invalid",                  // a host name
        "#1a2b3c",                              // a colour
        "1.2.3",                                // a version
        new('a', 64),                           // a SHA-256 in hex
        "a plain sentence",                     // ordinary text
    ];

    // Strings tried, in turn, as one a pattern must refuse: punctuation, a bidirectional override, a line break after text.
    private static readonly string[] _misses = ["!", "‮", "a\n"];

    // Values tried, in turn, as a replacement the schema must refuse.
    private static readonly JsonNode?[] _strangers = [JsonValue.Create(12345), JsonValue.Create("not-a-listed-value"), JsonValue.Create(true), new JsonObject(), new JsonArray(), JsonValue.Create(1.5), null];

    public static JsonNode? Generate(SchemaNode node, string path = "")
    {
        if (node.Const is { } constant)
        {
            return JsonNode.Parse(constant.GetRawText());
        }

        if (node.Enum is { Count: > 0 } options)
        {
            return JsonNode.Parse(options[0].GetRawText());
        }

        if (node.AnyOf is { Count: > 0 } any)
        {
            return Generate(any[0], path);
        }

        if (node.OneOf is { Count: > 0 } one)
        {
            return Generate(one[0], path);
        }

        switch (node.Type)
        {
            case "object":
                var result = new JsonObject();
                foreach ((string name, SchemaNode child) in node.Properties ?? new Dictionary<string, SchemaNode>())
                {
                    result[name] = Generate(child, $"{path}/{name}");
                }

                return result;
            case "array":
                var array = new JsonArray();
                int count = Math.Max(node.MinItems ?? 0, 1);
                count = node.MaxItems is { } most ? Math.Min(count, most) : count;
                for (int i = 0; i < count; i++)
                {
                    array.Add(Generate(node.Items ?? throw new InvalidOperationException($"the array at {path} has no items schema"), $"{path}/{i}"));
                }

                return array;
            case "string":
                return JsonValue.Create(StringFor(node, path));
            case "integer":
                return JsonValue.Create((long)NumberFor(node, whole: true));
            case "number":
                return JsonValue.Create(NumberFor(node, whole: false));
            case "boolean":
                return JsonValue.Create(true);
            case "null":
                return null;
            default:
                throw new InvalidOperationException($"the schema at {path} gives nothing to build a sample from");
        }
    }

    /// <summary>Every single break of a valid instance: what was done, where, and the broken whole.</summary>
    public static List<(string What, string Path, JsonNode Broken)> Breaks(SchemaNode schema, JsonNode instance)
    {
        var breaks = new List<(string, string, JsonNode)>();
        Walk(schema, instance, [], breaks, instance);
        return breaks;
    }

    private static void Walk(SchemaNode node, JsonNode? value, List<object> at, List<(string, string, JsonNode)> breaks, JsonNode root)
    {
        string path = Pointer(at);

        // A replacement this node refuses, whatever its kind: a wrong type, a value outside its const or enum, an object or array
        // where neither belongs.
        if (_strangers.FirstOrDefault(s => node.Validate(Element(s)) is not null) is var stranger && node.Validate(Element(stranger)) is not null)
        {
            breaks.Add(("a value its schema refuses", path, Replace(root, at, stranger?.DeepClone())));
        }

        // A text of the right type that is not the one allowed, so a const or enum ignored is seen, which a wrong type is not.
        if (node.Const is { ValueKind: JsonValueKind.String } || node.Enum is [{ ValueKind: JsonValueKind.String }, ..])
        {
            breaks.Add(("outside its const or enum", path, Replace(root, at, JsonValue.Create("not-a-listed-value"))));
        }

        if (node.Const is not null || node.Enum is not null || node.AnyOf is not null || node.OneOf is not null)
        {
            return;
        }

        switch (node.Type)
        {
            case "object" when value is JsonObject obj:
                foreach (string name in node.Required)
                {
                    breaks.Add(($"{name} removed", $"{path}/{name}", Remove(root, at, name)));
                }

                breaks.Add(("an unexpected property added", path, Add(root, at, "unexpectedProperty", JsonValue.Create(1))));
                foreach ((string name, SchemaNode child) in node.Properties ?? new Dictionary<string, SchemaNode>())
                {
                    Walk(child, obj[name], [.. at, name], breaks, root);
                }

                break;
            case "array" when value is JsonArray array:
                if (node.MinItems is > 0)
                {
                    breaks.Add(("too few items", path, Replace(root, at, new JsonArray())));
                }

                if (node.MaxItems is { } most && array.Count > 0)
                {
                    var longer = new JsonArray();
                    for (int i = 0; i <= most; i++)
                    {
                        longer.Add(array[0]!.DeepClone());
                    }

                    breaks.Add(("too many items", path, Replace(root, at, longer)));
                }

                if (node.Items is not null && array.Count > 0)
                {
                    Walk(node.Items, array[0], [.. at, 0], breaks, root);
                }

                break;
            case "string":
                if (node.MinLength is > 0 and var shortest)
                {
                    breaks.Add(("too short", path, Replace(root, at, JsonValue.Create(new string('a', shortest - 1)))));
                }

                if (node.MaxLength is { } longest)
                {
                    breaks.Add(("too long", path, Replace(root, at, JsonValue.Create(new string('a', longest + 1)))));
                }

                if (node.Pattern is not null && _misses.FirstOrDefault(v => !node.Matches(v)) is { } miss)
                {
                    breaks.Add(("its pattern missed", path, Replace(root, at, JsonValue.Create(miss))));
                }

                if (node.Format == "uri")
                {
                    breaks.Add(("not an absolute URI", path, Replace(root, at, JsonValue.Create("not a uri"))));
                }

                break;
            case "integer" or "number":
                if (node.Minimum is { } minimum)
                {
                    breaks.Add(("below its minimum", path, Replace(root, at, JsonValue.Create(minimum - 1))));
                }

                if (node.Maximum is { } maximum)
                {
                    breaks.Add(("above its maximum", path, Replace(root, at, JsonValue.Create(maximum + 1))));
                }

                if (node.ExclusiveMinimum is { } floor)
                {
                    breaks.Add(("at its exclusive minimum", path, Replace(root, at, JsonValue.Create(floor))));
                }

                break;
        }
    }

    private static string StringFor(SchemaNode node, string path)
    {
        IEnumerable<string> candidates = _strings.Append(new string('a', Math.Max(node.MinLength ?? 1, 1)));
        return candidates.FirstOrDefault(candidate => node.Validate(Element(JsonValue.Create(candidate))) is null)
            ?? throw new InvalidOperationException($"no sample meets the string at {path} (pattern {node.Pattern ?? "none"}): add one to the table");
    }

    private static double NumberFor(SchemaNode node, bool whole)
    {
        double value = node.Minimum ?? (node.ExclusiveMinimum is { } floor ? (whole ? Math.Floor(floor) + 1 : floor + 0.5) : 0);
        return node.Maximum is { } most && value > most ? most : value;
    }

    public static JsonElement Element(JsonNode? node) => JsonDocument.Parse(node?.ToJsonString() ?? "null").RootElement.Clone();

    private static JsonNode Replace(JsonNode root, List<object> at, JsonNode? replacement)
    {
        JsonNode copy = root.DeepClone();
        if (at.Count == 0)
        {
            return replacement ?? JsonValue.Create(0);
        }

        JsonNode parent = Resolve(copy, at[..^1]);
        if (at[^1] is string name)
        {
            parent[name] = replacement;
        }
        else
        {
            parent[(int)at[^1]] = replacement;
        }

        return copy;
    }

    private static JsonNode Remove(JsonNode root, List<object> at, string name)
    {
        JsonNode copy = root.DeepClone();
        ((JsonObject)Resolve(copy, at)).Remove(name);
        return copy;
    }

    private static JsonNode Add(JsonNode root, List<object> at, string name, JsonNode value)
    {
        JsonNode copy = root.DeepClone();
        ((JsonObject)Resolve(copy, at))[name] = value;
        return copy;
    }

    private static JsonNode Resolve(JsonNode root, IEnumerable<object> at) =>
        at.Aggregate(root, (node, step) => (step is string name ? node[name] : node[(int)step])!);

    private static string Pointer(IEnumerable<object> at) => string.Concat(at.Select(step => $"/{step}"));
}
