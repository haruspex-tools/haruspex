namespace Haruspex.Config;

/// <summary>
/// The addresses the schemas of one file have: each one's <c>$id</c>, or <c>id</c> in draft 4, resolved against those around it, and
/// the root's, which is its <c>$id</c> or else the file's own place. A reference that names a file by an address one of them has may
/// mean that schema (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
internal sealed class SchemaAddresses
{
    /// <summary>How many schemas have each address.</summary>
    private readonly Dictionary<string, int> held = new(StringComparer.Ordinal);

    private readonly string root;

    /// <summary>The file's root.</summary>
    private readonly JsonValue file;

    /// <summary>The addresses in the file at <paramref name="place"/>, a full path or a URL, whose root is <paramref name="value"/>.</summary>
    public SchemaAddresses(JsonValue value, string place)
    {
        file = value;
        root = OfRoot(value, place);
        Add(root);
        if (SchemaDialects.IsJsonSchema(value))
            Inside(value, SchemaDialects.HeldAtRoot(value), SchemaDialects.AtRoot(value, SchemaDraft.Draft202012).Draft, root, top: true);
    }

    /// <summary>Whether two or more schemas have the address <paramref name="address"/>, so that which one it names isn't defined.</summary>
    public bool Shared(string address) => held.GetValueOrDefault(address) > 1;

    /// <summary>
    /// Whether <paramref name="location"/>, a reference's without its fragment, written where no schema inside the file gives an address,
    /// names a schema the file holds.
    /// </summary>
    /// <param name="location">The location.</param>
    /// <param name="itself">Whether haruspex finds the file itself there, so that the root is what it means either way.</param>
    public bool Holds(string location, bool itself) =>
        Resolve(root, location) is { } named && held.TryGetValue(named, out var schemas) && !(itself && schemas == 1 && named == root);

    /// <summary>The address of a file's root: its own <c>$id</c>, resolved against the file's place, or that place.</summary>
    public static string OfRoot(JsonValue value, string file)
    {
        var place = new Uri(OpenApiDocuments.IsUrl(file) ? file : Path.GetFullPath(file)).AbsoluteUri;
        return value is JsonObjectValue schema && SchemaDialects.HeldAtRoot(value) == SchemaDialects.Held.Schema
            && Keyword(schema, SchemaDialects.Of(schema, SchemaDraft.Draft202012, value) ?? SchemaDraft.Draft202012) is { Value: JsonStringValue { Value: var written } }
            ? Resolve(place, Split(written).Location) ?? place
            : place;
    }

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

    private void Add(string address) => held[address] = held.GetValueOrDefault(address) + 1;

    /// <summary>
    /// Counts the addresses in <paramref name="value"/>. One in a place haruspex doesn't know to be a schema counts too, so that none is
    /// missed. What a schema holds as data, such as a <c>default</c>, has none.
    /// </summary>
    private void Inside(JsonValue value, SchemaDialects.Held place, SchemaDraft draft, string around, bool top)
    {
        if (place == SchemaDialects.Held.Data)
            return;
        if (value is JsonArrayValue array)
        {
            foreach (var item in array.Items)
                Inside(item, SchemaDialects.Inside(place, value, "", item), draft, around, top: false);
            return;
        }

        if (value is not JsonObjectValue schema)
            return;
        if (place != SchemaDialects.Held.Schemas)
        {
            draft = SchemaDialects.Of(schema, draft, file) ?? draft;
            if (!top && Keyword(schema, draft) is { Value: JsonStringValue { Value: var written } })
            {
                var (location, fragment) = Split(written);
                if ((location.Length > 0 || fragment.Length == 0) && Resolve(around, location) is { } address)
                {
                    Add(address);
                    around = address;
                }
            }
        }

        foreach (var member in schema.Members)
            Inside(member.Value, SchemaDialects.Inside(place, value, member.Name, member.Value), draft, around, top: false);
    }
}
