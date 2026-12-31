namespace Haruspex.Config;

/// <summary>
/// The addresses the schemas of one file have: each one's <c>$id</c>, or <c>id</c> in draft 4, resolved against those around it, and
/// the root's, which is its <c>$id</c> or else the file's own. A reference that names a file by an address one of them has may
/// mean that schema (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
internal sealed class SchemaAddresses
{
    /// <summary>The schemas that have each address, and whether each draft ignores it there (<see cref="Ignored(JsonObjectValue, SchemaDraft)"/>).</summary>
    private readonly Dictionary<string, List<(JsonValue Schema, bool Ignored)>> held = new(StringComparer.Ordinal);

    /// <summary>The file's root.</summary>
    private readonly JsonValue file;

    /// <summary>The addresses in the file whose root is <paramref name="value"/>, and which has the address <paramref name="place"/> unless it gives itself another.</summary>
    public SchemaAddresses(JsonValue value, string place)
    {
        file = value;
        var root = OfRoot(value, place);
        Add(root, value, Ignored(value) is not null);
        if (SchemaDialects.IsJsonSchema(value))
        {
            var (draft, unread) = SchemaDialects.AtRoot(value, SchemaDraft.Draft202012);
            Inside(value, SchemaDialects.HeldAtRoot(value), draft, unread is null, root, top: true);
        }
    }

    /// <summary>Whether two or more schemas have the address <paramref name="address"/>, so that which one it names isn't defined.</summary>
    public bool Shared(string address) => held.TryGetValue(address, out var schemas) && schemas.Count > 1;

    /// <summary>Whether a schema has the address <paramref name="address"/>.</summary>
    /// <param name="address">The address.</param>
    /// <param name="reference">The reference that names it: a schema whose own reference it is doesn't count where its draft ignores the address beside one.</param>
    /// <param name="orRoot">Whether the file's root counts.</param>
    public bool Has(string address, JsonValue reference, bool orRoot) =>
        held.TryGetValue(address, out var schemas) && schemas.Any(s => (orRoot || !ReferenceEquals(s.Schema, file)) && !(s.Ignored && Refers(s.Schema, reference)));

    private static bool Refers(JsonValue schema, JsonValue reference) =>
        schema is JsonObjectValue { Members: var members } && members.Any(m => m.Name == "$ref" && ReferenceEquals(m.Value, reference));

    /// <summary>The address of a file's place on disk, or the URL it was fetched from.</summary>
    /// <param name="file">The file's path, or its URL.</param>
    public static string Place(string file) => new Uri(OpenApiDocuments.IsUrl(file) ? file : Path.GetFullPath(file)).AbsoluteUri;

    /// <summary>The address of a file's root: its own <c>$id</c>, resolved against <paramref name="place"/>, the address the file has without one, or that.</summary>
    public static string OfRoot(JsonValue value, string place) =>
        value is JsonObjectValue schema && SchemaDialects.HeldAtRoot(value) == SchemaDialects.Held.Schema
            && Keyword(schema, SchemaDialects.Of(schema, SchemaDraft.Draft202012, value) ?? SchemaDraft.Draft202012) is { Value: JsonStringValue { Value: var written } }
            ? Resolve(place, Split(written).Location) ?? place
            : place;

    /// <summary>The address a file's root writes beside a <c>$ref</c> in a draft that ignores it there, without its fragment; null where there is none.</summary>
    public static string? Ignored(JsonValue root) =>
        root is JsonObjectValue schema && SchemaDialects.HeldAtRoot(root) == SchemaDialects.Held.Schema
            ? Ignored(schema, SchemaDialects.Of(schema, SchemaDraft.Draft202012, root) ?? SchemaDraft.Draft202012)
            : null;

    /// <summary>The same of any schema. Up to draft 7 what stands beside a <c>$ref</c> is ignored, but tools that bundle files write an address there.</summary>
    private static string? Ignored(JsonObjectValue schema, SchemaDraft draft) =>
        !SchemaDialects.IsOpenApi(draft) && draft <= SchemaDraft.Draft7 && schema.Members.Any(m => m.Name == "$ref")
            && schema.Members.LastOrDefault(m => m.Name == Name(draft)) is { Value: JsonStringValue { Value: var written } } && Split(written).Location is { Length: > 0 } location
            ? location
            : null;

    /// <summary>
    /// The keyword by which a schema gives itself an address in <paramref name="draft"/>, null when it has none. Up to draft 7, what
    /// stands beside a <c>$ref</c> is ignored.
    /// </summary>
    public static JsonMember? Keyword(JsonObjectValue schema, SchemaDraft draft)
    {
        if (SchemaDialects.IsOpenApi(draft))
            return null;
        var name = Name(draft);
        return draft <= SchemaDraft.Draft7 && schema.Members.Any(m => m.Name == "$ref") ? null : schema.Members.LastOrDefault(m => m.Name == name);
    }

    /// <summary>The name of that keyword.</summary>
    public static string Name(SchemaDraft draft) => draft == SchemaDraft.Draft4 ? "id" : "$id";

    /// <summary>A reference's location and its fragment, without the <c>#</c>.</summary>
    public static (string Location, string Fragment) Split(string reference)
    {
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 ? (reference, "") : (reference[..hash], reference[(hash + 1)..]);
    }

    /// <summary>What <paramref name="location"/> names from <paramref name="around"/>, null when it is no URI.</summary>
    public static string? Resolve(string around, string location) =>
        location.Length == 0 ? around : Uri.TryCreate(new Uri(around), location, out var named) ? named.AbsoluteUri : null;

    private void Add(string address, JsonValue schema, bool ignored)
    {
        if (!held.TryGetValue(address, out var schemas))
            held[address] = schemas = [];
        if (!schemas.Exists(s => ReferenceEquals(s.Schema, schema)))
            schemas.Add((schema, ignored));
    }

    /// <summary>
    /// Counts what <paramref name="schema"/> may give itself as an address in a dialect haruspex doesn't read: its <c>$id</c>, and its <c>id</c>, which draft 3 writes. Gives the address around what it holds.
    /// </summary>
    private string Unread(JsonObjectValue schema, string around, bool top)
    {
        // The root's "$id" is in the address around it already.
        var inner = around;
        foreach (var member in schema.Members.Where(m => m.Name == "id" || (m.Name == "$id" && !top)).OrderBy(m => m.Name == "$id"))
        {
            if (member.Value is JsonStringValue { Value: var written } && Split(written) is var (location, fragment) && (location.Length > 0 || fragment.Length == 0) && Resolve(around, location) is { } address)
            {
                Add(address, schema, ignored: false);
                inner = top && schema.Members.Any(m => m.Name == "$id") ? inner : address;
            }
        }

        return inner;
    }

    /// <summary>
    /// Counts the addresses in <paramref name="value"/>. One in a place haruspex doesn't know to be a schema counts too, so that none is
    /// missed. What a schema holds as data, such as a <c>default</c>, has none.
    /// </summary>
    private void Inside(JsonValue value, SchemaDialects.Held place, SchemaDraft draft, bool read, string around, bool top)
    {
        if (place == SchemaDialects.Held.Data)
            return;
        if (value is JsonArrayValue array)
        {
            foreach (var item in array.Items)
                Inside(item, SchemaDialects.Inside(place, value, "", item), draft, read, around, top: false);
            return;
        }

        if (value is not JsonObjectValue schema)
            return;
        if (place != SchemaDialects.Held.Schemas)
        {
            if (schema.Members.Any(m => m.Name == "$schema") && !(top && SchemaDialects.IsOpenApi(file)))
                (draft, read) = SchemaDialects.Of(schema, draft, file) is { } own ? (own, true) : (draft, false);
            if (!read)
            {
                around = Unread(schema, around, top);
            }
            else if (!top && Keyword(schema, draft) is { Value: JsonStringValue { Value: var written } })
            {
                var (location, fragment) = Split(written);
                if ((location.Length > 0 || fragment.Length == 0) && Resolve(around, location) is { } address)
                {
                    Add(address, schema, ignored: false);
                    around = address;
                }
            }
            else if (!top && Ignored(schema, draft) is { } beside && Resolve(around, beside) is { } unsure)
            {
                Add(unsure, schema, ignored: true);
            }
        }

        foreach (var member in schema.Members)
            Inside(member.Value, SchemaDialects.Inside(place, value, member.Name, member.Value), draft, read, around, top: false);
    }
}
