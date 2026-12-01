using System.Text;
using System.Text.Json;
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
    private static readonly TimeSpan _matchLimit = TimeSpan.FromMilliseconds(100);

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

    /// <summary>The first way the value fails this schema, or null when it passes.</summary>
    public SchemaProblem? Validate(JsonElement value, string path = "")
    {
        if (Type is not null && !IsType(value, Type))
        {
            return new SchemaProblem(path, "type");
        }

        if (Const is { } constant && !JsonElement.DeepEquals(value, constant))
        {
            return new SchemaProblem(path, "const");
        }

        if (_enum is not null && !_enum.Any(option => JsonElement.DeepEquals(value, option)))
        {
            return new SchemaProblem(path, "enum");
        }

        SchemaProblem? problem = value.ValueKind switch
        {
            JsonValueKind.String => ValidateString(value.GetString()!, path),
            JsonValueKind.Number => ValidateNumber(value, path),
            JsonValueKind.Object => ValidateObject(value, path),
            JsonValueKind.Array => ValidateArray(value, path),
            _ => null,
        };
        if (problem is not null)
        {
            return problem;
        }

        if (_anyOf is not null && !_anyOf.Any(branch => branch.Validate(value, path) is null))
        {
            return new SchemaProblem(path, "anyOf");
        }

        if (_oneOf is not null && _oneOf.Count(branch => branch.Validate(value, path) is null) != 1)
        {
            return new SchemaProblem(path, "oneOf");
        }

        return null;
    }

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

    private static Regex CompilePattern(string pattern, string at)
    {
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

    private SchemaProblem? ValidateObject(JsonElement value, string path)
    {
        foreach (string name in _required)
        {
            if (!value.TryGetProperty(name, out _))
            {
                return new SchemaProblem($"{path}/{Pointer(name)}", "required");
            }
        }

        if (Closed && value.EnumerateObject().Any(p => _properties is null || !_properties.ContainsKey(p.Name)))
        {
            // The object's path, not the stranger's name: that name is the peer's choice, and never logged.
            return new SchemaProblem(path, "additionalProperties");
        }

        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (_properties?.GetValueOrDefault(property.Name) is { } schema
                && schema.Validate(property.Value, $"{path}/{Pointer(property.Name)}") is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private SchemaProblem? ValidateArray(JsonElement value, string path)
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
                if (Items.Validate(item, $"{path}/{index++}") is { } problem)
                {
                    return problem;
                }
            }
        }

        return null;
    }

    private static string Pointer(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
