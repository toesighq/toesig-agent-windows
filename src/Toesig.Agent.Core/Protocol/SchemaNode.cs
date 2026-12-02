using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Toesig.Agent.Core.Protocol;

/// <summary>Where a message failed its schema (a JSON pointer built only from the schema's own names and array indices) and which
/// keyword refused it. Never the value: the value is what a hostile peer chose.</summary>
public sealed record SchemaProblem(string Path, string Keyword)
{
    public override string ToString() => $"{Keyword} at {(Path.Length == 0 ? "/" : Path)}";
}

/// <summary>The schema itself uses something this validator does not understand, so it refuses to run on it (ADR-0077).</summary>
public sealed class SchemaLoadException : Exception
{
    public SchemaLoadException()
    {
    }

    public SchemaLoadException(string message)
        : base(message)
    {
    }

    public SchemaLoadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// One node of the protocol schema, compiled for exactly the keywords the copy uses (ADR-0077); any other keyword refuses the load.
/// It agrees with zod, which the relay runs, where zod and JSON Schema differ: string lengths count UTF-16 code units, as
/// JavaScript does; patterns match as JavaScript matches them (<c>\d</c> is <c>[0-9]</c>, and <c>$</c> is the end of the text, not
/// also the place before a final line break, as in .NET), each within a time limit; an integer is a number with no fractional part,
/// so <c>5.0</c> is one, as JavaScript reads it.
/// </summary>
public sealed class SchemaNode
{
    private static readonly HashSet<string> _keywords =
    [
        "type", "properties", "required", "additionalProperties", "const", "enum", "pattern", "format", "minLength", "maxLength",
        "minimum", "maximum", "exclusiveMinimum", "items", "minItems", "maxItems", "anyOf", "oneOf",
        "title", "default", "$schema", // annotations, which validate nothing
    ];

    private static readonly HashSet<string> _types = ["object", "string", "integer", "number", "boolean", "array", "null"];
    private static readonly HashSet<string> _formats = ["uuid", "date-time", "uri"];
    // Ample for the copy's patterns, which run in microseconds on what the relay sends, and long enough that a pause on a slow,
    // busy computer cannot turn a valid message into a refusal; a pattern that backtracks without end still stops.
    private static readonly TimeSpan _matchLimit = TimeSpan.FromSeconds(1);

    // The largest integer JavaScript holds exactly; zod's integers stop there.
    private const double MaximumSafeInteger = 9007199254740991;

    private Dictionary<string, SchemaNode>? _properties;
    private List<string> _required = [];
    private List<JsonElement>? _enum;
    private List<SchemaNode>? _anyOf;
    private List<SchemaNode>? _oneOf;

    private SchemaNode()
    {
    }

    public string? Type { get; private set; }

    public IReadOnlyDictionary<string, SchemaNode>? Properties => _properties;

    public IReadOnlyList<string> Required => _required;

    /// <summary><c>additionalProperties: false</c>, the only value the copy uses and the only one understood.</summary>
    public bool Closed { get; private set; }

    public JsonElement? Const { get; private set; }

    public IReadOnlyList<JsonElement>? Enum => _enum;

    /// <summary>The pattern as the schema writes it; <see cref="Matches"/> runs it with JavaScript's meaning.</summary>
    public string? Pattern { get; private set; }

    public string? Format { get; private set; }

    public int? MinLength { get; private set; }

    public int? MaxLength { get; private set; }

    public double? Minimum { get; private set; }

    public double? Maximum { get; private set; }

    public double? ExclusiveMinimum { get; private set; }

    public SchemaNode? Items { get; private set; }

    public int? MinItems { get; private set; }

    public int? MaxItems { get; private set; }

    public IReadOnlyList<SchemaNode>? AnyOf => _anyOf;

    public IReadOnlyList<SchemaNode>? OneOf => _oneOf;

    private Regex? CompiledPattern { get; set; }

    /// <summary>The wire types this node is the schema of: its <c>type</c> property's constant, or each alternative's.</summary>
    public IEnumerable<string> WireTypes()
    {
        if (_properties?.GetValueOrDefault("type")?.Const is { ValueKind: JsonValueKind.String } constant)
        {
            yield return constant.GetString()!;
        }

        foreach (SchemaNode branch in (_anyOf ?? []).Concat(_oneOf ?? []))
        {
            foreach (string type in branch.WireTypes())
            {
                yield return type;
            }
        }
    }

    /// <summary>Whether a string matches the pattern with JavaScript's meaning; true where there is no pattern.</summary>
    public bool Matches(string value)
    {
        if (CompiledPattern is null)
        {
            return true;
        }

        try
        {
            return CompiledPattern.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>The first way the value fails this schema, or null when it passes. Strict: a property the schema does not
    /// declare is refused, as <c>additionalProperties: false</c> says, which is right for what the agent sends.</summary>
    public SchemaProblem? Validate(JsonElement value, string path = "") => Check(value, path, inbound: false);

    /// <summary>
    /// As <see cref="Validate"/>, except that a property the schema does not declare is passed over, not refused: a newer relay
    /// adds fields an older agent ignores (the protocol's rule for a minor version, and the macOS agent's decoder ignores them
    /// too), so refusing them would strand an agent the day the relay is updated. <see cref="Known"/> then drops them.
    /// </summary>
    public SchemaProblem? ValidateInbound(JsonElement value) => Check(value, "", inbound: true);

    /// <summary>The value with only what this schema declares: undeclared properties dropped, at every depth.</summary>
    public JsonNode? Known(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object && _properties is not null && _anyOf is null && _oneOf is null)
        {
            var known = new JsonObject();
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (_properties.TryGetValue(property.Name, out SchemaNode? schema))
                {
                    known[property.Name] = schema.Known(property.Value);
                }
            }

            return known;
        }

        if (value.ValueKind == JsonValueKind.Array && Items is not null)
        {
            return new JsonArray([.. value.EnumerateArray().Select(Items.Known)]);
        }

        // An integer as a handler can read it: 5.0 and 1e2 pass as integers, as JavaScript reads them, and are written as 5 and
        // 100, so reading one as a whole number cannot throw.
        if (value.ValueKind == JsonValueKind.Number && Type == "integer" && value.TryGetDouble(out double whole))
        {
            return JsonValue.Create((long)whole);
        }

        return JsonNode.Parse(value.GetRawText());
    }

    /// <summary>
    /// Where this schema holds a shape <see cref="Known"/> cannot narrow, or null when it holds none: a union, an object that
    /// declares no properties, an array that declares no items, or a value with no type. A message the agent receives may hold none
    /// of these, or something undeclared could pass through to the handler whole.
    /// </summary>
    public string? Unnarrowable(string path = "")
    {
        if (_anyOf is not null || _oneOf is not null)
        {
            return $"a union at {Shown(path)}";
        }

        if (Type is null && Const is null && _enum is null)
        {
            return $"a value with no type at {Shown(path)}";
        }

        if (Type == "object" && _properties is null)
        {
            return $"an object that declares no properties at {Shown(path)}";
        }

        if (Type == "array" && Items is null)
        {
            return $"an array that declares no items at {Shown(path)}";
        }

        return (_properties ?? new Dictionary<string, SchemaNode>()).Select(p => p.Value.Unnarrowable($"{path}/{p.Key}")).FirstOrDefault(found => found is not null)
            ?? Items?.Unnarrowable($"{path}/items");

        static string Shown(string at) => at.Length == 0 ? "/" : at;
    }

    private SchemaProblem? Check(JsonElement value, string path, bool inbound)
    {
        if (Type is not null && !IsType(value, Type))
        {
            return new SchemaProblem(path, "type");
        }

        if (Const is { } constant && !SameValue(value, constant))
        {
            return new SchemaProblem(path, "const");
        }

        if (_enum is not null && !_enum.Any(option => SameValue(value, option)))
        {
            return new SchemaProblem(path, "enum");
        }

        SchemaProblem? problem = value.ValueKind switch
        {
            JsonValueKind.String => ValidateString(value.GetString()!, path),
            JsonValueKind.Number => ValidateNumber(value, path),
            JsonValueKind.Object => ValidateObject(value, path, inbound),
            JsonValueKind.Array => ValidateArray(value, path, inbound),
            _ => null,
        };
        if (problem is not null)
        {
            return problem;
        }

        if (_anyOf is not null && !_anyOf.Any(branch => branch.Check(value, path, inbound) is null))
        {
            return new SchemaProblem(path, "anyOf");
        }

        if (_oneOf is not null && _oneOf.Count(branch => branch.Check(value, path, inbound) is null) != 1)
        {
            return new SchemaProblem(path, "oneOf");
        }

        return null;
    }

    // Numbers as JavaScript compares them, by value: 1 and 1.0000000000000001 are the same number there, and different texts.
    private static bool SameValue(JsonElement value, JsonElement expected) =>
        value.ValueKind == JsonValueKind.Number && expected.ValueKind == JsonValueKind.Number
            ? value.TryGetDouble(out double a) && expected.TryGetDouble(out double b) && a == b
            : JsonElement.DeepEquals(value, expected);

    internal static SchemaNode Compile(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new SchemaLoadException($"{where} is not a schema object");
        }

        var node = new SchemaNode();
        foreach (JsonProperty keyword in element.EnumerateObject())
        {
            string at = $"{where}/{keyword.Name}";
            JsonElement value = keyword.Value;
            switch (keyword.Name)
            {
                case "type":
                    node.Type = value.ValueKind == JsonValueKind.String && _types.Contains(value.GetString()!)
                        ? value.GetString()
                        : throw new SchemaLoadException($"{at} is not one of the types this validator knows");
                    break;
                case "properties":
                    node._properties = value.ValueKind == JsonValueKind.Object
                        ? value.EnumerateObject().ToDictionary(p => p.Name, p => Compile(p.Value, $"{at}/{p.Name}"), StringComparer.Ordinal)
                        : throw new SchemaLoadException($"{at} is not an object");
                    break;
                case "required":
                    node._required = value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(r => r.ValueKind == JsonValueKind.String)
                        ? [.. value.EnumerateArray().Select(r => r.GetString()!)]
                        : throw new SchemaLoadException($"{at} is not a list of names");
                    break;
                case "additionalProperties":
                    node.Closed = value.ValueKind == JsonValueKind.False
                        ? true
                        : throw new SchemaLoadException($"{at} is not false, the only value this validator understands");
                    break;
                case "const":
                    node.Const = value.Clone();
                    break;
                case "enum":
                    node._enum = value.ValueKind == JsonValueKind.Array
                        ? [.. value.EnumerateArray().Select(option => option.Clone())]
                        : throw new SchemaLoadException($"{at} is not a list");
                    break;
                case "pattern":
                    node.Pattern = value.ValueKind == JsonValueKind.String ? value.GetString() : throw new SchemaLoadException($"{at} is not text");
                    node.CompiledPattern = CompilePattern(node.Pattern!, at);
                    break;
                case "format":
                    node.Format = value.ValueKind == JsonValueKind.String && _formats.Contains(value.GetString()!)
                        ? value.GetString()
                        : throw new SchemaLoadException($"{at} is not a format this validator knows");
                    break;
                case "minLength":
                    node.MinLength = Count(value, at);
                    break;
                case "maxLength":
                    node.MaxLength = Count(value, at);
                    break;
                case "minItems":
                    node.MinItems = Count(value, at);
                    break;
                case "maxItems":
                    node.MaxItems = Count(value, at);
                    break;
                case "minimum":
                    node.Minimum = Number(value, at);
                    break;
                case "maximum":
                    node.Maximum = Number(value, at);
                    break;
                case "exclusiveMinimum":
                    node.ExclusiveMinimum = Number(value, at);
                    break;
                case "items":
                    node.Items = Compile(value, at);
                    break;
                case "anyOf":
                    node._anyOf = Alternatives(value, at);
                    break;
                case "oneOf":
                    node._oneOf = Alternatives(value, at);
                    break;
                case "title" or "default" or "$schema":
                    break;
                default:
                    throw new SchemaLoadException($"{where} uses \"{keyword.Name}\", a keyword this validator does not know");
            }
        }

        // zod checks a uuid and a date-time by the pattern it writes beside the format; without one, nothing would check it.
        if (node.Format is "uuid" or "date-time" && node.Pattern is null)
        {
            throw new SchemaLoadException($"{where} has the format {node.Format} with no pattern to check it by");
        }

        return node;
    }

    /// <summary>The pattern with JavaScript's meaning of <c>$</c>: every <c>$</c> outside a character class becomes <c>\z</c>.</summary>
    internal static string JavaScriptAnchors(string pattern)
    {
        var result = new StringBuilder(pattern.Length + 4);
        bool inClass = false;
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                result.Append(c).Append(pattern[++i]);
            }
            else if (inClass)
            {
                inClass = c != ']';
                result.Append(c);
            }
            else if (c == '[')
            {
                inClass = true;
                result.Append(c);
            }
            else
            {
                result.Append(c == '$' ? @"\z" : c.ToString());
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// The first construct a pattern holds outside what JavaScript and .NET's ECMAScript mode read the same way, or null when it
    /// holds none. Allowed: escaped punctuation; <c>\d \D \w \W \b \B \n \r \t \f \v</c>; <c>\0</c> not followed by a digit;
    /// <c>\x</c> with two hex digits, <c>\u</c> with four, <c>\c</c> with a letter; and the groups <c>(?:</c>, <c>(?=</c> and
    /// <c>(?!</c>. Refused: every other escape (<c>\s</c> and <c>\p</c> are Unicode in JavaScript and not here; <c>\A</c>,
    /// <c>\Z</c>, <c>\z</c> and <c>\G</c> are anchors here and letters there), <c>.</c> outside a class (it matches the Unicode
    /// line separators here and not there), an empty class (<c>[]</c> and <c>[^]</c> parse differently) and every other
    /// <c>(?</c> group. An allowlist, so a construct nobody thought of is refused rather than half understood.
    /// </summary>
    internal static string? Unsupported(string pattern)
    {
        bool inClass = false;
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\')
            {
                if (i + 1 >= pattern.Length)
                {
                    return "a trailing backslash";
                }

                char next = pattern[++i];
                if (!char.IsAsciiLetterOrDigit(next))
                {
                    continue;
                }

                switch (next)
                {
                    case 'd' or 'D' or 'w' or 'W' or 'b' or 'B' or 'n' or 'r' or 't' or 'f' or 'v':
                        continue;
                    case '0' when i + 1 >= pattern.Length || !char.IsAsciiDigit(pattern[i + 1]):
                        continue;
                    case 'x' when Hex(pattern, i + 1, 2):
                        i += 2;
                        continue;
                    case 'u' when Hex(pattern, i + 1, 4):
                        i += 4;
                        continue;
                    case 'c' when i + 1 < pattern.Length && char.IsAsciiLetter(pattern[i + 1]):
                        i++;
                        continue;
                    default:
                        return $"the escape \\{next}";
                }
            }

            if (inClass)
            {
                inClass = c != ']';
            }
            else if (c == '[')
            {
                if (pattern.AsSpan(i).StartsWith("[]") || pattern.AsSpan(i).StartsWith("[^]"))
                {
                    return "an empty class";
                }

                inClass = true;
            }
            else if (c == '.')
            {
                return ". outside a class";
            }
            else if (c == '(' && i + 1 < pattern.Length && pattern[i + 1] == '?' && !(i + 2 < pattern.Length && pattern[i + 2] is ':' or '=' or '!'))
            {
                return "a (? group other than (?:, (?= and (?!";
            }
        }

        return null;
    }

    private static bool Hex(string text, int start, int count)
    {
        if (start + count > text.Length)
        {
            return false;
        }

        for (int i = start; i < start + count; i++)
        {
            if (!char.IsAsciiHexDigit(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static Regex CompilePattern(string pattern, string at)
    {
        if (Unsupported(pattern) is { } construct)
        {
            throw new SchemaLoadException($"{at} uses {construct}, whose meaning differs between JavaScript and .NET");
        }

        try
        {
            return new Regex(JavaScriptAnchors(pattern), RegexOptions.ECMAScript, _matchLimit);
        }
        catch (ArgumentException error)
        {
            throw new SchemaLoadException($"{at} is not a pattern this validator can run", error);
        }
    }

    private static int Count(JsonElement value, string at) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int count) && count >= 0
            ? count
            : throw new SchemaLoadException($"{at} is not a whole number of zero or more");

    private static double Number(JsonElement value, string at) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : throw new SchemaLoadException($"{at} is not a number");

    private static List<SchemaNode> Alternatives(JsonElement value, string at) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
            ? [.. value.EnumerateArray().Select((branch, index) => Compile(branch, $"{at}/{index}"))]
            : throw new SchemaLoadException($"{at} is not a list of schemas");

    private static bool IsType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n),
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double i) && double.IsFinite(i)
            && Math.Floor(i) == i && Math.Abs(i) <= MaximumSafeInteger,
        _ => false,
    };

    private SchemaProblem? ValidateString(string value, string path)
    {
        if (MinLength is { } min && value.Length < min)
        {
            return new SchemaProblem(path, "minLength");
        }

        if (MaxLength is { } max && value.Length > max)
        {
            return new SchemaProblem(path, "maxLength");
        }

        if (!Matches(value))
        {
            return new SchemaProblem(path, "pattern");
        }

        if (Format == "uri" && !Uri.TryCreate(value, UriKind.Absolute, out _))
        {
            return new SchemaProblem(path, "format");
        }

        return null;
    }

    private SchemaProblem? ValidateNumber(JsonElement value, string path)
    {
        double number = value.GetDouble();
        if (Minimum is { } min && number < min)
        {
            return new SchemaProblem(path, "minimum");
        }

        if (Maximum is { } max && number > max)
        {
            return new SchemaProblem(path, "maximum");
        }

        if (ExclusiveMinimum is { } floor && number <= floor)
        {
            return new SchemaProblem(path, "exclusiveMinimum");
        }

        return null;
    }

    private SchemaProblem? ValidateObject(JsonElement value, string path, bool inbound)
    {
        foreach (string name in _required)
        {
            if (!value.TryGetProperty(name, out _))
            {
                return new SchemaProblem($"{path}/{Pointer(name)}", "required");
            }
        }

        if (Closed && !inbound && value.EnumerateObject().Any(p => _properties is null || !_properties.ContainsKey(p.Name)))
        {
            // The object's path, not the stranger's name: that name is the peer's choice, and never logged.
            return new SchemaProblem(path, "additionalProperties");
        }

        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (_properties?.GetValueOrDefault(property.Name) is { } schema
                && schema.Check(property.Value, $"{path}/{Pointer(property.Name)}", inbound) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private SchemaProblem? ValidateArray(JsonElement value, string path, bool inbound)
    {
        int length = value.GetArrayLength();
        if (MinItems is { } min && length < min)
        {
            return new SchemaProblem(path, "minItems");
        }

        if (MaxItems is { } max && length > max)
        {
            return new SchemaProblem(path, "maxItems");
        }

        if (Items is not null)
        {
            int index = 0;
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (Items.Check(item, $"{path}/{index++}", inbound) is { } problem)
                {
                    return problem;
                }
            }
        }

        return null;
    }

    private static string Pointer(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
