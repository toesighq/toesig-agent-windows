using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toesig.Agent.Core.Protocol;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S2-AC3) Every inbound message is checked against the schema copy before anything acts on it (ADR-0077): malformed input
/// is refused and never acted on and an unknown type is ignored and counted; the tests read the schema itself, so a schema change
/// the agent does not follow fails here. A new message must be classified. The valid forms of every message the agent receives
/// (each optional property left out, each enum member, each bound met exactly) must be accepted, and the body handed on must be what
/// they declare. Each break (each required property removed, a value of the wrong kind, a const or enum missed, a pattern missed,
/// a length or bound crossed, an array's length or second item wrong) must be refused where it was made, by the keyword that holds
/// it, through the inbound check too. A property the schema does not declare is accepted and dropped, as a newer relay's extra
/// field must be.
/// </summary>
internal static class InboundMessagesTests
{
    // The copy's own frame description, whole, beside each planted message: a schema without one does not load.
    private static readonly string _frame = "\"$frame\": " + EmbeddedFrame();

    public static void Run(Harness h)
    {
        ProtocolSchema schema = ProtocolSchema.Embedded;
        string root = Repository.Root();

        h.Section("the schema copy: embedded byte for byte, fully understood, every message classified");

        byte[] embedded = ProtocolSchema.EmbeddedBytes();
        h.Expect(embedded.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, "protocol", "schema.json"))), "the agent carries protocol/schema.json byte for byte");
        h.Equal(Convert.ToHexStringLower(SHA256.HashData(embedded)), File.ReadAllText(Path.Combine(root, "protocol", "SHA256")).Trim(), "and its SHA-256 is the one the refresh wrote");
        h.Equal(schema.ProtocolVersion, File.ReadAllText(Path.Combine(root, "protocol", "VERSION")).Trim(), "the schema loads, every keyword and pattern in it understood, at the version in VERSION");
        string[] unclassified = [.. schema.Messages.Keys.Where(name => !ProtocolMessages.Roles.ContainsKey(name))];
        string[] vanished = [.. ProtocolMessages.Roles.Keys.Where(name => !schema.Messages.ContainsKey(name))];
        h.Expect(unclassified.Length == 0, unclassified.Length == 0 ? $"every one of the copy's {schema.Messages.Count} messages is classified" : "not classified: " + string.Join(", ", unclassified));
        h.Expect(vanished.Length == 0, vanished.Length == 0 ? "and every classified message is in the copy" : "classified but not in the copy: " + string.Join(", ", vanished));
        InboundMessages inbound = InboundMessages.ForThisAgent();
        h.Equal(inbound.ActedOnTypes.Count(), 24, "the agent acts on twenty-four message types from the relay: the twenty the macOS agent's receive loop acted on on 2026-12-02 and the four for a recording (W59)");

        // @ac(W35-S22-AC2) Every message the copy says the agent acts on has a case where it is acted on: the session's own switch, or the
        // connection's for its greeting and the beat's acknowledgement. Read from the source, since a switch cannot be listed, so a type the
        // inbound check accepts can never again be dropped unseen, as the withdrawal was until W35-S22 (W26-S1-AC5).
        string session = File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent.Core", "Membership", "AgentSession.cs"));
        string link = File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent.Core", "Connection", "RelayConnection.cs"));
        string[] actedOn = [.. ProtocolMessages.Roles.Where(r => r.Value == MessageRole.Receives).Select(r => r.Key)];
        string[] noCase = [.. actedOn.Where(name => !session.Contains($"case \"{name}\":", StringComparison.Ordinal) && !link.Contains($"Schema: \"{name}\"", StringComparison.Ordinal))];
        h.Expect(actedOn.Length > 0 && noCase.Length == 0, noCase.Length == 0 ? $"each of the {actedOn.Length} messages the agent acts on has a case where it is acted on" : "accepted and acted on nowhere: " + string.Join(", ", noCase));

        var received = ProtocolMessages.Roles.Where(r => r.Value is MessageRole.Receives or MessageRole.ReceivesAndIgnores).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        HashSet<string> receivedTypes = [.. received.SelectMany(name => schema.Messages[name].WireTypes())];
        string[] notTheAgents = [.. ProtocolMessages.Roles.Where(r => !received.Contains(r.Key)).SelectMany(r => schema.Messages[r.Key].WireTypes()).Distinct().Where(type => !receivedTypes.Contains(type))];
        string[] actedOnWrongly = [.. notTheAgents.Where(type => inbound.Accept($"{{\"type\": \"{type}\"}}") is not IgnoredMessage { Known: false })];
        h.Expect(notTheAgents.Length > 0 && actedOnWrongly.Length == 0, actedOnWrongly.Length == 0 ? $"none of the {notTheAgents.Length} types the agent only sends, or that are not its own, is one it would act on" : "would act on: " + string.Join(", ", actedOnWrongly));
        string[] unions = [.. received.Where(name => HasUnion(schema.Messages[name]))];
        h.Expect(unions.Length == 0, unions.Length == 0 ? "no message the agent receives uses anyOf or oneOf, which the breaks below do not break alternative by alternative" : "a received message with a union, which needs the breaks extended first: " + string.Join(", ", unions));

        h.Section("every message the agent receives: each valid form accepted, each break refused where it was made, by its keyword");

        foreach ((string name, MessageRole role) in ProtocolMessages.Roles.Where(r => received.Contains(r.Key)).OrderBy(r => r.Key, StringComparer.Ordinal))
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

            var faults = new List<string>();
            List<Variant> variants = SchemaSamples.Variants(node, instance);
            foreach ((string what, JsonNode valid) in variants.Prepend(new Variant("the sample", instance)))
            {
                // Accepted, and the body handed on is exactly what was sent: a valid form declares all it holds, so nothing may be
                // dropped, emptied or cut short on the way through.
                InboundResult result = inbound.Accept(valid.ToJsonString());
                bool accepted = role == MessageRole.Receives
                    ? result is AcceptedMessage { Schema: var s, Body: var kept } && s == name && JsonNode.DeepEquals(JsonNode.Parse(kept.GetRawText()), valid)
                    : result is IgnoredMessage { Known: true };
                if (!accepted || node.Validate(SchemaSamples.Element(valid)) is not null)
                {
                    faults.Add($"{what} was not accepted whole ({result})");
                }
            }

            List<Break> breaks = SchemaSamples.Breaks(node, instance);
            foreach (Break broken in breaks)
            {
                string where = broken.Path.Length == 0 ? "/" : broken.Path;
                SchemaProblem? problem = node.Validate(SchemaSamples.Element(broken.Broken));
                if (problem is null || problem.Path != broken.Path || (broken.Keyword is { } keyword && problem.Keyword != keyword))
                {
                    faults.Add($"{broken.What} at {where}: {(problem is null ? "accepted" : $"refused by {problem.Keyword} at {problem.Path}")}");
                    continue;
                }

                InboundResult through = inbound.Accept(broken.Broken.ToJsonString());
                if (broken.Keyword == "additionalProperties")
                {
                    // Strictly refused, as above; through the inbound check, accepted with the stranger dropped and everything else kept.
                    bool dropped = role == MessageRole.Receives
                        ? through is AcceptedMessage { Body: var body } && JsonNode.DeepEquals(JsonNode.Parse(body.GetRawText()), instance)
                        : through is IgnoredMessage { Known: true };
                    if (!dropped)
                    {
                        faults.Add($"an unexpected property at {where} was not accepted and dropped ({through})");
                    }
                }
                else if (broken.Path.Length > 0 && broken.Path != "/type"
                    && !(through is RefusedMessage { Reason: var reason } && reason.Contains("fails its schema", StringComparison.Ordinal) && (broken.Keyword is null || reason.Contains(broken.Keyword, StringComparison.Ordinal))))
                {
                    faults.Add($"{broken.What} at {where} got past the inbound check ({through})");
                }
            }

            string kind = role == MessageRole.Receives ? "accepted" : "known and left alone";
            h.Expect(faults.Count == 0, faults.Count == 0
                ? $"{name}: {variants.Count + 1} valid form{(variants.Count == 0 ? "" : "s")} {kind}, {breaks.Count} breaks each refused where they were made"
                : $"{name}: {string.Join("; ", faults.Take(6))}");
        }

        PolicyBundleWithDomain(schema, inbound, h);
        AdmitRoomName(schema, inbound, h);

        // A newer relay's fields at every depth, in objects and in array items: all dropped, every declared sibling kept.
        string[] leaky = [.. received.Where(n => ProtocolMessages.Roles[n] == MessageRole.Receives).Where(n =>
        {
            JsonNode sample = SchemaSamples.Generate(schema.Messages[n])!;
            return inbound.Accept(WithExtras(sample).ToJsonString()) is not AcceptedMessage { Body: var body } || !JsonNode.DeepEquals(JsonNode.Parse(body.GetRawText()), sample);
        })];
        h.Expect(leaky.Length == 0, leaky.Length == 0 ? "a field added at every depth, array items too, is dropped from every message and nothing declared with it" : "not narrowed exactly: " + string.Join(", ", leaky));
        JsonNode ack = SchemaSamples.Generate(schema.Messages["HeartbeatAck"])!;
        ack["sequence"] = JsonNode.Parse("5.0");
        h.Expect(inbound.Accept(ack.ToJsonString()) is AcceptedMessage { Body: var acked } && acked.GetProperty("sequence").TryGetInt64(out long sequence) && sequence == 5, "an integer written 5.0 is handed on as 5, so a handler reading a whole number cannot throw");

        h.Section("each pattern in the copy has a sample, so a new one fails here until it has");

        List<(string Where, SchemaNode Node)> patterned = [];
        foreach ((string name, SchemaNode node) in schema.Messages)
        {
            Collect(node, $"/{name}", patterned);
        }

        string[] unmet = [.. patterned.Where(p => !SampleMeets(p.Node)).Select(p => p.Where)];
        h.Expect(patterned.Count > 0 && unmet.Length == 0, unmet.Length == 0 ? $"{patterned.Select(p => p.Node.Pattern).Distinct().Count()} distinct patterns, each met by a sample" : "no sample meets: " + string.Join(", ", unmet.Take(5)));

        h.Section("what never reaches a schema: too large, not UTF-8, not JSON, a repeated property, broken text, no type");

        long refusedBefore = inbound.Refused;
        string padded = "{\"type\": \"heartbeatAck\", \"padding\": \"" + new string('x', InboundMessages.MaximumBytes) + "\"}";
        h.Expect(inbound.Accept(padded) is RefusedMessage { Reason: var tooLarge } && tooLarge.Contains("over the limit", StringComparison.Ordinal), "a message over 1 MiB is refused unread, though it is well-formed JSON");
        h.Expect(inbound.Accept("{\"type\": \"heartbeatAck\"") is RefusedMessage, "a message that is not JSON is refused");
        string validAck = SchemaSamples.Generate(schema.Messages["HeartbeatAck"])!.ToJsonString();
        h.Expect(inbound.Accept(validAck) is AcceptedMessage, "a valid heartbeat acknowledgement is accepted");

        // Exactly the limit is read and one byte more is not; the padding is a field the schema does not declare, so it is dropped.
        string opening = validAck[..^1] + ", \"padding\": \"";
        string exact = opening + new string('x', InboundMessages.MaximumBytes - opening.Length - 2) + "\"}";
        h.Expect(Encoding.UTF8.GetByteCount(exact) == InboundMessages.MaximumBytes && inbound.Accept(exact) is AcceptedMessage, "a message of exactly 1 MiB is read");
        h.Expect(inbound.Accept(exact[..^2] + "x\"}") is RefusedMessage { Reason: var oneOver } && oneOver.Contains("over the limit", StringComparison.Ordinal), "and one a byte longer is not");
        byte[] badType = [.. "{\"type\": \""u8, 0xFF, .. "\"}"u8];
        byte[] badValue = [.. Encoding.UTF8.GetBytes(validAck[..^1] + ", \"extra\": \""), 0xC0, 0x80, .. "\"}"u8];
        byte[] badKey = [.. Encoding.UTF8.GetBytes(validAck[..^1] + ", \""), 0xFF, .. "\": 1}"u8];
        h.Expect(new[] { badType, badValue, badKey }.All(bytes => inbound.Accept(bytes) is RefusedMessage { Reason: var r } && r.Contains("not UTF-8", StringComparison.Ordinal)), "and so is a message with a byte that is not UTF-8 in its type, a value or a key, refused rather than thrown");
        string repeated = "{\"type\": \"heartbeatAck\", " + validAck[1..];
        h.Expect(inbound.Accept(repeated) is RefusedMessage { Reason: var why } && why.Contains("repeats a property", StringComparison.Ordinal), "the same message with a property said twice is refused, so no two readers can disagree about it");
        JsonNode admit = SchemaSamples.Generate(schema.Messages["AdmitDirective"])!;
        admit["roomName"] = "PLACEHOLDER";
        string loneInValue = admit.ToJsonString().Replace("PLACEHOLDER", "\\" + "ud800", StringComparison.Ordinal);
        h.Expect(inbound.Accept("{\"type\": \"\\" + "ud800\"}") is RefusedMessage && inbound.Accept(loneInValue) is RefusedMessage { Reason: var lone } && lone.Contains("not valid Unicode", StringComparison.Ordinal), "a lone surrogate in the type or in a value is refused rather than thrown");
        h.Expect(inbound.Accept("{\"kind\": \"heartbeatAck\"}") is RefusedMessage && inbound.Accept("{\"type\": 5}") is RefusedMessage && inbound.Accept("[1]") is RefusedMessage, "and one with no type, or a type that is not text, or that is not an object");
        h.Expect(inbound.Accept(new string('x', InboundMessages.MaximumBytes + 1)) is RefusedMessage { Reason: var huge } && huge.Contains("at least", StringComparison.Ordinal), "a text over the limit is refused before it is even encoded");
        h.Equal(inbound.Refused - refusedBefore, 13L, "each refusal is counted");
        long unknownBefore = inbound.UnknownTypes;
        InboundResult future = inbound.Accept("{\"type\": \"somethingNewer\", \"anything\": [1, 2]}");
        h.Expect(future is IgnoredMessage { Known: false, Type: "somethingNewer" } && inbound.UnknownTypes == unknownBefore + 1, "a type the agent does not know is ignored and counted, never fatal (a newer relay)");
        h.Expect(inbound.Accept("{\"type\": \"bad\\nname\\" + "u202e" + new string('x', 200) + "\"}") is IgnoredMessage { Type: var shown } && shown.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && shown.Length <= 64, "and its type is reduced to what is safe to log");

        h.Section("the validator agrees with zod, which the relay runs, where JSON Schema does not");

        SchemaNode id = Planted("{\"type\": \"string\", \"pattern\": \"^[0-9a-f]{4}$\"}");
        h.Expect(id.Validate(Value("\"abcd\"")) is null && id.Validate(Value("\"abcd\\n\"")) is not null, "$ is the end of the text: a value with a line break after it is refused, as JavaScript refuses it");
        SchemaNode digit = Planted("{\"type\": \"string\", \"pattern\": \"^\\\\d$\"}");
        h.Expect(digit.Validate(Value("\"2\"")) is null && digit.Validate(Value("\"\\" + "u0662\"")) is not null, "\\d is 0 to 9 only, not a digit from another script");
        SchemaNode shortText = Planted("{\"type\": \"string\", \"minLength\": 2, \"maxLength\": 2}");
        string emoji = "\\" + "ud83d\\" + "ude00";
        h.Expect(shortText.Validate(Value($"\"{emoji}\"")) is null && shortText.Validate(Value($"\"{emoji}{emoji}\"")) is not null, "lengths count UTF-16 code units: one emoji is two, as JavaScript counts it");
        SchemaNode whole = Planted("{\"type\": \"integer\"}");
        h.Expect(whole.Validate(Value("5.0")) is null && whole.Validate(Value("5.5")) is not null && whole.Validate(Value("9007199254740993")) is not null, "an integer is a number with no fraction (5.0 is one) within JavaScript's exact range");
        SchemaNode number = Planted("{\"type\": \"number\"}");
        h.Expect(number.Validate(Value("5.5")) is null && number.Validate(Value("\"5\"")) is not null, "a number is a number, never text that looks like one");
        SchemaNode one = Planted("{\"const\": 1}");
        h.Expect(one.Validate(Value("1.0000000000000001")) is null && one.Validate(Value("1.5")) is not null, "a numeric const compares by value, as JavaScript reads numbers");
        h.Equal(SchemaNode.JavaScriptAnchors("^a$|[$]\\$"), "^a\\z|[$]\\$", "only a $ outside a class and unescaped is rewritten");
        string[] differing =
        [
            "^a.b$", "^\\\\s$", "^\\\\S$", "^\\\\p{L}$", "^\\\\P{L}$", "^[]$", "^[^]$", "^(?<=a)b$", "^(?i)a$", "^(?>a)$", "^(a)\\\\1$",
            "^\\\\Aab$", "^a\\\\Zb$", "^a\\\\zb$", "^a\\\\Gb$", "^a\\\\ab$", "^a\\\\eb$",
        ];
        string[] admitted = [.. differing.Where(pattern => !LoadFails($"{{\"type\": \"string\", \"pattern\": \"{pattern}\"}}", "differs between JavaScript and .NET"))];
        h.Expect(admitted.Length == 0, admitted.Length == 0 ? "a pattern using a construct outside those the two read alike (., \\s, \\p, \\A, \\Z, \\z, \\G, \\a, \\e, a backreference, an empty class, any (? but (?:, (?= and (?!) refuses the load" : "admitted: " + string.Join(", ", admitted));
        string alike = "^\\\\d\\\\D\\\\w\\\\W\\\\b\\\\.\\\\x41\\\\" + "u0041\\\\cA[\\\\b](?:a)(?=a)(?!b)a$";
        h.Expect(!LoadFails($"{{\"type\": \"string\", \"pattern\": \"{alike}\"}}", "differs"), "while the constructs the two read alike load");
        SchemaNode runaway = Planted("{\"type\": \"string\", \"pattern\": \"^(a+)+$\"}");
        h.Expect(runaway.Validate(Value("\"" + new string('a', 28) + "!\"")) is { Keyword: "pattern" }, "a pattern that backtracks without end is stopped at its time limit and refuses the value");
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

        h.Section("a type with two schemas: the fullest that passes, in either order; a classification that says two things refuses");

        const string Narrow = "\"A\": {\"type\": \"object\", \"properties\": {\"type\": {\"type\": \"string\", \"const\": \"x\"}, \"a\": {\"type\": \"string\"}}, \"required\": [\"type\", \"a\"], \"additionalProperties\": false}";
        const string Full = "\"B\": {\"type\": \"object\", \"properties\": {\"type\": {\"type\": \"string\", \"const\": \"x\"}, \"a\": {\"type\": \"string\"}, \"b\": {\"type\": \"string\"}}, \"required\": [\"type\", \"a\", \"b\"], \"additionalProperties\": false}";
        ProtocolSchema pair = PlantedSchema($"{Narrow}, {Full}");
        bool fullest = true;
        foreach (string[] order in new[] { new[] { "A", "B" }, ["B", "A"] })
        {
            var check = new InboundMessages(pair, order.ToDictionary(n => n, _ => MessageRole.Receives));
            fullest &= check.Accept("{\"type\": \"x\", \"a\": \"1\", \"b\": \"2\"}") is AcceptedMessage { Schema: "B", Body: var kept } && kept.TryGetProperty("b", out _)
                && check.Accept("{\"type\": \"x\", \"a\": \"1\"}") is AcceptedMessage { Schema: "A" }
                && check.Accept("{\"type\": \"x\"}") is RefusedMessage { Reason: var none } && none.Contains("required at /a", StringComparison.Ordinal);
        }

        h.Expect(fullest, "the full message is taken by the full schema and keeps all it holds, the narrow one by the narrow, in either order, and one that passes neither is refused");
        h.Expect(BuildFails(pair, new Dictionary<string, MessageRole> { ["A"] = MessageRole.Receives, ["B"] = MessageRole.ReceivesAndIgnores }, "both as acted on and as ignored"), "a type classified as acted on and as ignored at once refuses to build");

        string[] unnarrowable =
        [
            "\"u\": {\"anyOf\": [{\"type\": \"string\"}, {\"type\": \"null\"}]}",
            "\"o\": {\"type\": \"object\"}",
            "\"l\": {\"type\": \"array\"}",
            "\"v\": {\"minLength\": 1}",
        ];
        string[] built = [.. unnarrowable.Where(shape => !BuildFails(
            PlantedSchema($"\"M\": {{\"type\": \"object\", \"properties\": {{\"type\": {{\"type\": \"string\", \"const\": \"m\"}}, {shape}}}}}"),
            new Dictionary<string, MessageRole> { ["M"] = MessageRole.Receives },
            "cannot narrow"))];
        h.Expect(built.Length == 0, built.Length == 0 ? "a received message holding a union, an object or array that declares nothing, or a value with no type refuses to build, since the check could not narrow it" : "built: " + string.Join(", ", built));
    }

    // @ac(W35-S21-AC1) An admission's room name is held to 200 characters in protocol 1.17, as the policy bundle's is (ADR-0090, D133):
    // longer, the admission is refused before anything acts on it, and said by the keyword and the field, never by the name.
    private static void AdmitRoomName(ProtocolSchema schema, InboundMessages inbound, Harness h)
    {
        h.Section("an admission whose room name is longer than 200 characters is refused before anything acts on it (W35-S21-AC1, ADR-0090)");

        JsonNode admit = SchemaSamples.Generate(schema.Messages["AdmitDirective"])!;
        admit["roomName"] = new string('r', 200);
        h.Expect(inbound.Accept(admit.ToJsonString()) is AcceptedMessage { Body: var kept } && kept.GetProperty("roomName").GetString() == new string('r', 200), "a name of exactly 200 characters is accepted whole");
        admit["roomName"] = new string('r', 201);
        h.Expect(inbound.Accept(admit.ToJsonString()) is RefusedMessage { Reason: var reason } && reason.Contains("maxLength at /roomName", StringComparison.Ordinal) && !reason.Contains("rrr", StringComparison.Ordinal), "one of 201 is refused, said as the keyword and the field, never with the name itself");
        JsonNode bundle = SchemaSamples.Generate(schema.Messages["PolicyBundle"])!;
        bundle["roomName"] = new string('r', 201);
        h.Expect(inbound.Accept(bundle.ToJsonString()) is RefusedMessage { Reason: var bundleReason } && bundleReason.Contains("maxLength at /roomName", StringComparison.Ordinal), "the same limit the policy bundle's room name has always had");
    }

    private static string EmbeddedFrame()
    {
        using JsonDocument copy = JsonDocument.Parse(ProtocolSchema.EmbeddedBytes());
        return copy.RootElement.GetProperty("$frame").GetRawText();
    }

    private static ProtocolSchema PlantedSchema(string messages) =>
        ProtocolSchema.Load(Encoding.UTF8.GetBytes($"{{{messages}, {_frame}}}"));

    private static bool BuildFails(ProtocolSchema schema, Dictionary<string, MessageRole> roles, string because)
    {
        try
        {
            _ = new InboundMessages(schema, roles);
            return false;
        }
        catch (SchemaLoadException error)
        {
            return error.Message.Contains(because, StringComparison.Ordinal);
        }
    }

    // A copy with a field no schema declares added to every object, array items included.
    private static JsonNode WithExtras(JsonNode node)
    {
        JsonNode copy = node.DeepClone();
        Add(copy);
        return copy;

        static void Add(JsonNode? at)
        {
            if (at is JsonObject obj)
            {
                foreach (JsonNode? child in obj.Select(p => p.Value).ToList())
                {
                    Add(child);
                }

                obj["fromANewerRelay"] = new JsonObject { ["nested"] = new JsonArray(1, new JsonObject { ["deeper"] = true }) };
            }
            else if (at is JsonArray array)
            {
                foreach (JsonNode? item in array)
                {
                    Add(item);
                }
            }
        }
    }

    // The relay accepts a domain in any case, so a policy bundle holding one in capitals must not be refused here (the fourth
    // milestone's security review, H1: the copy once lost zod's case-insensitive flag).
    private static void PolicyBundleWithDomain(ProtocolSchema schema, InboundMessages inbound, Harness h)
    {
        JsonNode bundle = SchemaSamples.Generate(schema.Messages["PolicyBundle"])!;
        bundle["blockedDomains"] = new JsonArray("Example.COM", "example.com");
        h.Expect(inbound.Accept(bundle.ToJsonString()) is AcceptedMessage, "a policy bundle blocking Example.COM is accepted, as the relay's own schema accepts it");
    }

    private static bool HasUnion(SchemaNode node) =>
        node.AnyOf is not null || node.OneOf is not null
        || (node.Properties?.Values.Any(HasUnion) ?? false)
        || (node.Items is not null && HasUnion(node.Items));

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

    // Judged by the pattern and the length numbers alone, as the samples are chosen, never by the validator under test.
    private static bool SampleMeets(SchemaNode node)
    {
        try
        {
            _ = SchemaSamples.StringFor(node, "");
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static SchemaNode Planted(string messageSchema) =>
        ProtocolSchema.Load(Encoding.UTF8.GetBytes($"{{\"M\": {messageSchema}, {_frame}}}")).Messages["M"];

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
