using System.Text.Json;
using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>
/// Rewrites a schema of an OpenAPI document into the JSON Schema <see cref="DeclaredSchema"/> reads, exactly or not at all: OpenAPI
/// 3.0's Schema Object (<c>nullable</c>, a <c>type</c> of one name, <c>$ref</c> whose siblings don't apply) and 3.1's, which is JSON
/// Schema 2020-12, with every <c>$ref</c> followed and written in place, in the same document or another (a file, or a URL
/// fetched), and <c>allOf</c> merged where its branches are objects whose keys can be merged. What it can't rewrite exactly makes the
/// schema unknown, saying why (<see cref="UntranslatableSchemaException"/>), never a schema that claims more than the document says
/// (docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md).
/// </summary>
/// <remarks>
/// Three kinds of keyword. Those <see cref="DeclaredSchema"/> reads are rewritten in place, their schemas rewritten too. Annotations,
/// which change no value's validity (<c>discriminator</c>, <c>example</c>, <c>readOnly</c>, <c>x-</c> extensions…), are left out.
/// Assertions that only refuse values (<c>minimum</c>, <c>pattern</c>…) are kept as <c>true</c>, for <see cref="DeclaredSchema"/> to
/// warn of and not check, which leaves the type wider than the document's, never narrower, as a JSON Schema's is read. Any other
/// keyword may allow values the type would refuse (OpenAPI 3.1 has no <c>nullable</c>, and a typo of it is no keyword at all), so it
/// makes the schema unknown.
/// </remarks>
/// <param name="documents">The documents read, which each reference to another reads through.</param>
/// <param name="open">
/// Opens a document a reference names (a full path or a URL), given whether the document referring to it is OpenAPI 3.0, whose
/// version one that declares none is read in.
/// </param>
internal sealed class OpenApiSchemas(OpenApiDocuments documents, Func<string, DiagnosticLocation, bool, OpenApiDocument?> open)
{
    /// <summary>Keywords that change no value's validity, left out.</summary>
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "title", "description", "example", "examples", "default", "deprecated", "readOnly", "writeOnly", "externalDocs", "xml",
        "discriminator", "$comment", "$anchor", "$schema", "$defs", "definitions", "contentMediaType", "contentEncoding",
        "contentSchema", "$vocabulary",
    };

    /// <summary>
    /// Assertions that only refuse values, never allow one: not checked, so the type is wider. Each is kept by name, as <c>true</c>, since
    /// two limit what another keyword speaks for: beside <c>prefixItems</c>, <see cref="DeclaredSchema"/> reads every item as any JSON, and
    /// beside <c>patternProperties</c> it leaves the object open.
    /// </summary>
    private static readonly HashSet<string> Narrowing = new(StringComparer.Ordinal)
    {
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "pattern", "uniqueItems", "minProperties",
        "maxProperties", "not", "if", "then", "else", "dependentRequired", "dependentSchemas", "propertyNames", "contains",
        "minContains", "maxContains", "unevaluatedProperties", "unevaluatedItems", "patternProperties", "prefixItems",
    };

    /// <summary>Keywords whose schemas are rewritten in turn.</summary>
    private static readonly HashSet<string> Read = new(StringComparer.Ordinal)
    {
        "type", "format", "properties", "required", "items", "additionalProperties", "minItems", "maxItems", "enum", "const", "anyOf",
        "oneOf", "minLength", "maxLength",
    };

    /// <summary>How many schemas a rewritten one may hold, written in place, before it is too large to read.</summary>
    private const int Most = 20_000;

    /// <summary>The references being followed, innermost on top: a reference to one of them is a recursive schema.</summary>
    private readonly Stack<string> refs = new();

    private int written;

    /// <summary>
    /// The keys each object schema rewritten holds that are only written (<c>writeOnly</c>), by the object itself: an <c>allOf</c>
    /// that merges it leaves them out of the merged <c>required</c>, whichever branch requires them.
    /// </summary>
    private readonly Dictionary<JsonObjectValue, HashSet<string>> writeOnlyKeys = new(ReferenceEqualityComparer.Instance);

    /// <summary>The documents a rewritten schema read, by key, the one it starts in included.</summary>
    public SortedSet<string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The JSON Schema <paramref name="schema"/>, in <paramref name="document"/>, is, every reference written in place.
    /// </summary>
    /// <exception cref="UntranslatableSchemaException">It can't be rewritten exactly, saying why.</exception>
    public JsonValue Rewrite(JsonValue schema, OpenApiDocument document, string pointer)
    {
        Files.Add(document.Key);
        return Schema(schema, document, pointer);
    }

    private JsonValue Schema(JsonValue value, OpenApiDocument document, string pointer)
    {
        if (++written > Most)
            throw new UntranslatableSchemaException($"the schema at {Place(document, pointer)}, its references written out, holds more than {Most} schemas");
        return value switch
        {
            JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } boolean when !document.Is30 => boolean,
            JsonObjectValue schema => Object(schema, document, pointer),
            _ => throw new UntranslatableSchemaException($"{Place(document, pointer)} is not a schema"),
        };
    }

    private JsonValue Object(JsonObjectValue schema, OpenApiDocument document, string pointer)
    {
        var members = schema.Members.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var nullable = false;
        if (document.Is30 && members.TryGetValue("nullable", out var nullableMember))
        {
            nullable = nullableMember.Value switch
            {
                JsonOtherValue { Kind: JsonTokenType.True } => true,
                JsonOtherValue { Kind: JsonTokenType.False } => false,
                _ => throw new UntranslatableSchemaException($"\"nullable\" at {Place(document, pointer)} is not true or false"),
            };
        }

        JsonValue rewritten;
        if (members.TryGetValue("$ref", out var reference))
        {
            var target = Follow(reference, document, pointer);
            var others = schema.Members.Where(m => m.Name is not ("$ref" or "nullable") && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)).ToList();

            // In 3.0 a reference's siblings don't apply; in 3.1 they do, as allOf does with the target. nullable beside one, read
            // as it was surely meant, allows null, which is wider than the document says and never narrower.
            rewritten = document.Is30 || others.Count == 0
                ? target
                : AllOf([target, Object(schema with { Members = [.. others] }, document, pointer)], document, pointer, schema);
        }
        else if (members.ContainsKey("allOf"))
        {
            rewritten = AllOfMember(schema, members, document, pointer);
        }
        else
        {
            rewritten = Plain(schema, document, pointer);
        }

        return nullable ? OrNull(rewritten, schema) : rewritten;
    }

    /// <summary>A schema with neither <c>$ref</c> nor <c>allOf</c>: each keyword read, its schemas rewritten.</summary>
    private JsonObjectValue Plain(JsonObjectValue schema, OpenApiDocument document, string pointer)
    {
        var kept = new List<JsonMember>();
        HashSet<string> writeOnly = [];
        foreach (var member in schema.Members)
        {
            var at = Child(pointer, member.Name);
            if (member.Name == "nullable" && document.Is30)
                continue;

            // A document's own $id is its address, which every reference in it is resolved against, as haruspex resolves them. One
            // inside it would change how the references beneath it resolve, which haruspex doesn't follow.
            if (member.Name == "$id")
            {
                if (pointer.Length > 0)
                    throw new UntranslatableSchemaException($"\"$id\" at {Place(document, pointer)} gives the schema an address of its own, which changes how a reference inside it resolves, and haruspex doesn't follow that");
                continue;
            }

            if (Annotations.Contains(member.Name) || member.Name.StartsWith("x-", StringComparison.Ordinal))
                continue;
            if (Narrowing.Contains(member.Name))
            {
                kept.Add(member with { Value = new JsonOtherValue(JsonTokenType.True, "true", member.Value.Line, member.Value.Column) });
                continue;
            }

            if (!Read.Contains(member.Name) || (member.Name == "const" && document.Is30))
                throw new UntranslatableSchemaException($"\"{member.Name}\" at {Place(document, pointer)} is not a keyword haruspex reads, and may allow values the type would refuse");
            switch (member.Name)
            {
                case "type" when document.Is30 && member.Value is not JsonStringValue:
                    throw new UntranslatableSchemaException($"\"type\" at {Place(document, pointer)} must be one type's name in OpenAPI 3.0");
                case "properties" when member.Value is JsonObjectValue properties:
                    var rewritten = new List<JsonMember>();
                    foreach (var property in properties.Members)
                    {
                        var propertyAt = Child(at, property.Name);
                        if (WriteOnly(property.Value, document, propertyAt))
                            writeOnly.Add(property.Name);
                        rewritten.Add(property with { Value = Schema(property.Value, document, propertyAt) });
                    }

                    kept.Add(member with { Value = properties with { Members = [.. rewritten] } });
                    break;
                case "items" when member.Value is JsonArrayValue:
                    throw new UntranslatableSchemaException($"\"items\" at {Place(document, pointer)} is a list of schemas, which says what each item in turn is");
                case "additionalProperties" when member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False }:
                    kept.Add(member);
                    break;
                case "items" or "additionalProperties":
                    kept.Add(member with { Value = Schema(member.Value, document, at) });
                    break;
                case "anyOf" or "oneOf" when member.Value is JsonArrayValue branches:
                    kept.Add(member with { Value = branches with { Items = [.. branches.Items.Select((b, i) => Schema(b, document, Child(at, i.ToString(System.Globalization.CultureInfo.InvariantCulture))))] } });
                    break;
                default:
                    kept.Add(member);
                    break;
            }
        }

        // A key that is only written (writeOnly) is sent in a request and not in a reply, so a reply leaves it out, whatever
        // required says: 3.0 applies required to it only in a request.
        if (writeOnly.Count > 0 && kept.FindIndex(m => m.Name == "required") is var index and >= 0 && kept[index].Value is JsonArrayValue required)
            kept[index] = kept[index] with { Value = required with { Items = [.. required.Items.Where(i => i is not JsonStringValue s || !writeOnly.Contains(s.Value))] } };
        var plain = schema with { Members = [.. kept] };
        if (writeOnly.Count > 0)
            writeOnlyKeys[plain] = writeOnly;
        return plain;
    }

    /// <summary>Whether a property's schema, or the one it refers to, says it is only written.</summary>
    private bool WriteOnly(JsonValue value, OpenApiDocument document, string pointer, int depth = 0)
    {
        if (value is not JsonObjectValue schema)
            return false;
        if (schema.Members.Any(m => m.Name == "writeOnly" && m.Value is JsonOtherValue { Kind: JsonTokenType.True }))
            return true;
        if (schema.Members.FirstOrDefault(m => m.Name == "$ref") is not { } reference || reference.Value is not JsonStringValue)
            return false;
        var (target, targetDocument, targetPointer) = Resolve((JsonStringValue)reference.Value, document, pointer);
        return depth < 32 && WriteOnly(target, targetDocument, targetPointer, depth + 1);
    }

    private JsonObjectValue AllOfMember(JsonObjectValue schema, Dictionary<string, JsonMember> members, OpenApiDocument document, string pointer)
    {
        var at = Child(pointer, "allOf");
        if (members["allOf"].Value is not JsonArrayValue { Items.Count: > 0 } list)
            throw new UntranslatableSchemaException($"\"allOf\" at {Place(document, pointer)} is not a list of schemas");
        List<JsonValue> branches = [.. list.Items.Select((b, i) => Schema(b, document, Child(at, i.ToString(System.Globalization.CultureInfo.InvariantCulture))))];
        var others = schema.Members.Where(m => m.Name is not ("allOf" or "nullable") && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
            branches.Add(Plain(schema with { Members = [.. others] }, document, pointer));
        return AllOf(branches, document, pointer, schema);
    }

    /// <summary>
    /// A value every branch allows, written as one schema: the branch, when there is one; else one object of every branch's keys,
    /// where each is an object schema of <c>properties</c> and <c>required</c> alone and a key two branches give has the same schema
    /// in both. Null is allowed only where every branch allows it. Any other <c>allOf</c> is unknown.
    /// </summary>
    private JsonObjectValue AllOf(List<JsonValue> branches, OpenApiDocument document, string pointer, JsonValue at)
    {
        var nullable = true;
        var objects = new List<JsonObjectValue>();
        foreach (var branch in branches)
        {
            switch (branch)
            {
                case JsonOtherValue { Kind: JsonTokenType.True }:
                    continue;
                case JsonObjectValue { Members.Count: 0 }:
                    continue;
                case JsonObjectValue nullOr when WithoutNull(nullOr) is { } inner:
                    objects.Add(inner);
                    break;
                case JsonObjectValue plain:
                    // A branch without a type allows null, as it allows every type.
                    nullable &= Types(plain) is not { } types || types.Contains("null");
                    objects.Add(plain);
                    break;
                default:
                    throw new UntranslatableSchemaException($"\"allOf\" at {Place(document, pointer)} has a branch that allows no value");
            }
        }

        if (objects.Count == 0)
            return new JsonObjectValue([], at.Line, at.Column);
        if (objects.Count == 1)
            return nullable ? OrNull(objects[0], at) : objects[0];

        var properties = new List<JsonMember>();
        var required = new List<JsonValue>();
        var typed = false;
        var writeOnly = objects.SelectMany(o => writeOnlyKeys.GetValueOrDefault(o) ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var branch in objects)
        {
            foreach (var member in branch.Members)
            {
                switch (member.Name)
                {
                    case "type" when Types(branch) is { } types && types.All(t => t is "object" or "null"):
                        typed |= types.Contains("object");
                        break;
                    case "properties" when member.Value is JsonObjectValue keys:
                        foreach (var key in keys.Members)
                        {
                            if (properties.FirstOrDefault(p => p.Name == key.Name) is { } earlier)
                            {
                                if (!Same(earlier.Value, key.Value))
                                    throw new UntranslatableSchemaException($"\"allOf\" at {Place(document, pointer)} gives the key \"{key.Name}\" two schemas, which haruspex doesn't merge");
                                continue;
                            }

                            properties.Add(key);
                        }

                        break;
                    case "required" when member.Value is JsonArrayValue names:
                        required.AddRange(names.Items.Where(n => !required.Any(r => Same(r, n))));
                        break;
                    default:
                        throw new UntranslatableSchemaException($"\"allOf\" at {Place(document, pointer)} has a branch that isn't an object of properties alone (\"{member.Name}\"), which haruspex doesn't merge");
                }
            }
        }

        // The merged value is an object only where a branch says so: properties alone constrain only a value that is one.
        List<JsonMember> merged = [new("properties", new JsonObjectValue([.. properties], at.Line, at.Column), at.Line, at.Column)];
        if (typed)
            merged.Insert(0, new("type", new JsonStringValue("object", at.Line, at.Column), at.Line, at.Column));
        // A key one branch says is only written may be left out of a reply, whichever branch requires it.
        required.RemoveAll(r => r is JsonStringValue name && writeOnly.Contains(name.Value));
        if (required.Count > 0)
            merged.Add(new("required", new JsonArrayValue([.. required], at.Line, at.Column), at.Line, at.Column));
        var result = new JsonObjectValue([.. merged], at.Line, at.Column);
        if (writeOnly.Count > 0)
            writeOnlyKeys[result] = writeOnly;
        return nullable ? OrNull(result, at) : result;

        // A branch that allows null as OrNull writes it: the schema beside it, or null when it isn't one.
        static JsonObjectValue? WithoutNull(JsonObjectValue schema) =>
            schema.Members is [{ Name: "anyOf", Value: JsonArrayValue { Items: [JsonObjectValue inner, JsonObjectValue only] } }]
            && only.Members is [{ Name: "type", Value: JsonStringValue { Value: "null" } }]
                ? inner
                : null;
    }

    /// <summary>The schema, or null: what 3.0's <c>nullable</c> allows.</summary>
    private static JsonObjectValue OrNull(JsonValue schema, JsonValue at) =>
        new(
            [new JsonMember("anyOf", new JsonArrayValue([schema, new JsonObjectValue([new JsonMember("type", new JsonStringValue("null", at.Line, at.Column), at.Line, at.Column)], at.Line, at.Column)], at.Line, at.Column), at.Line, at.Column)],
            at.Line,
            at.Column);

    /// <summary>The schema a <c>$ref</c> names, rewritten; a reference inside itself is a recursive schema, which is unknown.</summary>
    private JsonValue Follow(JsonMember reference, OpenApiDocument document, string pointer)
    {
        if (reference.Value is not JsonStringValue text)
            throw new UntranslatableSchemaException($"\"$ref\" at {Place(document, pointer)} is not a reference");
        var (target, targetDocument, targetPointer) = Resolve(text, document, pointer);
        var key = targetDocument.Key + "#" + targetPointer;
        if (refs.Contains(key))
            throw new UntranslatableSchemaException($"the schema at {Place(targetDocument, targetPointer)} refers to itself, and a recursive schema is not supported yet");
        refs.Push(key);
        try
        {
            Files.Add(targetDocument.Key);
            return Schema(target, targetDocument, targetPointer);
        }
        finally
        {
            refs.Pop();
        }
    }

    /// <summary>What a reference names: in the same document, another file relative to this one, or a URL, fetched.</summary>
    public (JsonValue Value, OpenApiDocument Document, string Pointer) Resolve(JsonStringValue reference, OpenApiDocument document, string pointer)
    {
        var hash = reference.Value.IndexOf('#', StringComparison.Ordinal);
        var location = hash < 0 ? reference.Value : reference.Value[..hash];
        var fragment = hash < 0 ? "" : reference.Value[(hash + 1)..];
        var target = document;
        if (location.Length > 0)
        {
            // From a document fetched, "//host/plan.json" is a URL of the same scheme (RFC 3986), never a path.
            if (!OpenApiDocuments.IsUrl(document.Key) && SharePath.Is(Uri.UnescapeDataString(location)))
                throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names a share or a device, where haruspex looks only for what the config file or the command line names");
            var key = Locate(location, document);
            var at = new JsonLocation(document.Key, pointer, reference.Line, reference.Column);

            // http is fetched only from this machine, and only where the config file names it or a document already on this machine
            // refers to it: a document from elsewhere can't send haruspex to a port of this machine.
            if (OpenApiDocuments.IsUrl(key) && new Uri(key).Scheme == Uri.UriSchemeHttp && !(OpenApiDocuments.IsUrl(document.Key) && new Uri(document.Key) is { Scheme: "http", IsLoopback: true }))
                throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names {key}, over http, which haruspex fetches only where the config file names it");
            target = open(key, at, document.Is30) ?? throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names a document that can't be read");
        }

        if (JsonPointer.Resolve(target.Root, "", fragment) is not var (value, _))
            throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names nothing");
        Files.Add(target.Key);
        return (value, target, fragment);
    }

    /// <summary>A location a reference writes, as a key: a URL resolved against a document fetched, or a full path against a file's folder.</summary>
    public static string Locate(string location, OpenApiDocument document)
    {
        if (OpenApiDocuments.IsUrl(location))
            return new Uri(location).AbsoluteUri;
        if (OpenApiDocuments.IsUrl(document.Key))
            return new Uri(new Uri(document.Key), location).AbsoluteUri;
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document.Key) ?? "", Uri.UnescapeDataString(location)));
    }

    private string Place(OpenApiDocument document, string pointer) =>
        $"{documents.Shown(document.Key)}#{(pointer.Length == 0 ? "/" : pointer)}";

    private static List<string>? Types(JsonObjectValue schema) =>
        schema.Members.FirstOrDefault(m => m.Name == "type")?.Value switch
        {
            JsonStringValue one => [one.Value],
            JsonArrayValue many when many.Items.All(i => i is JsonStringValue) => [.. many.Items.Cast<JsonStringValue>().Select(i => i.Value)],
            null => null,
            _ => null,
        };

    /// <summary>Whether two values are the same JSON, wherever each is written.</summary>
    public static bool Same(JsonValue a, JsonValue b) => (a, b) switch
    {
        (JsonStringValue x, JsonStringValue y) => x.Value == y.Value,
        (JsonOtherValue x, JsonOtherValue y) => x.Kind == y.Kind && x.Text == y.Text,
        (JsonArrayValue x, JsonArrayValue y) => x.Items.Count == y.Items.Count && x.Items.Zip(y.Items).All(p => Same(p.First, p.Second)),
        (JsonObjectValue x, JsonObjectValue y) => x.Members.Count == y.Members.Count
            && x.Members.All(m => y.Members.FirstOrDefault(n => n.Name == m.Name) is { } n && Same(m.Value, n.Value)),
        _ => false,
    };

    private static string Child(string pointer, string token) =>
        pointer + "/" + token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
