using System.Text.Json;
using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>
/// Rewrites a schema of an OpenAPI document into the JSON Schema <see cref="DeclaredSchema"/> reads, exactly or not at all: OpenAPI
/// 3.0's Schema Object (<c>nullable</c>, a <c>type</c> of one name, <c>$ref</c> whose siblings don't apply) and 3.1's, which is JSON
/// Schema 2020-12, or a schema file's, in the draft it names (<see cref="SchemaDialects"/>), with every <c>$ref</c> followed and
/// written in place, in the same document or another (a file, or a URL fetched), and <c>allOf</c> merged where its branches are objects whose keys can be merged. What it can't rewrite exactly makes the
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
/// Opens a document a reference names (a full path or a URL), given the document referring to it, whose version one that declares
/// none is read in.
/// </param>
internal sealed class OpenApiSchemas(OpenApiDocuments documents, Func<string, DiagnosticLocation, OpenApiDocument, OpenApiDocument?> open)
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

    /// <summary>The addresses of each document's schemas, by the document's root.</summary>
    private readonly Dictionary<JsonValue, SchemaAddresses> addresses = new(ReferenceEqualityComparer.Instance);

    private int written;

    /// <summary>A schema that applies to a value, and where it is.</summary>
    private readonly record struct Applied(JsonObjectValue Schema, OpenApiDocument Document, string Pointer);

    /// <summary>The documents a rewritten schema read, by key, the one it starts in included.</summary>
    public SortedSet<string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The JSON Schema <paramref name="schema"/>, in <paramref name="document"/>, is, every reference written in place.
    /// </summary>
    /// <exception cref="UntranslatableSchemaException">It can't be rewritten exactly, saying why.</exception>
    public JsonValue Rewrite(JsonValue schema, OpenApiDocument document, string pointer)
    {
        Files.Add(document.Key);
        return Schema(schema, document, pointer, []);
    }

    /// <summary>A schema, rewritten.</summary>
    /// <param name="value">The schema.</param>
    /// <param name="document">The document it is in.</param>
    /// <param name="pointer">Where in the document.</param>
    /// <param name="beside">The other schemas that apply to the same value, any of which may say a key of it is only written (<see cref="Applying"/>).</param>
    private JsonValue Schema(JsonValue value, OpenApiDocument document, string pointer, IReadOnlyList<Applied> beside)
    {
        if (++written > Most)
            throw new UntranslatableSchemaException($"the schema at {Place(document, pointer)}, its references written out, holds more than {Most} schemas");
        return value switch
        {
            JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } boolean when !SchemaDialects.HasBooleans(Draft(document, pointer)) =>
                throw new UntranslatableSchemaException($"{Place(document, pointer)} is {boolean.Text}, which {SchemaDialects.Name(Draft(document, pointer))} has as a schema only for \"additionalProperties\" and \"additionalItems\""),
            JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } boolean when !document.Is30 => boolean,
            JsonObjectValue schema => Object(schema, document, pointer, beside),
            _ => throw new UntranslatableSchemaException($"{Place(document, pointer)} is not a schema"),
        };
    }

    private JsonValue Object(JsonObjectValue schema, OpenApiDocument document, string pointer, IReadOnlyList<Applied> beside)
    {
        Check(schema, document, pointer);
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
            // An address the draft ignores beside a reference would count without it, so it goes too.
            var draft = document.Is30 ? SchemaDraft.Draft4 : Draft(document, pointer);
            var alone = draft <= SchemaDraft.Draft7 ? schema with { Members = [.. schema.Members.Where(m => m.Name != SchemaAddresses.Name(draft))] } : schema;
            var target = Follow(reference, document, pointer, [.. beside, Without(alone, "$ref", document, pointer)]);
            var others = schema.Members.Where(m => m.Name is not ("$ref" or "nullable") && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)).ToList();

            // In 3.0, and up to draft 7, a reference's siblings don't apply; in 3.1 and from 2019-09 they do, as allOf does with the target.
            // nullable beside one in 3.0, read as it was surely meant, allows null, which is wider than the document says and never narrower. So is
            // writeOnly beside one, which counts in every draft: it only lets a key be left out.
            rewritten = draft <= SchemaDraft.Draft7 || others.Count == 0
                ? target
                : AllOf([target, Object(schema with { Members = [.. others] }, document, pointer, [.. beside, new Applied(schema with { Members = [reference] }, document, pointer)])], document, pointer, schema);
        }
        else if (members.ContainsKey("allOf"))
        {
            rewritten = AllOfMember(schema, members, document, pointer, beside);
        }
        else
        {
            rewritten = Plain(schema, document, pointer, beside);
        }

        return nullable ? OrNull(rewritten, schema) : rewritten;
    }

    /// <summary>A schema with neither <c>$ref</c> nor <c>allOf</c>: each keyword read, its schemas rewritten.</summary>
    private JsonObjectValue Plain(JsonObjectValue schema, OpenApiDocument document, string pointer, IReadOnlyList<Applied> beside)
    {
        var kept = new List<JsonMember>();
        var applying = Applying([.. beside, new Applied(schema, document, pointer)]);
        foreach (var member in schema.Members)
        {
            var at = Child(pointer, member.Name);
            if (member.Name == "nullable" && document.Is30)
                continue;

            // A document's own address is where it is, as haruspex finds the files its references name. One inside it is refused (Own).
            if (member.Name == "$id" || (member.Name == "id" && !document.Is30 && Draft(document, pointer) == SchemaDraft.Draft4))
                continue;

            if (Annotations.Contains(member.Name) || member.Name.StartsWith("x-", StringComparison.Ordinal))
                continue;
            if (Narrowing.Contains(member.Name))
            {
                kept.Add(member with { Value = new JsonOtherValue(JsonTokenType.True, "true", member.Value.Line, member.Value.Column) });
                continue;
            }

            if (!Read.Contains(member.Name) || (member.Name == "const" && document.Is30))
                throw new UntranslatableSchemaException($"\"{member.Name}\" at {Place(document, pointer)} is not a keyword haruspex reads, and may allow values the type would refuse");
            if (!SchemaDialects.Has(Draft(document, pointer), member.Name))
                throw new UntranslatableSchemaException($"\"{member.Name}\" at {Place(document, pointer)} is no keyword of {SchemaDialects.Name(Draft(document, pointer))}, which its $schema names");
            switch (member.Name)
            {
                case "type" when document.Is30 && member.Value is not JsonStringValue:
                    throw new UntranslatableSchemaException($"\"type\" at {Place(document, pointer)} must be one type's name in OpenAPI 3.0");
                case "properties" when member.Value is JsonObjectValue properties:
                    var rewritten = new List<JsonMember>();
                    foreach (var property in properties.Members)
                    {
                        var propertyAt = Child(at, property.Name);
                        rewritten.Add(property with { Value = Schema(property.Value, document, propertyAt, Others(OfKey(applying, property.Name), property.Value)) });
                    }

                    kept.Add(member with { Value = properties with { Members = [.. rewritten] } });
                    break;
                case "items" when member.Value is JsonArrayValue:
                    throw new UntranslatableSchemaException($"\"items\" at {Place(document, pointer)} is a list of schemas, which says what each item in turn is");
                case "additionalProperties" when member.Value is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False }:
                    kept.Add(member);
                    break;
                case "items":
                    kept.Add(member with { Value = Schema(member.Value, document, at, Others(OfItems(applying), member.Value)) });
                    break;
                case "additionalProperties":
                    kept.Add(member with { Value = Schema(member.Value, document, at, Others(OfAnyKey(applying, schema), member.Value)) });
                    break;
                case "anyOf" or "oneOf" when member.Value is JsonArrayValue branches:
                    kept.Add(member with { Value = branches with { Items = [.. branches.Items.Select((b, i) => Schema(b, document, Child(at, Index(i)), [.. beside, Without(schema, member.Name, document, pointer)]))] } });
                    break;
                default:
                    kept.Add(member);
                    break;
            }
        }

        // A key that is only written (writeOnly) is sent in a request and not in a reply, so a reply leaves it out, whatever
        // required says: 3.0 applies required to it only in a request.
        if (kept.FindIndex(m => m.Name == "required") is var index and >= 0 && kept[index].Value is JsonArrayValue required)
            kept[index] = kept[index] with { Value = required with { Items = [.. required.Items.Where(i => i is not JsonStringValue name || !WriteOnly(OfKey(applying, name.Value)))] } };
        return schema with { Members = [.. kept] };
    }

    /// <summary>Whether any schema that applies to a value, <paramref name="schemas"/> or one they apply in turn, says it is only written.</summary>
    private bool WriteOnly(IEnumerable<Applied> schemas) =>
        Applying(schemas).Any(a => a.Schema.Members.Any(m => m.Name == "writeOnly" && m.Value is JsonOtherValue { Kind: JsonTokenType.True }));

    /// <summary>
    /// <paramref name="schemas"/> and every schema they apply, or may apply, to the same value: what a <c>$ref</c> names, each
    /// branch, and each schema that applies where a condition holds, whichever holds. <c>not</c> applies none, since what it holds is what the value isn't.
    /// </summary>
    private List<Applied> Applying(IEnumerable<Applied> schemas)
    {
        var all = new List<Applied>();
        var seen = new HashSet<JsonObjectValue>(ReferenceEqualityComparer.Instance);
        var next = new Stack<Applied>(schemas.Reverse());
        while (next.TryPop(out var applied))
        {
            var (schema, document, pointer) = applied;
            if (!seen.Add(schema))
                continue;
            all.Add(applied);
            Check(schema, document, pointer);
            foreach (var member in schema.Members)
            {
                var at = Child(pointer, member.Name);
                switch (member)
                {
                    case { Name: "$ref", Value: JsonStringValue reference }:
                        var (target, targetDocument, targetPointer) = Resolve(reference, document, pointer);
                        if (target is JsonObjectValue named)
                            next.Push(new Applied(named, targetDocument, targetPointer));
                        break;
                    case { Name: "$ref" or "$dynamicRef" } when !document.Is30:
                        throw new UntranslatableSchemaException($"\"{member.Name}\" at {Place(document, pointer)} names a schema haruspex can't find, which may say a key is only written");
                    case { Name: "allOf" or "anyOf" or "oneOf", Value: JsonArrayValue branches }:
                        foreach (var branch in Listed(branches, document, at))
                            next.Push(branch);
                        break;
                    case { Name: "if" or "then" or "else", Value: JsonObjectValue conditional }:
                        next.Push(new Applied(conditional, document, at));
                        break;
                    case { Name: "dependentSchemas", Value: JsonObjectValue dependent }:
                        foreach (var each in Named(dependent, document, at))
                            next.Push(each);
                        break;
                }
            }
        }

        return all;
    }

    /// <summary>
    /// The schemas <paramref name="applying"/> gives the key <paramref name="name"/>. A pattern isn't matched with the name, since haruspex doesn't read
    /// ECMA-262's patterns, so each may be of any key.
    /// </summary>
    private static List<Applied> OfKey(List<Applied> applying, string name)
    {
        var found = new List<Applied>();
        foreach (var (schema, document, pointer) in applying)
        {
            var listed = false;
            foreach (var member in schema.Members)
            {
                if (member is not { Name: "properties", Value: JsonObjectValue properties })
                    continue;
                listed |= properties.Members.Any(p => p.Name == name);
                if (properties.Members.FirstOrDefault(p => p.Name == name)?.Value is JsonObjectValue property)
                    found.Add(new Applied(property, document, Child(Child(pointer, member.Name), name)));
            }

            found.AddRange(Patterned(schema, document, pointer, unlisted: !listed));
        }

        return found;
    }

    /// <summary>The schemas <paramref name="applying"/> may give a key that <paramref name="of"/>, one of them, doesn't list.</summary>
    private static List<Applied> OfAnyKey(List<Applied> applying, JsonObjectValue of)
    {
        var found = new List<Applied>();
        foreach (var (schema, document, pointer) in applying)
        {
            if (!ReferenceEquals(schema, of) && schema.Members.FirstOrDefault(m => m.Name == "properties")?.Value is JsonObjectValue properties)
                found.AddRange(Named(properties, document, Child(pointer, "properties")));
            found.AddRange(Patterned(schema, document, pointer, unlisted: true));
        }

        return found;
    }

    /// <summary>The schemas an object schema may give a key by a pattern and, where it doesn't list the key, those for the rest.</summary>
    private static IEnumerable<Applied> Patterned(JsonObjectValue schema, OpenApiDocument document, string pointer, bool unlisted)
    {
        foreach (var member in schema.Members)
        {
            var at = Child(pointer, member.Name);
            if (member is { Name: "patternProperties", Value: JsonObjectValue patterns })
            {
                foreach (var pattern in Named(patterns, document, at))
                    yield return pattern;
            }
            else if (unlisted && member is { Name: "additionalProperties" or "unevaluatedProperties", Value: JsonObjectValue rest })
            {
                yield return new Applied(rest, document, at);
            }
        }
    }

    /// <summary>The schemas <paramref name="applying"/> may give an item of an array, whichever it is.</summary>
    private static List<Applied> OfItems(List<Applied> applying)
    {
        var found = new List<Applied>();
        foreach (var (schema, document, pointer) in applying)
        {
            foreach (var member in schema.Members)
            {
                var at = Child(pointer, member.Name);
                if (member is { Name: "items" or "contains" or "unevaluatedItems", Value: JsonObjectValue items })
                    found.Add(new Applied(items, document, at));
                else if (member is { Name: "prefixItems", Value: JsonArrayValue first })
                    found.AddRange(Listed(first, document, at));
            }
        }

        return found;
    }

    private static IEnumerable<Applied> Listed(JsonArrayValue schemas, OpenApiDocument document, string pointer) =>
        schemas.Items.SelectMany((s, i) => s is JsonObjectValue schema ? new[] { new Applied(schema, document, Child(pointer, Index(i))) } : []);

    private static IEnumerable<Applied> Named(JsonObjectValue schemas, OpenApiDocument document, string pointer) =>
        schemas.Members.Where(m => m.Value is JsonObjectValue).Select(m => new Applied((JsonObjectValue)m.Value, document, Child(pointer, m.Name)));

    /// <summary><paramref name="schemas"/> without <paramref name="value"/>, the one they are beside.</summary>
    private static List<Applied> Others(List<Applied> schemas, JsonValue value) => [.. schemas.Where(s => !ReferenceEquals(s.Schema, value))];

    /// <summary>What a schema says beside its keyword <paramref name="keyword"/>, which applies to what that keyword's schemas do.</summary>
    private static Applied Without(JsonObjectValue schema, string keyword, OpenApiDocument document, string pointer) =>
        new(schema with { Members = [.. schema.Members.Where(m => m.Name != keyword)] }, document, pointer);

    private JsonObjectValue AllOfMember(JsonObjectValue schema, Dictionary<string, JsonMember> members, OpenApiDocument document, string pointer, IReadOnlyList<Applied> beside)
    {
        var at = Child(pointer, "allOf");
        if (members["allOf"].Value is not JsonArrayValue { Items.Count: > 0 } list)
            throw new UntranslatableSchemaException($"\"allOf\" at {Place(document, pointer)} is not a list of schemas");
        var applied = Listed(list, document, at).ToList();
        List<JsonValue> branches = [.. list.Items.Select((b, i) => Schema(b, document, Child(at, Index(i)), [.. beside, Without(schema, "allOf", document, pointer), .. Others(applied, b)]))];
        var others = schema.Members.Where(m => m.Name is not ("allOf" or "nullable") && !Annotations.Contains(m.Name) && !m.Name.StartsWith("x-", StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
            branches.Add(Plain(schema with { Members = [.. others] }, document, pointer, [.. beside, .. applied]));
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
        if (required.Count > 0)
            merged.Add(new("required", new JsonArrayValue([.. required], at.Line, at.Column), at.Line, at.Column));
        var result = new JsonObjectValue([.. merged], at.Line, at.Column);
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
    private JsonValue Follow(JsonMember reference, OpenApiDocument document, string pointer, IReadOnlyList<Applied> beside)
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
            return Schema(target, targetDocument, targetPointer, beside);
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
            if (!document.Is30 && Addresses(document).Holds(SchemaAddresses.Split(reference.Value).Location, key == document.Key))
                throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} is the address of a schema in the same file too, and haruspex doesn't choose");
            var at = new JsonLocation(document.Key, pointer, reference.Line, reference.Column);

            // http is fetched only from this machine, and only where the config file names it or a document already on this machine
            // refers to it: a document from elsewhere can't send haruspex to a port of this machine.
            if (OpenApiDocuments.IsUrl(key) && new Uri(key).Scheme == Uri.UriSchemeHttp && !(OpenApiDocuments.IsUrl(document.Key) && new Uri(document.Key) is { Scheme: "http", IsLoopback: true }))
                throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names {key}, over http, which haruspex fetches only where the config file names it");
            target = open(key, at, document) ?? throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names a document that can't be read");
        }

        var passed = new List<(JsonValue Value, string Pointer)>();
        if (JsonPointer.Resolve(target.Root, "", fragment, passed) is not var (value, _))
            throw new UntranslatableSchemaException($"the reference \"{reference.Value}\" at {Place(document, pointer)} names nothing");
        Files.Add(target.Key);
        Through(target, passed);
        return (value, target, Uri.UnescapeDataString(fragment));
    }

    /// <summary>
    /// Refuses a schema whose own words say it can't be read as the document's others are: an address of its own, or a <c>$schema</c> of a dialect
    /// haruspex doesn't read. The document's own are its address and its dialect (<see cref="OpenApiDocument.DialectProblem"/>). 3.0 has neither keyword.
    /// </summary>
    private void Check(JsonObjectValue schema, OpenApiDocument document, string pointer)
    {
        if (document.Is30)
            return;
        if (document.DialectProblem is { } problem)
            throw new UntranslatableSchemaException(problem);
        if (document.IsSchemaFile)
            Draft(document, pointer);
        Own(schema, document, pointer);
    }

    /// <summary>
    /// The draft the schema at <paramref name="pointer"/> is read by: in a schema file, the one the nearest <c>$schema</c> names
    /// (docs/decisions/0289-a-schema-is-read-by-the-draft-it-names.md); in an OpenAPI document, 2020-12, which 3.1's schemas are.
    /// </summary>
    /// <exception cref="UntranslatableSchemaException">It is in a dialect haruspex doesn't read.</exception>
    private SchemaDraft Draft(OpenApiDocument document, string pointer)
    {
        if (!document.IsSchemaFile)
            return SchemaDraft.Draft202012;
        var (draft, unread) = SchemaDialects.At(document.Root, pointer);
        return unread is null
            ? draft
            : throw new UntranslatableSchemaException($"\"$schema\" at {Place(document, unread.Pointer)} names {unread.Dialect}, a dialect of JSON Schema haruspex doesn't read: it reads {SchemaDialects.All}");
    }

    /// <summary>Refuses a schema inside a document that gives itself an address, or, in an OpenAPI document, a dialect haruspex doesn't read.</summary>
    private void Own(JsonObjectValue schema, OpenApiDocument document, string pointer)
    {
        if (pointer.Length == 0)
            return;
        if (Address(schema, document, pointer) is { } address)
            throw new UntranslatableSchemaException($"\"{address.Name}\" at {Place(document, pointer)} gives the schema an address of its own, which changes how a reference inside it resolves, and haruspex doesn't follow that");
        if (!document.IsSchemaFile && OpenApiDocument.Problem(schema.Members.LastOrDefault(m => m.Name == "$schema"), Place(document, pointer)) is { } dialect)
            throw new UntranslatableSchemaException(dialect);
    }

    /// <summary>
    /// Refuses a pointer that leads into a schema <see cref="Check"/> refuses, since what is inside is read in its dialect and resolved against its address.
    /// An object on the way may be no schema, such as one of properties, one of which may be named <c>$id</c>: only a string is the keyword.
    /// In a schema file, the dialects passed are the target's to ask (<see cref="Draft"/>).
    /// </summary>
    private void Through(OpenApiDocument document, List<(JsonValue Value, string Pointer)> passed)
    {
        if (document.Is30)
            return;
        if (document.DialectProblem is { } problem)
            throw new UntranslatableSchemaException(problem);
        foreach (var (value, pointer) in passed)
        {
            if (value is JsonObjectValue schema)
                Own(schema with { Members = [.. schema.Members.Where(m => m.Name is "$id" or "id" or "$schema" && m.Value is JsonStringValue)] }, document, pointer);
        }
    }

    /// <summary>The keyword that gives a schema an address of its own: <c>$id</c>, or in a schema file the one its draft has.</summary>
    private static JsonMember? Address(JsonObjectValue schema, OpenApiDocument document, string pointer) =>
        document.IsSchemaFile ? SchemaAddresses.Keyword(schema, SchemaDialects.At(document.Root, pointer).Draft) : schema.Members.LastOrDefault(m => m.Name == "$id");

    private SchemaAddresses Addresses(OpenApiDocument document)
    {
        if (!addresses.TryGetValue(document.Root, out var known))
            addresses[document.Root] = known = new SchemaAddresses(document.Root, document.Key);
        return known;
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

    private static string Index(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Child(string pointer, string token) =>
        pointer + "/" + token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
