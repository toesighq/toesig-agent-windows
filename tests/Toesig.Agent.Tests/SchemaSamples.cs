using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>One way of breaking a valid instance: what was done, where, the keyword that must refuse it (null where several
/// could), and the broken whole.</summary>
internal sealed record Break(string What, string Path, string? Keyword, JsonNode Broken);

/// <summary>Another valid instance, which must be accepted too: an optional property left out, another enum member, a bound met
/// exactly.</summary>
internal sealed record Variant(string What, JsonNode Valid);

/// <summary>
/// Builds a valid instance of a message from its schema (ADR-0077), the other valid instances a validator could wrongly refuse, and
/// the ways of breaking it once: each required property removed, one unexpected property added, a value of the wrong kind, a value
/// outside its const or enum, a string that misses its pattern or crosses a length (keeping the pattern where a string can), a number
/// past each bound, an array too short or too long and the second item of an array broken. Each break names the path where it was
/// made and the keyword that must refuse it there.
/// </summary>
internal static class SchemaSamples
{
    // Arrays longer than this are not built out to their maximum: the bound is shown on the shorter ones.
    private const int LongestArrayBuilt = 64;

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
    private static readonly string[] _misses = ["!", ((char)0x202E).ToString(), "a\n"];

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

    public static List<Break> Breaks(SchemaNode schema, JsonNode instance)
    {
        var breaks = new List<Break>();
        WalkBreaks(schema, instance, [], breaks, instance);
        return breaks;
    }

    public static List<Variant> Variants(SchemaNode schema, JsonNode instance)
    {
        var variants = new List<Variant>();
        WalkVariants(schema, instance, [], variants, instance);
        return variants;
    }

    private static void WalkBreaks(SchemaNode node, JsonNode? value, List<object> at, List<Break> breaks, JsonNode root)
    {
        string path = Pointer(at);

        // A value of another kind than the schema's type, built from the type alone: never chosen by asking the validator, so one
        // that took every kind would be seen, not spared its test.
        if (WrongKind(node) is { } wrong)
        {
            breaks.Add(new Break("a value of the wrong kind", path, "type", Replace(root, at, wrong)));
        }

        // A text of the right kind that is not the one allowed, so a const or enum ignored is seen, which a wrong kind is not.
        if (node.Const is { ValueKind: JsonValueKind.String } || node.Enum is [{ ValueKind: JsonValueKind.String }, ..])
        {
            breaks.Add(new Break("outside its const or enum", path, node.Const is not null ? "const" : "enum", Replace(root, at, JsonValue.Create("not-a-listed-value"))));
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
                    breaks.Add(new Break($"{name} removed", $"{path}/{name}", "required", Remove(root, at, name)));
                }

                breaks.Add(new Break("an unexpected property added", path, "additionalProperties", Add(root, at, "unexpectedProperty", JsonValue.Create(1))));
                foreach ((string name, SchemaNode child) in node.Properties ?? new Dictionary<string, SchemaNode>())
                {
                    WalkBreaks(child, obj[name], [.. at, name], breaks, root);
                }

                break;
            case "array" when value is JsonArray array:
                if (node.MinItems is > 0)
                {
                    breaks.Add(new Break("too few items", path, "minItems", Replace(root, at, new JsonArray())));
                }

                if (node.MaxItems is { } most && array.Count > 0)
                {
                    breaks.Add(new Break("too many items", path, "maxItems", Replace(root, at, Repeat(array[0]!, most + 1))));
                }

                if (node.Items is not null && array.Count > 0)
                {
                    WalkBreaks(node.Items, array[0], [.. at, 0], breaks, root);

                    // The second item broken, so a validator that stops after the first is seen.
                    if (node.MaxItems is not < 2 && WrongKind(node.Items) is { } bad)
                    {
                        var two = new JsonArray(array[0]!.DeepClone(), bad);
                        breaks.Add(new Break("its second item of the wrong kind", $"{path}/1", "type", Replace(root, at, two)));
                    }
                }

                break;
            case "string":
                if (node.MinLength is > 0 and var shortest)
                {
                    breaks.Add(new Break("too short", path, "minLength", Replace(root, at, JsonValue.Create(StringOfLength(node, shortest - 1)))));
                }

                if (node.MaxLength is { } longest)
                {
                    breaks.Add(new Break("too long", path, "maxLength", Replace(root, at, JsonValue.Create(StringOfLength(node, longest + 1)))));
                }

                if (node.Pattern is not null && _misses.FirstOrDefault(v => !node.Matches(v)) is { } miss && (node.MinLength ?? 0) <= miss.Length && miss.Length <= (node.MaxLength ?? int.MaxValue))
                {
                    breaks.Add(new Break("its pattern missed", path, "pattern", Replace(root, at, JsonValue.Create(miss))));
                }

                if (node.Format == "uri")
                {
                    breaks.Add(new Break("not an absolute URI", path, "format", Replace(root, at, JsonValue.Create("not a uri"))));
                }

                break;
            case "integer" or "number":
                if (node.Minimum is { } minimum)
                {
                    // A minimum at JavaScript's smallest exact integer is reached by the integer check first, as the largest is below.
                    breaks.Add(new Break("below its minimum", path, node.Type == "integer" && minimum <= -9007199254740991 ? "type" : "minimum", Replace(root, at, JsonValue.Create(minimum - 1))));
                }

                // A maximum at JavaScript's largest exact integer is reached by the integer check first, at the same path.
                if (node.Maximum is { } maximum)
                {
                    breaks.Add(new Break("above its maximum", path, node.Type == "integer" && maximum >= 9007199254740991 ? "type" : "maximum", Replace(root, at, JsonValue.Create(maximum + 1))));
                }

                if (node.ExclusiveMinimum is { } floor)
                {
                    breaks.Add(new Break("at its exclusive minimum", path, "exclusiveMinimum", Replace(root, at, JsonValue.Create(floor))));
                }

                break;
        }
    }

    private static void WalkVariants(SchemaNode node, JsonNode? value, List<object> at, List<Variant> variants, JsonNode root)
    {
        string path = Pointer(at);
        if (node.Enum is { Count: > 1 } options)
        {
            foreach (JsonElement option in options.Skip(1))
            {
                variants.Add(new Variant($"{path} as {option.GetRawText()}", Replace(root, at, JsonNode.Parse(option.GetRawText()))));
            }
        }

        if (node.Const is not null || node.Enum is not null || node.AnyOf is not null || node.OneOf is not null)
        {
            return;
        }

        switch (node.Type)
        {
            case "object" when value is JsonObject obj:
                foreach ((string name, SchemaNode child) in node.Properties ?? new Dictionary<string, SchemaNode>())
                {
                    if (!node.Required.Contains(name, StringComparer.Ordinal))
                    {
                        variants.Add(new Variant($"{path}/{name} left out", Remove(root, at, name)));
                    }

                    WalkVariants(child, obj[name], [.. at, name], variants, root);
                }

                break;
            case "array" when value is JsonArray array && array.Count > 0:
                if (node.MaxItems is { } most and > 1 and <= LongestArrayBuilt)
                {
                    variants.Add(new Variant($"{path} at its most items", Replace(root, at, Repeat(array[0]!, most))));
                }

                if (node.Items is not null)
                {
                    WalkVariants(node.Items, array[0], [.. at, 0], variants, root);
                }

                break;
            // Judged by the schema's own numbers and pattern, never by the validator under test: a validator wrong at its upper
            // bound would otherwise take its own test away.
            case "string" when node.MaxLength is { } longest && StringOfLength(node, longest) is { } full && full.Length == longest
                && node.Matches(full) && (node.Format != "uri" || Uri.TryCreate(full, UriKind.Absolute, out _)):
                variants.Add(new Variant($"{path} at its longest", Replace(root, at, JsonValue.Create(full))));
                break;
            case "integer" or "number" when node.Maximum is { } maximum && maximum < 9007199254740991:
                double top = node.Type == "integer" ? Math.Floor(maximum) : maximum;
                if (top >= (node.Minimum ?? double.MinValue) && top > (node.ExclusiveMinimum ?? double.MinValue))
                {
                    variants.Add(new Variant($"{path} at its maximum", Replace(root, at, JsonValue.Create(top))));
                }

                break;
        }
    }

    // A string of exactly the length asked for, meeting the node's pattern where padding a sample can do it, so a length break
    // fails on its length alone; plain letters where no padding keeps the pattern.
    private static string StringOfLength(SchemaNode node, int length)
    {
        string sample = StringFor(node, "");
        if (sample.Length <= length)
        {
            string padding = new('a', length - sample.Length);
            foreach (string candidate in new[] { padding + sample, sample + padding })
            {
                if (node.Matches(candidate))
                {
                    return candidate;
                }
            }
        }
        else if (node.Matches(sample[..length]))
        {
            return sample[..length];
        }

        return new string('a', length);
    }

    /// <summary>The first sample that meets the string's pattern, lengths and format, judged by those alone, never by the validator.</summary>
    public static string StringFor(SchemaNode node, string path)
    {
        IEnumerable<string> candidates = _strings.Append(new string('a', Math.Max(node.MinLength ?? 1, 1)));
        return candidates.FirstOrDefault(candidate => node.Matches(candidate)
                && candidate.Length >= (node.MinLength ?? 0) && candidate.Length <= (node.MaxLength ?? int.MaxValue)
                && (node.Format != "uri" || Uri.TryCreate(candidate, UriKind.Absolute, out _)))
            ?? throw new InvalidOperationException($"no sample meets the string at {path} (pattern {node.Pattern ?? "none"}): add one to the table");
    }

    // A value of a different JSON kind from the node's type, built from the type alone.
    private static JsonNode? WrongKind(SchemaNode node) => node.Type switch
    {
        "string" => JsonValue.Create(12345),
        "integer" or "number" or "boolean" or "null" => JsonValue.Create("a value of the wrong kind"),
        "array" => new JsonObject(),
        "object" => new JsonArray(),
        _ => null,
    };

    private static double NumberFor(SchemaNode node, bool whole)
    {
        double value = node.Minimum ?? (node.ExclusiveMinimum is { } floor ? (whole ? Math.Floor(floor) + 1 : floor + 0.5) : 0);
        return node.Maximum is { } most && value > most ? most : value;
    }

    public static JsonElement Element(JsonNode? node) => JsonDocument.Parse(node?.ToJsonString() ?? "null").RootElement.Clone();

    private static JsonArray Repeat(JsonNode item, int count) => new([.. Enumerable.Range(0, count).Select(_ => item.DeepClone())]);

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
