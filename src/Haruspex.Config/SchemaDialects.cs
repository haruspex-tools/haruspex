namespace Haruspex.Config;

/// <summary>
/// Which draft of JSON Schema a schema in a file the user writes is read by: the one named by the nearest <c>$schema</c> of a schema
/// that holds it, from its file's root down, and 2020-12 where none names one. A <c>$schema</c> that names any other dialect is
/// <see cref="Unread"/>: what a keyword means there isn't known
/// (docs/decisions/0289-a-schema-is-read-by-the-draft-it-names.md).
/// </summary>
internal static class SchemaDialects
{
    /// <summary>What haruspex reads, as a message says it.</summary>
    public const string All = "drafts 4, 6, 7, 2019-09 and 2020-12, and OpenAPI 3.1's own dialect";

    /// <summary>
    /// Each draft's URI, which people also write with <c>http</c> or with a <c>#</c> at its end. OpenAPI 3.1's own dialect adds only annotations to 2020-12.
    /// </summary>
    private static readonly Dictionary<string, SchemaDraft> Named = new(StringComparer.Ordinal)
    {
        ["https://json-schema.org/draft-04/schema"] = SchemaDraft.Draft4,
        ["https://json-schema.org/draft-06/schema"] = SchemaDraft.Draft6,
        ["https://json-schema.org/draft-07/schema"] = SchemaDraft.Draft7,
        ["https://json-schema.org/draft/2019-09/schema"] = SchemaDraft.Draft201909,
        ["https://json-schema.org/draft/2020-12/schema"] = SchemaDraft.Draft202012,
        ["https://spec.openapis.org/oas/3.1/dialect/base"] = SchemaDraft.Draft202012,
    };

    /// <summary>The draft each keyword came in, for those haruspex reads that draft 4 doesn't have.</summary>
    private static readonly Dictionary<string, SchemaDraft> Since = new(StringComparer.Ordinal)
    {
        ["const"] = SchemaDraft.Draft6,
        ["if"] = SchemaDraft.Draft7,
        ["then"] = SchemaDraft.Draft7,
        ["else"] = SchemaDraft.Draft7,
        ["dependentRequired"] = SchemaDraft.Draft201909,
        ["prefixItems"] = SchemaDraft.Draft202012,
    };

    /// <summary>A <c>$schema</c> that names a dialect haruspex doesn't read, and the pointer to it in its document.</summary>
    /// <param name="Keyword">The keyword, as written.</param>
    /// <param name="Pointer">The pointer to the schema that holds it.</param>
    public sealed record Unread(JsonMember Keyword, string Pointer)
    {
        /// <summary>What it names, as a message says it.</summary>
        public string Dialect => Keyword.Value is JsonStringValue { Value: var named } ? named : Keyword.Value is JsonOtherValue { Text: var text } ? text : "a value that is no URI";
    }

    /// <summary>What a value on a pointer's way is, as far as its place says.</summary>
    public enum Held
    {
        /// <summary>A schema: its <c>$schema</c> names its dialect.</summary>
        Schema,

        /// <summary>An object or an array of schemas, such as <c>properties</c>: a key of it is a name.</summary>
        Schemas,

        /// <summary>A value a schema holds as data, such as a <c>default</c>.</summary>
        Data,

        /// <summary>What haruspex doesn't know to be a schema: a <c>$schema</c> in it counts only as a string.</summary>
        Unknown,
    }

    /// <summary>Whether <paramref name="draft"/> has <paramref name="keyword"/>, one haruspex reads.</summary>
    public static bool Has(SchemaDraft draft, string keyword) => !Since.TryGetValue(keyword, out var since) || draft >= since;

    /// <summary>
    /// Whether <paramref name="draft"/> has <c>true</c> and <c>false</c> as schemas. Draft 4 takes them only for
    /// <c>additionalProperties</c> and <c>additionalItems</c>.
    /// </summary>
    public static bool HasBooleans(SchemaDraft draft) => draft >= SchemaDraft.Draft6;

    /// <summary>Whether <c>exclusiveMinimum</c> and <c>exclusiveMaximum</c> are bounds in <paramref name="draft"/>. In draft 4 they are true or false.</summary>
    public static bool HasExclusiveBounds(SchemaDraft draft) => draft >= SchemaDraft.Draft6;

    /// <summary>A draft's name, as a message says it.</summary>
    public static string Name(SchemaDraft draft) => draft switch
    {
        SchemaDraft.Draft4 => "draft 4",
        SchemaDraft.Draft6 => "draft 6",
        SchemaDraft.Draft7 => "draft 7",
        SchemaDraft.Draft201909 => "draft 2019-09",
        _ => "draft 2020-12",
    };

    /// <summary>The draft a schema is read by, given the one around it; null when its own <c>$schema</c> names a dialect haruspex doesn't read.</summary>
    public static SchemaDraft? Of(JsonObjectValue schema, SchemaDraft around) =>
        schema.Members.LastOrDefault(m => m.Name == "$schema") is { } keyword ? OfUri(keyword.Value) : around;

    /// <summary>What a document's root is: a schema, or an OpenAPI document, which is none and whose <c>$schema</c> is an editor's.</summary>
    public static Held HeldAtRoot(JsonValue root) => IsOpenApi(root) ? Held.Unknown : Held.Schema;

    /// <summary>Whether a schema in the document <paramref name="root"/> can give itself an address: OpenAPI's can from 3.1 on, whose schemas are JSON Schema's.</summary>
    public static bool HasAddresses(JsonValue root) =>
        !IsOpenApi(root) || ((JsonObjectValue)root).Members.Any(m => m is { Name: "openapi", Value: JsonStringValue { Value: var version } } && !version.StartsWith("3.0.", StringComparison.Ordinal));

    private static bool IsOpenApi(JsonValue root) =>
        root is JsonObjectValue document && document.Members.Any(m => m.Name is "openapi" or "swagger" && m.Value is JsonStringValue);

    /// <summary>
    /// The draft around the value <paramref name="pointer"/> names in a document, that value's own <c>$schema</c> left out; or the
    /// <c>$schema</c> around it haruspex doesn't read.
    /// </summary>
    /// <param name="root">The document's root.</param>
    /// <param name="pointer">A JSON Pointer that names a value there, percent-decoded.</param>
    public static (SchemaDraft Draft, Unread? Unread) Around(JsonValue root, string pointer)
    {
        var (draft, unread, _) = Around(root, null, pointer);
        return (draft, unread);
    }

    /// <summary>
    /// The draft around the value <paramref name="pointer"/> names from <paramref name="from"/> in <paramref name="document"/>, that value's own
    /// <c>$schema</c> left out, or the <c>$schema</c> around it haruspex doesn't read, its pointer from <paramref name="from"/> too; and the
    /// schema a pointer written there starts at, that value's own address left out.
    /// </summary>
    public static (SchemaDraft Draft, Unread? Unread, SchemaHome Home) Around(SchemaDocument document, SchemaHome from, string pointer)
    {
        var (draft, unread, home) = Around(document.Root, from, pointer);
        return (draft, unread, home ?? from);
    }

    private static (SchemaDraft Draft, Unread? Unread, SchemaHome? Home) Around(JsonValue root, SchemaHome? from, string pointer)
    {
        var (draft, unread, home) = (from?.Draft ?? SchemaDraft.Draft202012, (Unread?)null, from);
        if (pointer.Length == 0)
            return (draft, unread, home);

        var inside = from is { Inside: true };
        var openApi = !inside && IsOpenApi(root);
        var addresses = HasAddresses(root);
        var (value, held, at, path) = (from?.Value ?? root, openApi ? Held.Unknown : Held.Schema, "", from?.Path ?? "");
        foreach (var raw in pointer[1..].Split('/'))
        {
            if (value is JsonObjectValue passed && !(openApi && at.Length == 0) && held is Held.Schema or Held.Unknown)
            {
                if (passed.Members.LastOrDefault(m => m.Name == "$schema") is { } keyword && (held == Held.Schema || keyword.Value is JsonStringValue))
                    (draft, unread) = OfUri(keyword.Value) is { } named ? (named, null) : (draft, new Unread(keyword, at));

                // Where the walk starts is a home already. In an OpenAPI document no place says what a schema is, and only a schema has the keyword.
                if (at.Length > 0 && addresses)
                    home = home?.In(passed, path, draft, known: held == Held.Schema || IsOpenApi(root));
            }

            if (JsonPointer.Step(value, raw) is not var (next, token))
                break;
            held = Inside(held, value, token, next);
            path = value is JsonArrayValue ? ConfigPath.Index(path, int.Parse(token, System.Globalization.CultureInfo.InvariantCulture)) : ConfigPath.Child(path, token);
            value = next;
            at += "/" + raw;
        }

        return (draft, unread, home);
    }

    /// <summary>The draft the schema <paramref name="pointer"/> names is read by, its own <c>$schema</c> included; or the <c>$schema</c> haruspex doesn't read.</summary>
    /// <param name="root">The document's root.</param>
    /// <param name="pointer">A JSON Pointer that names a schema there, percent-decoded.</param>
    public static (SchemaDraft Draft, Unread? Unread) At(JsonValue root, string pointer)
    {
        var value = root;
        foreach (var raw in pointer.Length == 0 ? [] : pointer[1..].Split('/'))
        {
            if (JsonPointer.Step(value, raw) is not var (next, _))
                return Around(root, pointer);
            value = next;
        }

        var around = Around(root, pointer);
        if (value is not JsonObjectValue schema || schema.Members.LastOrDefault(m => m.Name == "$schema") is not { } keyword)
            return around;
        return OfUri(keyword.Value) is { } own ? (own, null) : (around.Draft, new Unread(keyword, pointer));
    }

    /// <summary>What <paramref name="next"/> is, the value of <paramref name="token"/> in <paramref name="value"/>.</summary>
    public static Held Inside(Held held, JsonValue value, string token, JsonValue next) => held switch
    {
        Held.Schemas => Held.Schema,
        Held.Schema when value is JsonObjectValue => token switch
        {
            "properties" or "patternProperties" or "$defs" or "definitions" or "dependentSchemas" or "dependencies" => Held.Schemas,
            "allOf" or "anyOf" or "oneOf" or "prefixItems" => Held.Schemas,
            "items" => next is JsonArrayValue ? Held.Schemas : Held.Schema,
            "not" or "if" or "then" or "else" or "contains" or "propertyNames" or "contentSchema" => Held.Schema,
            "additionalProperties" or "additionalItems" or "unevaluatedProperties" or "unevaluatedItems" => Held.Schema,
            "default" or "const" or "enum" or "examples" => Held.Data,
            _ => Held.Unknown,
        },
        Held.Schema => Held.Unknown,
        _ => held,
    };

    private static SchemaDraft? OfUri(JsonValue value)
    {
        if (value is not JsonStringValue { Value: var uri })
            return null;
        var name = uri.EndsWith('#') ? uri[..^1] : uri;
        if (name.StartsWith("http:", StringComparison.Ordinal))
            name = "https:" + name["http:".Length..];
        return Named.TryGetValue(name, out var draft) ? draft : null;
    }
}
