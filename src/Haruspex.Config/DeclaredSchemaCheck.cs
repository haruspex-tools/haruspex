using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>
/// Whether a declared JSON Schema allows one JSON value, read from the schema as written rather than from the IR it is translated
/// into: yes, no, or can't say. The IR is wider than the schema on purpose (<see cref="DeclaredSchema"/>: <c>integer</c> is any
/// number outside a parameter's declaration, <c>pattern</c> isn't read, and <c>multipleOf</c> is read only there), so only the schema can say that a
/// value is one the declaration allows. The inference may ask it of a value a procedure fails on, and say so only on yes.
/// </summary>
/// <remarks>
/// <para>
/// It answers yes only where every keyword met on the way is one it checks exactly as the schema's draft does (<see cref="SchemaDialects"/>): <c>type</c>,
/// <c>enum</c>, <c>const</c>, <c>properties</c>, <c>required</c>, <c>additionalProperties</c>, <c>minProperties</c>,
/// <c>maxProperties</c>, <c>dependentRequired</c>, <c>items</c> (a schema), <c>prefixItems</c>, <c>minItems</c>, <c>maxItems</c>,
/// <c>uniqueItems</c>, <c>minLength</c>, <c>maxLength</c> (in code points), <c>minimum</c>, <c>maximum</c>,
/// <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c> (numbers, compared exactly as their texts write them), <c>multipleOf</c> (the
/// value divided by the step an integer, exactly, as <see cref="JsonNumber.IsMultipleOf"/> says), <c>format</c> of a string as <c>date</c>, <c>date-time</c> or
/// <c>uuid</c>, <c>allOf</c>, <c>anyOf</c>, <c>oneOf</c>, <c>not</c>, <c>if</c>, <c>then</c>, <c>else</c>, and <c>$ref</c> to a
/// local file or pointer, as <see cref="DeclaredSchema"/> follows it. Annotations are ignored. Any other keyword where it
/// applies, a <c>$ref</c> with keywords beside it (which older drafts ignore), a keyword written as an older draft writes it
/// (<c>items</c> as an array, a boolean <c>exclusiveMinimum</c>), or an <c>$anchor</c>,
/// is can't say. So is a reference <see cref="DeclaredSchema"/> isn't sure of, which an address may give another meaning (<see cref="SchemaHome"/>). So is a keyword the draft doesn't have, and any schema in a dialect haruspex doesn't read. A no from one keyword is a no whatever the others say, since a schema's keywords all must hold.
/// </para>
/// <para>
/// A keyword constrains only values of the type it is written for (<c>minLength</c> a string, <c>properties</c> an object), as
/// the specification says, so a keyword it doesn't check is can't say only for a value of that type.
/// </para>
/// </remarks>
/// <param name="Start">The document the declaration's schema is in.</param>
/// <param name="Root">The schema: the document's root, or the value the declaration's pointer names.</param>
/// <param name="RootPath">Where <paramref name="Root"/> is in its document.</param>
/// <param name="Documents">Every document the translation read, by full path, which a <c>$ref</c> to another file reads.</param>
internal sealed partial record DeclaredSchemaCheck(SchemaDocument Start, JsonValue Root, string RootPath, EquatableMap<string, SchemaDocument> Documents)
{
    /// <summary>The pointer that names <see cref="Root"/> in its document, percent-decoded, whose draft depends on what it passes; empty for the root.</summary>
    public string Pointer { get; init; } = "";

    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "$id", "$comment", "$defs", "definitions", "title", "description", "examples", "default", "deprecated", "readOnly", "writeOnly",
    };

    /// <summary>The keywords that constrain only a value of one type, with that type; a keyword not listed applies to every value.</summary>
    private static readonly Dictionary<string, string> Applies = new(StringComparer.Ordinal)
    {
        ["properties"] = "object",
        ["required"] = "object",
        ["additionalProperties"] = "object",
        ["patternProperties"] = "object",
        ["minProperties"] = "object",
        ["maxProperties"] = "object",
        ["propertyNames"] = "object",
        ["dependentRequired"] = "object",
        ["dependentSchemas"] = "object",
        ["unevaluatedProperties"] = "object",
        ["items"] = "array",
        ["prefixItems"] = "array",
        ["minItems"] = "array",
        ["maxItems"] = "array",
        ["uniqueItems"] = "array",
        ["contains"] = "array",
        ["minContains"] = "array",
        ["maxContains"] = "array",
        ["unevaluatedItems"] = "array",
        ["additionalItems"] = "array",
        ["minLength"] = "string",
        ["maxLength"] = "string",
        ["pattern"] = "string",
        ["format"] = "string",
        ["contentEncoding"] = "string",
        ["contentMediaType"] = "string",
        ["contentSchema"] = "string",
        ["minimum"] = "number",
        ["maximum"] = "number",
        ["exclusiveMinimum"] = "number",
        ["exclusiveMaximum"] = "number",
        ["multipleOf"] = "number",
    };

    /// <summary>
    /// Whether the schema allows the JSON text <paramref name="json"/>: true, false, or null where it can't say. Text that isn't
    /// JSON is null: it is no value to ask about.
    /// </summary>
    public bool? Allows(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return ConfigJson.Parse(Encoding.UTF8.GetBytes(json), "<value>") is Succeeded<JsonValue> { Value: var value }
            ? new Walk(this).At(Root, Start, SchemaHome.Of(Start), Pointer, value)
            : null;
    }

    /// <summary>One question asked: the references followed, with the value each was followed for, so a cycle is seen.</summary>
    private sealed class Walk(DeclaredSchemaCheck check)
    {
        /// <summary>
        /// The document a schema is in, the draft it is read by, and the schema a pointer in it starts at; what may leave out a key <c>required</c> lists
        /// there, and the other schemas that apply to the same value, any of which may say so of a key.
        /// </summary>
        private readonly record struct Scope(SchemaDocument Document, SchemaDraft Draft, SchemaHome Home, KeyMarks Marks, EquatableArray<Applied<SchemaPlace>> Beside)
        {
            public SchemaPlace Place => new(Document, Draft, Home);
        }

        /// <summary>Which schemas apply to a value, read from the documents the translation read.</summary>
        private AppliedSchemas<SchemaPlace> Applied => field ??= SchemaPlace.Applied((_, file) => check.Documents.GetValueOrDefault(file), Addresses);

        private readonly List<(JsonValue Target, JsonValue Value)> following = [];

        private readonly Dictionary<JsonValue, SchemaAddresses> addresses = new(ReferenceEqualityComparer.Instance);

        /// <summary>The verdict of the schema <paramref name="pointer"/> names from <paramref name="from"/> in <paramref name="document"/>.</summary>
        public bool? At(JsonValue schema, SchemaDocument document, SchemaHome from, string pointer, JsonValue value) => At(schema, document, from, pointer, value, KeyMarks.None, []);

        /// <summary>As <see cref="At(JsonValue, SchemaDocument, SchemaHome, string, JsonValue)"/>, reached from a document with <paramref name="marks"/>, beside other schemas.</summary>
        private bool? At(JsonValue schema, SchemaDocument document, SchemaHome from, string pointer, JsonValue value, KeyMarks marks, EquatableArray<Applied<SchemaPlace>> beside) =>
            SchemaDialects.Around(document, from, pointer) is (var draft, null, var home)
                ? Check(schema, new Scope(document, draft, home, marks | SchemaPlace.MayLeaveOut(document.Root, reply: false), beside), value)
                : null;

        /// <summary>The scope of a schema that <paramref name="found"/>, among which it is, give a key or an item of the value.</summary>
        private static Scope Of(Scope scope, List<Applied<SchemaPlace>> found) => scope with { Beside = [.. found] };

        /// <summary>
        /// Whether a mark on a key counts in any document read. Then every schema is noted, one in a file where none does too, since it may hold two
        /// references into a document where one does.
        /// </summary>
        private readonly bool marked = check.Documents.Values.Append(check.Start).Any(d => SchemaPlace.MayLeaveOut(d.Root, reply: false) != KeyMarks.None);

        /// <summary>The schemas that apply to the value <paramref name="scope"/> is of; none where no mark on a key counts anywhere.</summary>
        private List<Applied<SchemaPlace>> Applying(Scope scope) => marked ? Applied.Applying(scope.Beside) : [];

        /// <summary>The scope of what is in <paramref name="schema"/>, itself included, once its own draft is <paramref name="draft"/>.</summary>
        private static Scope In(JsonObjectValue schema, Scope scope, SchemaDraft draft) =>
            scope with
            {
                Draft = draft,
                Home = ReferenceEquals(schema, scope.Document.Root) || !SchemaDialects.IsJsonSchema(scope.Document.Root) ? scope.Home : scope.Home.In(schema, "", draft, known: true),
            };

        private SchemaAddresses Addresses(SchemaDocument document)
        {
            if (!addresses.TryGetValue(document.Root, out var known))
                addresses[document.Root] = known = new SchemaAddresses(document.Root, document.File);
            return known;
        }

        private bool? Check(JsonValue schema, Scope scope, JsonValue value) => schema switch
        {
            // Draft 4 has neither as a schema, but for additionalProperties (Additional).
            JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } when !SchemaDialects.HasBooleans(scope.Draft) => null,
            JsonOtherValue { Kind: JsonTokenType.True } => true,
            JsonOtherValue { Kind: JsonTokenType.False } => false,
            JsonObjectValue keywords => SchemaDialects.Of(keywords, scope.Draft, scope.Document.Root) is { } own ? Keywords(keywords, In(keywords, scope, own), value) : null,
            _ => null,
        };

        private bool? Keywords(JsonObjectValue schema, Scope scope, JsonValue value)
        {
            var members = Members(schema);

            // OpenAPI 3.0's nullable allows null only beside a type and where no enum refuses it, and many tools take it to allow null anywhere.
            var nullable = scope.Draft == SchemaDraft.OpenApi30 ? members.GetValueOrDefault("nullable") : null;
            if (nullable is not null && nullable.Value is not JsonOtherValue { Kind: JsonTokenType.False } && Kind(value) == "null")
                return null;
            foreach (var name in members.Keys.Where(k => (nullable is not null && k == "nullable") || SchemaDialects.IsOpenApiAnnotation(k, scope.Draft, scope.Document.Root)).ToList())
                members.Remove(name);
            if (marked)
                scope = scope with { Beside = [.. scope.Beside, new Applied<SchemaPlace>(schema, scope.Place)] };
            if (members.TryGetValue("$ref", out var reference))
            {
                // Draft 2020-12 applies a reference's siblings too; older drafts ignore them. Which one the author meant is not
                // known, so a reference with siblings is can't say.
                return members.Keys.Any(k => k != "$ref" && !Annotations.Contains(k)) ? null : Reference(reference, scope, value);
            }

            var kind = Kind(value);
            var results = new List<bool?>();
            foreach (var (name, member) in members)
            {
                if (Annotations.Contains(name) || (Applies.TryGetValue(name, out var type) && type != kind))
                    continue;
                if (name == "id" && scope.Draft == SchemaDraft.Draft4)
                    continue;
                results.Add(Keyword(name, member.Value, members, scope, value));
            }

            return All(results);
        }

        /// <summary>One keyword's verdict on a value of the type it applies to.</summary>
        private bool? Keyword(string name, JsonValue argument, Dictionary<string, JsonMember> members, Scope scope, JsonValue value) => name switch
        {
            _ when !SchemaDialects.Has(scope.Draft, name) => null,
            "exclusiveMinimum" or "exclusiveMaximum" when !SchemaDialects.HasExclusiveBounds(scope.Draft) => null,
            "type" => Type(argument, scope, value),
            "enum" => argument is JsonArrayValue list ? Any([.. list.Items.Select(i => Same(i, value))]) : null,
            "const" => Same(argument, value),
            "properties" => Properties(argument, scope, (JsonObjectValue)value),
            "required" => argument is JsonArrayValue list && list.Items.All(i => i is JsonStringValue)
                ? All([.. list.Items.Cast<JsonStringValue>().Select(k => Has((JsonObjectValue)value, k.Value) ? true : MayBeLeftOut(k.Value, scope) ? null : (bool?)false)])
                : null,
            "additionalProperties" => Additional(argument, members, scope, (JsonObjectValue)value),
            "minProperties" => Count(argument) is { } least ? Keys((JsonObjectValue)value).Count >= least : null,
            "maxProperties" => Count(argument) is { } most ? Keys((JsonObjectValue)value).Count <= most : null,
            "dependentRequired" => DependentRequired(argument, (JsonObjectValue)value),

            // Which keys a pattern matches isn't decided here (ECMA 262's regular expressions aren't .NET's); with no key, nothing is asked.
            "patternProperties" or "propertyNames" => Keys((JsonObjectValue)value).Count == 0 ? true : null,
            "items" => Items(argument, members, scope, (JsonArrayValue)value),
            "prefixItems" => Prefix(argument, scope, (JsonArrayValue)value),
            "minItems" => Count(argument) is { } least ? ((JsonArrayValue)value).Items.Count >= least : null,
            "maxItems" => Count(argument) is { } most ? ((JsonArrayValue)value).Items.Count <= most : null,
            "uniqueItems" => Unique(argument, (JsonArrayValue)value),
            "minLength" => Count(argument) is { } least ? CodePoints((JsonStringValue)value) >= least : null,
            "maxLength" => Count(argument) is { } most ? CodePoints((JsonStringValue)value) <= most : null,
            "format" => Format(argument, (JsonStringValue)value),
            "minimum" => Compare(argument, value, c => c >= 0),
            "maximum" => Compare(argument, value, c => c <= 0),
            "exclusiveMinimum" => Compare(argument, value, c => c > 0),
            "exclusiveMaximum" => Compare(argument, value, c => c < 0),
            "multipleOf" => Number(argument) is { } step && Number(value) is { } n ? n.IsMultipleOf(step) : null,
            "allOf" => argument is JsonArrayValue { Items.Count: > 0 } all ? All([.. all.Items.Select(s => Check(s, scope, value))]) : null,
            "anyOf" => argument is JsonArrayValue { Items.Count: > 0 } any ? Any([.. any.Items.Select(s => Check(s, scope, value))]) : null,
            "oneOf" => argument is JsonArrayValue { Items.Count: > 0 } one ? One([.. one.Items.Select(s => Check(s, scope, value))]) : null,
            "not" => Check(argument, scope, value) is { } inner ? !inner : null,
            "if" => Conditional(argument, members, scope, value),
            "then" or "else" => true, // read with "if": alone, each is ignored
            _ => null,
        };

        private bool? Reference(JsonMember reference, Scope scope, JsonValue value)
        {
            if (reference.Value is not JsonStringValue { Value: var target })
                return null;
            var (location, fragment) = SchemaAddresses.Split(target);
            if (DeclaredSchema.IsRemote(location))
                return null;
            var (into, from) = (scope.Document, scope.Home);
            if (location.Length > 0)
            {
                // A document with an address of its own resolves a relative reference against that, not its file, so it is can't say.
                if (from.Inside || (into.Root is JsonObjectValue root && SchemaAddresses.Keyword(root, SchemaDialects.Of(root, scope.Draft, root) ?? scope.Draft) is not null))
                    return null;
                var file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(into.File) ?? "", Uri.UnescapeDataString(location)));
                if ((!SchemaDialects.IsOpenApi(scope.Draft) && Addresses(into).Holds(location, file == into.File)) || check.Documents.GetValueOrDefault(file) is not { } loaded)
                    return null;
                (into, from) = (loaded, SchemaHome.Of(loaded, scope.Draft));
            }

            // A fragment that isn't a pointer names an anchor ($anchor), which isn't followed.
            if (from.Doubt is not null || (!SchemaDialects.IsOpenApi(from.Draft) && Addresses(into).Shared(from.Address)) || JsonPointer.Resolve(from.Value, "", fragment) is not var (schema, _))
                return null;
            if (following.Any(f => ReferenceEquals(f.Target, schema) && ReferenceEquals(f.Value, value)))
                return null;
            following.Add((schema, value));
            try
            {
                return At(schema, into, from, Uri.UnescapeDataString(fragment), value, scope.Marks, scope.Beside);
            }
            finally
            {
                following.RemoveAt(following.Count - 1);
            }
        }

        private static bool? Type(JsonValue argument, Scope scope, JsonValue value)
        {
            var names = argument switch
            {
                JsonStringValue one => [one.Value],
                JsonArrayValue many when many.Items.All(i => i is JsonStringValue) => many.Items.Cast<JsonStringValue>().Select(i => i.Value).ToList(),
                _ => null,
            };
            if (names is null)
                return null;
            var kind = Kind(value);
            var integer = kind == "number" && Number(value) is { } n ? n.IsInteger : (bool?)null;

            // The integer of draft 4, and so of OpenAPI before 3.1, has no fraction and no exponent, so 1.0 and 1e2 are none there, though not every validator says so.
            if (integer == true && scope.Draft <= SchemaDraft.Draft4 && value is JsonOtherValue { Text: var text } && text.AsSpan().IndexOfAny('.', 'e', 'E') >= 0)
                integer = null;
            bool? result = false;
            foreach (var name in names)
            {
                switch (name)
                {
                    case "integer" when kind == "number":
                        if (integer is null)
                            result = result == true ? true : null;
                        else if (integer.Value)
                            result = true;
                        break;
                    case "string" or "number" or "boolean" or "object" or "array" or "null":
                        if (name == kind)
                            result = true;
                        break;
                    case "integer":
                        break;
                    default:
                        return null;
                }
            }

            return result;
        }

        private bool? Properties(JsonValue argument, Scope scope, JsonObjectValue value)
        {
            if (argument is not JsonObjectValue properties)
                return null;
            var named = Members(properties);
            var applying = Applying(scope);
            return All([.. Keys(value).Where(named.ContainsKey).Select(k => Check(named[k].Value, Of(scope, Applied.OfKey(applying, k)), Member(value, k)))]);
        }

        /// <summary>Whether OpenAPI lets the key be left out though <c>required</c> lists it: a schema that may apply to it says it is only read or only written.</summary>
        private bool MayBeLeftOut(string key, Scope scope) => scope.Marks != KeyMarks.None && Applied.Marked(Applied.OfKey(Applying(scope), key), scope.Marks);

        private bool? Additional(JsonValue argument, Dictionary<string, JsonMember> members, Scope scope, JsonObjectValue value)
        {
            // Which keys a pattern of patternProperties matches isn't decided here (ECMA 262's regular expressions are not .NET's).
            var extra = Keys(value).Where(k => !(members.TryGetValue("properties", out var p) && p.Value is JsonObjectValue o && Members(o).ContainsKey(k))).ToList();
            if (extra.Count == 0)
                return true;
            if (members.ContainsKey("patternProperties"))
                return null;
            return argument is JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } any
                ? any.Kind == JsonTokenType.True
                : All([.. extra.Select(k => Check(argument, Of(scope, Applied.OfKey(Applying(scope), k)), Member(value, k)))]);
        }

        private static bool? DependentRequired(JsonValue argument, JsonObjectValue value)
        {
            if (argument is not JsonObjectValue dependencies)
                return null;
            var results = new List<bool?>();
            foreach (var dependency in dependencies.Members)
            {
                if (dependency.Value is not JsonArrayValue list || list.Items.Any(i => i is not JsonStringValue))
                    return null;
                results.Add(!Has(value, dependency.Name) || list.Items.Cast<JsonStringValue>().All(k => Has(value, k.Value)));
            }

            return All(results);
        }

        private bool? Items(JsonValue argument, Dictionary<string, JsonMember> members, Scope scope, JsonArrayValue value)
        {
            // An array of schemas is a tuple in drafts before 2020-12, and not a schema in 2020-12.
            if (argument is JsonArrayValue)
                return null;
            var skip = members.TryGetValue("prefixItems", out var prefix) && prefix.Value is JsonArrayValue p ? p.Items.Count : 0;
            return All([.. value.Items.Skip(skip).Select(i => Check(argument, Of(scope, Applied.OfItems(Applying(scope))), i))]);
        }

        private bool? Prefix(JsonValue argument, Scope scope, JsonArrayValue value) =>
            argument is JsonArrayValue schemas
                ? All([.. value.Items.Take(schemas.Items.Count).Select((item, i) => Check(schemas.Items[i], Of(scope, Applied.OfItems(Applying(scope))), item))])
                : null;

        private static bool? Unique(JsonValue argument, JsonArrayValue value) => argument switch
        {
            JsonOtherValue { Kind: JsonTokenType.False } => true,
            JsonOtherValue { Kind: JsonTokenType.True } => All([.. value.Items.SelectMany((a, i) => value.Items.Skip(i + 1).Select(b => Same(a, b) is { } same ? !same : (bool?)null))]),
            _ => null,
        };

        private bool? Conditional(JsonValue condition, Dictionary<string, JsonMember> members, Scope scope, JsonValue value)
        {
            var branch = Check(condition, scope, value) switch
            {
                true => "then",
                false => "else",
                _ => null,
            };
            if (branch is null)
                return null;
            return members.TryGetValue(branch, out var schema) ? Check(schema.Value, scope, value) : true;
        }

        /// <summary>
        /// A string's format, checked where the format's grammar is plain: <c>date</c> (RFC 3339's full-date), <c>date-time</c> and
        /// <c>uuid</c>. Any other format is can't say, since validators differ on whether a format is asserted at all.
        /// </summary>
        private static bool? Format(JsonValue argument, JsonStringValue value)
        {
            if (argument is not JsonStringValue { Value: var format })
                return null;
            var text = value.Value;
            return format switch
            {
                "date" => FullDate().IsMatch(text) && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? true : null,
                "uuid" => Uuid().IsMatch(text) ? true : null,
                _ => null,
            };
        }

        private static bool? Compare(JsonValue argument, JsonValue value, Func<int, bool> holds) =>
            Number(argument) is { } bound && Number(value) is { } n ? holds(n.CompareTo(bound)) : null;
    }

    /// <summary>A JSON value's type, as <c>type</c> names it; a number is <c>number</c>, whether or not it is an integer.</summary>
    private static string Kind(JsonValue value) => value switch
    {
        JsonObjectValue => "object",
        JsonArrayValue => "array",
        JsonStringValue => "string",
        JsonOtherValue { Kind: JsonTokenType.Number } => "number",
        JsonOtherValue { Kind: JsonTokenType.True or JsonTokenType.False } => "boolean",
        _ => "null",
    };

    /// <summary>
    /// A number's exact value, whatever its size or exponent (<see cref="JsonNumber"/>): a <c>decimal</c> would round <c>1e-30</c> to
    /// 0, so that <c>maximum: 0</c> allowed it, a wrong yes. Null only for a value that isn't a number.
    /// </summary>
    private static JsonNumber? Number(JsonValue value) =>
        value is JsonOtherValue { Kind: JsonTokenType.Number, Text: var text } ? JsonNumber.Parse(text) : null;

    /// <summary>A count a keyword takes: a whole number, zero or more; null for anything else.</summary>
    private static int? Count(JsonValue argument) =>
        argument is JsonOtherValue { Kind: JsonTokenType.Number, Text: var text } && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int CodePoints(JsonStringValue value) => value.Value.EnumerateRunes().Count();

    /// <summary>Whether two JSON values are equal as JSON Schema compares them: numbers by value, objects whatever their keys' order.</summary>
    private static bool? Same(JsonValue a, JsonValue b) => (a, b) switch
    {
        (JsonStringValue x, JsonStringValue y) => x.Value == y.Value,
        (JsonOtherValue { Kind: JsonTokenType.Number }, JsonOtherValue { Kind: JsonTokenType.Number }) =>
            Number(a) is { } x && Number(b) is { } y ? x == y : null,
        (JsonOtherValue x, JsonOtherValue y) => x.Kind == y.Kind,
        (JsonArrayValue x, JsonArrayValue y) => x.Items.Count == y.Items.Count ? All([.. x.Items.Zip(y.Items, Same)]) : false,
        (JsonObjectValue x, JsonObjectValue y) => Keys(x).Count == Keys(y).Count && Keys(x).All(k => Has(y, k))
            ? All([.. Keys(x).Select(k => Same(Member(x, k), Member(y, k)))])
            : false,
        _ => false,
    };

    /// <summary>Every verdict holds: no where one is no, else can't say where one is, else yes.</summary>
    private static bool? All(List<bool?> verdicts) =>
        verdicts.Contains(false) ? false : verdicts.Contains(null) ? null : true;

    /// <summary>Some verdict holds: yes where one is yes, else can't say where one is, else no.</summary>
    private static bool? Any(List<bool?> verdicts) =>
        verdicts.Contains(true) ? true : verdicts.Contains(null) ? null : false;

    /// <summary>Exactly one verdict holds; can't say wherever one is can't say.</summary>
    private static bool? One(List<bool?> verdicts) =>
        verdicts.Contains(null) ? null : verdicts.Count(v => v == true) == 1;

    private static HashSet<string> Keys(JsonObjectValue value) => [.. value.Members.Select(m => m.Name)];

    private static bool Has(JsonObjectValue value, string key) => value.Members.Any(m => m.Name == key);

    private static JsonValue Member(JsonObjectValue value, string key) => value.Members.First(m => m.Name == key).Value;

    private static Dictionary<string, JsonMember> Members(JsonValue schema)
    {
        var members = new Dictionary<string, JsonMember>(StringComparer.Ordinal);
        if (schema is JsonObjectValue obj)
        {
            foreach (var member in obj.Members)
                members[member.Name] = member;
        }

        return members;
    }

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex FullDate();

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();
}
