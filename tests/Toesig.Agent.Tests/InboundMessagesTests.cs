using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC3) Every inbound message is validated against the schema copy before it is acted on (ADR-0077): malformed input is
/// refused and never acted on, an unknown type is ignored and counted, and the tests read the schema itself, so a schema change the
/// agent does not follow fails here: a new message must be classified, and every constraint of every message the agent receives is
/// broken once and must be refused where it was broken.
/// </summary>
internal static class InboundMessagesTests
{
    private const string Frame = "\"$frame\": {\"protocolVersion\": \"1.16\", \"headerBytes\": 76, \"maxPayloadBytes\": 262144}";

    public static void Run(Harness h)
    {
        ProtocolSchema schema = ProtocolSchema.Embedded;
        string root = Repository.Root();

        h.Section("the schema copy: embedded byte for byte, fully understood, every message classified");

        byte[] embedded = ProtocolSchema.EmbeddedBytes();
        h.Expect(embedded.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, "protocol", "schema.json"))), "the agent carries protocol/schema.json byte for byte");
        h.Equal(Convert.ToHexStringLower(SHA256.HashData(embedded)), File.ReadAllText(Path.Combine(root, "protocol", "SHA256")).Trim(), "and its SHA-256 is the one the refresh wrote");
        h.Equal(schema.ProtocolVersion, File.ReadAllText(Path.Combine(root, "protocol", "VERSION")).Trim(), "the schema loads, every keyword in it understood, at the version in VERSION");
        string[] unclassified = [.. schema.Messages.Keys.Where(name => !ProtocolMessages.Roles.ContainsKey(name))];
        string[] vanished = [.. ProtocolMessages.Roles.Keys.Where(name => !schema.Messages.ContainsKey(name))];
        h.Expect(unclassified.Length == 0, unclassified.Length == 0 ? $"every one of the copy's {schema.Messages.Count} messages is classified" : "not classified: " + string.Join(", ", unclassified));
        h.Expect(vanished.Length == 0, vanished.Length == 0 ? "and every classified message is in the copy" : "classified but not in the copy: " + string.Join(", ", vanished));
        InboundMessages inbound = InboundMessages.ForThisAgent();
        h.Equal(inbound.ActedOnTypes.Count(), 20, "the agent acts on twenty message types from the relay, as the macOS agent does");

        h.Section("every message the agent receives: a valid one passes, and each constraint broken is refused where it was broken");

        foreach ((string name, MessageRole role) in ProtocolMessages.Roles.Where(r => r.Value is MessageRole.Receives or MessageRole.ReceivesAndIgnores).OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            SchemaNode node = schema.Messages[name];
            JsonNode instance;
            try
            {
                instance = SchemaSamples.Generate(node)!;
            }
            catch (InvalidOperationException error)
            {
                h.Expect(false, $"{name}: {error.Message}");
                continue;
            }

            InboundResult valid = inbound.Accept(instance.ToJsonString());
            bool passes = role == MessageRole.Receives
                ? valid is AcceptedMessage accepted && accepted.Schema == name
                : valid is IgnoredMessage { Known: true };
            List<(string What, string Path, JsonNode Broken)> breaks = SchemaSamples.Breaks(node, instance);
            List<string> missed = [];
            foreach ((string what, string path, JsonNode broken) in breaks)
            {
                SchemaProblem? problem = node.Validate(SchemaSamples.Element(broken));
                if (problem is null || problem.Path != path)
                {
                    missed.Add($"{what} at {(path.Length == 0 ? "/" : path)}: {(problem is null ? "accepted" : $"refused at {problem.Path}")}");
                }
            }

            // And through the inbound check itself, every break that leaves the type alone, so it is the schema that refuses it and
            // not the missing type in front of it.
            var typed = breaks.Where(b => b.Path.Length > 0 && b.Path != "/type").ToList();
            bool endToEnd = typed.Count > 0 && typed.All(b => inbound.Accept(b.Broken.ToJsonString()) is RefusedMessage);
            string verdict = $"{name}: a valid message {(role == MessageRole.Receives ? "is accepted" : "is known and left alone")}, and {breaks.Count} breaks are each refused where they were made";
            h.Expect(passes && missed.Count == 0 && endToEnd, passes && missed.Count == 0 && endToEnd
                ? verdict
                : $"{name}: {(passes ? "" : $"the valid message gave {valid}; ")}{(endToEnd ? "" : "a break got past the inbound check; ")}{string.Join("; ", missed)}");
        }

        h.Section("each pattern in the copy has a sample, so a new one fails here until it has");

        List<(string Where, SchemaNode Node)> patterned = [];
        foreach ((string name, SchemaNode node) in schema.Messages)
        {
            Collect(node, $"/{name}", patterned);
        }

        string[] unmet = [.. patterned.Where(p => !SampleMeets(p.Node)).Select(p => p.Where)];
        h.Expect(patterned.Count > 0 && unmet.Length == 0, unmet.Length == 0 ? $"{patterned.Select(p => p.Node.Pattern).Distinct().Count()} distinct patterns, each met by a sample" : "no sample meets: " + string.Join(", ", unmet.Take(5)));

        h.Section("what never reaches a schema: too large, not JSON, a repeated property, no type; and a type the agent does not know");

        long refusedBefore = inbound.Refused;
        string padded = "{\"type\": \"heartbeatAck\", \"padding\": \"" + new string('x', InboundMessages.MaximumBytes) + "\"}";
        h.Expect(inbound.Accept(padded) is RefusedMessage { Reason: var tooLarge } && tooLarge.Contains("over the limit", StringComparison.Ordinal), "a message over 1 MiB is refused unread, though it is well-formed JSON");
        h.Expect(inbound.Accept("{\"type\": \"heartbeatAck\"") is RefusedMessage, "a message that is not JSON is refused");
        h.Expect(inbound.Accept(new byte[] { 0x7B, 0x22, 0xFF, 0x22, 0x3A, 0x31, 0x7D }) is RefusedMessage, "and so is one that is not UTF-8");
        // A valid message with one property said twice, the same both times, so only the rule against repeating can refuse it.
        string validAck = SchemaSamples.Generate(schema.Messages["HeartbeatAck"])!.ToJsonString();
        h.Expect(inbound.Accept(validAck) is AcceptedMessage, "a valid heartbeat acknowledgement is accepted");
        string repeated = "{\"type\": \"heartbeatAck\", " + validAck[1..];
        h.Expect(inbound.Accept(repeated) is RefusedMessage { Reason: var why } && why.Contains("repeats a property", StringComparison.Ordinal), "and the same message with a property said twice is refused, so no two readers can disagree about it");
        h.Expect(inbound.Accept("{\"kind\": \"heartbeatAck\"}") is RefusedMessage && inbound.Accept("{\"type\": 5}") is RefusedMessage && inbound.Accept("[1]") is RefusedMessage, "and one with no type, or a type that is not text, or that is not an object");
        h.Equal(inbound.Refused - refusedBefore, 7L, "each refusal is counted");
        long unknownBefore = inbound.UnknownTypes;
        InboundResult future = inbound.Accept("{\"type\": \"somethingNewer\", \"anything\": [1, 2]}");
        h.Expect(future is IgnoredMessage { Known: false, Type: "somethingNewer" } && inbound.UnknownTypes == unknownBefore + 1, "a type the agent does not know is ignored and counted, never fatal (a newer relay)");
        h.Expect(inbound.Accept("{\"type\": \"bad\\nname\\u202e" + new string('x', 200) + "\"}") is IgnoredMessage { Type: var shown } && shown.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && shown.Length <= 64, "and its type is reduced to what is safe to log");
        h.Expect(inbound.Accept("{\"type\": \"hello\", \"anything\": 1}") is IgnoredMessage { Known: false }, "a message the agent only sends, arriving from the relay, is not one it acts on");

        h.Section("the validator agrees with zod, which the relay runs, where JSON Schema does not");

        SchemaNode id = Planted("{\"type\": \"string\", \"pattern\": \"^[0-9a-f]{4}$\"}");
        h.Expect(id.Validate(Value("\"abcd\"")) is null && id.Validate(Value("\"abcd\\n\"")) is not null, "$ is the end of the text: a value with a line break after it is refused, as JavaScript refuses it");
        SchemaNode digit = Planted("{\"type\": \"string\", \"pattern\": \"^\\\\d$\"}");
        h.Expect(digit.Validate(Value("\"2\"")) is null && digit.Validate(Value("\"\\u0662\"")) is not null, "\\d is 0 to 9 only, not a digit from another script");
        SchemaNode shortText = Planted("{\"type\": \"string\", \"minLength\": 2, \"maxLength\": 2}");
        h.Expect(shortText.Validate(Value("\"\\ud83d\\ude00\"")) is null && shortText.Validate(Value("\"\\ud83d\\ude00\\ud83d\\ude00\"")) is not null, "lengths count UTF-16 code units: one emoji is two, as JavaScript counts it");
        SchemaNode whole = Planted("{\"type\": \"integer\"}");
        h.Expect(whole.Validate(Value("5.0")) is null && whole.Validate(Value("5.5")) is not null && whole.Validate(Value("9007199254740993")) is not null, "an integer is a number with no fraction (5.0 is one) within JavaScript's exact range");
        h.Equal(SchemaNode.JavaScriptAnchors("^a$|[$]\\$"), "^a\\z|[$]\\$", "only a $ outside a class and unescaped is rewritten");
        SchemaNode address = Planted("{\"type\": \"string\", \"format\": \"uri\"}");
        h.Expect(address.Validate(Value("\"https://api.example.invalid/x\"")) is null && address.Validate(Value("\"not a uri\"")) is not null, "a uri is an absolute URI");
        SchemaNode any = Planted("{\"anyOf\": [{\"type\": \"string\", \"minLength\": 1}, {\"type\": \"null\"}]}");
        h.Expect(any.Validate(Value("\"a\"")) is null && any.Validate(Value("null")) is null && any.Validate(Value("\"\"")) is not null && any.Validate(Value("5")) is not null, "anyOf takes a value that meets any alternative, and refuses one that meets none");
        SchemaNode either = Planted("{\"oneOf\": [{\"type\": \"string\", \"maxLength\": 3}, {\"type\": \"string\", \"minLength\": 2}]}");
        h.Expect(either.Validate(Value("\"a\"")) is null && either.Validate(Value("\"abcd\"")) is null && either.Validate(Value("\"ab\"")) is not null, "oneOf takes a value that meets exactly one alternative, and refuses one that meets two");
        h.Expect(LoadFails("{\"type\": \"string\", \"contentEncoding\": \"base64\"}", "contentEncoding"), "a keyword this validator does not know refuses the whole schema");
        h.Expect(LoadFails("{\"type\": \"object\", \"additionalProperties\": true}", "additionalProperties"), "and so does any additionalProperties but false");
        h.Expect(LoadFails("{\"type\": \"string\", \"format\": \"uuid\"}", "no pattern"), "and a uuid with no pattern to check it by");
        h.Expect(LoadFails("{\"type\": \"string\", \"type\": \"integer\"}", "repeats"), "and a schema that repeats a property");
        h.Expect(LoadFails("{\"type\": [\"string\", \"null\"]}", "types"), "and a list of types, which the copy never uses");
    }

    private static void Collect(SchemaNode node, string where, List<(string, SchemaNode)> found)
    {
        if (node.Pattern is not null)
        {
            found.Add((where, node));
        }

        foreach ((string name, SchemaNode child) in node.Properties ?? new Dictionary<string, SchemaNode>())
        {
            Collect(child, $"{where}/{name}", found);
        }

        if (node.Items is not null)
        {
            Collect(node.Items, $"{where}/items", found);
        }

        foreach (SchemaNode branch in (node.AnyOf ?? []).Concat(node.OneOf ?? []))
        {
            Collect(branch, where, found);
        }
    }

    private static bool SampleMeets(SchemaNode node)
    {
        try
        {
            return SchemaSamples.Generate(node) is { } sample && node.Validate(SchemaSamples.Element(sample)) is null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static SchemaNode Planted(string messageSchema) =>
        ProtocolSchema.Load(Encoding.UTF8.GetBytes($"{{\"M\": {messageSchema}, {Frame}}}")).Messages["M"];

    private static JsonElement Value(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static bool LoadFails(string messageSchema, string because)
    {
        try
        {
            _ = Planted(messageSchema);
            return false;
        }
        catch (SchemaLoadException error)
        {
            return error.Message.Contains(because, StringComparison.Ordinal);
        }
    }
}
