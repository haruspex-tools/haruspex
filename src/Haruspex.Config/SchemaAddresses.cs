namespace Haruspex.Config;

/// <summary>
/// The addresses the schemas of one file have: each one's <c>$id</c>, or <c>id</c> in draft 4, resolved against those around it, and
/// the root's, which is its <c>$id</c> or else the file's own. A reference that names a file by an address one of them has may
/// mean that schema (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
internal sealed class SchemaAddresses
{
    /// <summary>The schemas that have each address.</summary>
    private readonly Dictionary<string, List<HeldSchema>> held = new(StringComparer.Ordinal);

    /// <summary>The file's root.</summary>
    private readonly JsonValue file;

    /// <summary>The addresses in the file whose root is <paramref name="value"/>, and which has the address <paramref name="place"/> unless it gives itself another.</summary>
    public SchemaAddresses(JsonValue value, string place)
    {
        file = value;
        var root = OfRoot(value, place);
        var (draft, unread) = SchemaDialects.AtRoot(value, SchemaDraft.Draft202012);
        var written = Written(value, draft);
        var clean = written is null || IsValid(written.Value.Location);
        var top = new HeldSchema(value, written?.Location, "", draft)
        {
            Ignored = Ignored(value) is not null,
            Clean = clean,
            Sure = clean && written is not { Fragment.Length: > 0 } && !IsOfFile(written?.Location),
        };
        Add(root, top);
        if (SchemaDialects.IsJsonSchema(value))
            Inside(value, new Around(SchemaDialects.HeldAtRoot(value), draft, unread is null, root, clean, "", SchemaDialects.IsOpenApi(value) ? OpenApiSchemas.Length : 0), top: true);
    }

    /// <summary>The way to the schemas of an OpenAPI document, from its root: the one place there that surely holds some.</summary>
    private static readonly string[] OpenApiSchemas = ["components", "schemas"];

    /// <summary>What is known of a value where <see cref="Inside"/> looks for addresses.</summary>
    /// <param name="Place">What it is.</param>
    /// <param name="Draft">The draft around it.</param>
    /// <param name="Read">Whether haruspex reads the dialect around it.</param>
    /// <param name="Address">The nearest address around it.</param>
    /// <param name="Clean">Whether that one is sure (<see cref="HeldSchema.Clean"/>).</param>
    /// <param name="Path">Its place from the file's root.</param>
    /// <param name="ToSchemas">How many of <see cref="OpenApiSchemas"/> are left from it, where it is on the way there; otherwise 0.</param>
    private readonly record struct Around(SchemaDialects.Held Place, SchemaDraft Draft, bool Read, string Address, bool Clean, string Path, int ToSchemas);

    /// <summary>The schemas that have the address <paramref name="address"/>.</summary>
    public IReadOnlyList<HeldSchema> Named(string address) => held.TryGetValue(address, out var schemas) ? schemas : [];

    /// <summary>Whether what <paramref name="schema"/> resolves its references against is sure (<see cref="HeldSchema.Clean"/>).</summary>
    public bool IsClean(JsonValue schema) => held.Values.SelectMany(s => s).Any(s => ReferenceEquals(s.Schema, schema) && s.Clean);

    /// <summary>
    /// Whether an address and a reference that .NET resolves to one URI are surely the same by RFC 3986 too. .NET also takes text that is no URI, such as
    /// <c>a\b.json</c>, which it reads as <c>a/b.json</c>; then only the same text is the same address.
    /// </summary>
    public static bool Alike(string written, string location) => written == location || (IsValid(written) && IsValid(location));

    private static bool IsValid(string location) => Uri.IsWellFormedUriString(location, UriKind.RelativeOrAbsolute);

    private static bool IsOfFile(string? location) => location is not null && location.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two or more schemas have the address <paramref name="address"/>, so that which one it names isn't defined.</summary>
    public bool Shared(string address) => held.TryGetValue(address, out var schemas) && schemas.Count > 1;

    /// <summary>Whether a schema has the address <paramref name="address"/>.</summary>
    /// <param name="address">The address.</param>
    /// <param name="reference">The reference that names it: a schema whose own reference it is doesn't count where its draft ignores the address beside one.</param>
    /// <param name="orRoot">Whether the file's root counts.</param>
    public bool Has(string address, JsonValue reference, bool orRoot) =>
        held.TryGetValue(address, out var schemas) && schemas.Any(s => (orRoot || !ReferenceEquals(s.Schema, file)) && !(s.Ignored && Refers(s.Schema, reference)));

    /// <summary>Whether <paramref name="reference"/> is the <c>$ref</c> of <paramref name="schema"/> itself.</summary>
    public static bool Refers(JsonValue schema, JsonValue reference) =>
        schema is JsonObjectValue { Members: var members } && members.Any(m => m.Name == "$ref" && ReferenceEquals(m.Value, reference));

    /// <summary>The address of a file's place on disk, or the URL it was fetched from.</summary>
    /// <param name="file">The file's path, or its URL.</param>
    public static string Place(string file) => new Uri(OpenApiDocuments.IsUrl(file) ? file : Path.GetFullPath(file)).AbsoluteUri;

    /// <summary>The address of a file's root: its own <c>$id</c>, resolved against <paramref name="place"/>, the address the file has without one, or that.</summary>
    public static string OfRoot(JsonValue value, string place) =>
        Written(value, SchemaDraft.Draft202012) is var (location, _) ? Resolve(place, location) ?? place : place;

    /// <summary>What a file's root writes as its own address; null where it writes none.</summary>
    private static (string Location, string Fragment)? Written(JsonValue root, SchemaDraft around) =>
        root is JsonObjectValue schema && SchemaDialects.HeldAtRoot(root) == SchemaDialects.Held.Schema
            && Keyword(schema, SchemaDialects.Of(schema, around, root) ?? around) is { Value: JsonStringValue { Value: var written } }
            ? Split(written)
            : null;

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

    /// <summary>
    /// What <paramref name="location"/> names from <paramref name="around"/>, null when it is no URI. Two that RFC 3986 takes to be the same are written the
    /// same: .NET sees to the case of a host, to escapes that need none and to dots, but not to the case of the escapes that stay (6.2.2.1). A backslash,
    /// which no URI holds, is read as a slash whatever the scheme, as .NET reads it but from a file's place on Linux, so that no address is missed (<see cref="Alike"/>).
    /// </summary>
    public static string? Resolve(string around, string location) =>
        location.Length == 0 ? around : Uri.TryCreate(new Uri(around), location.Replace('\\', '/'), out var named) ? InUpperCase(named.AbsoluteUri) : null;

    private static string InUpperCase(string uri) =>
        string.Create(uri.Length, uri, static (text, from) =>
        {
            for (var i = 0; i < text.Length; i++)
                text[i] = (i > 0 && from[i - 1] == '%') || (i > 1 && from[i - 2] == '%') ? char.ToUpperInvariant(from[i]) : from[i];
        });

    private void Add(string address, HeldSchema schema)
    {
        if (!held.TryGetValue(address, out var schemas))
            held[address] = schemas = [];
        if (!schemas.Exists(s => ReferenceEquals(s.Schema, schema.Schema)))
            schemas.Add(schema);
    }

    /// <summary>
    /// Finds the addresses in <paramref name="value"/>. One in a place haruspex doesn't know to be a schema counts too, so that none is
    /// missed. What a schema holds as data, such as a <c>default</c>, has none.
    /// </summary>
    private void Inside(JsonValue value, Around around, bool top)
    {
        if (around.Place == SchemaDialects.Held.Data)
            return;
        if (value is JsonArrayValue array)
        {
            foreach (var (index, item) in array.Items.Index())
                Inside(item, around with { Place = SchemaDialects.Inside(around.Place, value, "", item), Path = ConfigPath.Index(around.Path, index), ToSchemas = 0 }, top: false);
            return;
        }

        if (value is not JsonObjectValue schema)
            return;
        if (around.Place != SchemaDialects.Held.Schemas && !(top && SchemaDialects.IsOpenApi(file)))
        {
            if (schema.Members.Any(m => m.Name == "$schema"))
                around = SchemaDialects.Of(schema, around.Draft, file) is { } own ? around with { Draft = own, Read = true } : around with { Read = false };
            if (!around.Read)
                around = Unread(schema, around, top);
            else if (!top)
                around = Entered(schema, around);
        }

        // What stands beside a "$ref" says nothing up to draft 7, so no schema there is sure to be one.
        var ignored = around.Draft <= SchemaDraft.Draft7 && schema.Members.Any(m => m.Name == "$ref");
        foreach (var member in schema.Members)
        {
            var place = SchemaDialects.Inside(around.Place, value, member.Name, member.Value);
            var onTheWay = around.ToSchemas > 0 && OpenApiSchemas[^around.ToSchemas] == member.Name;
            if (onTheWay && around.ToSchemas == 1)
                place = SchemaDialects.Held.Schemas;
            else if (around.Place == SchemaDialects.Held.Schema && place is SchemaDialects.Held.Schema or SchemaDialects.Held.Schemas && (ignored || !SchemaDialects.HoldsSchemas(around.Draft, member.Name, member.Value)))
                place = SchemaDialects.Held.Unknown;
            Inside(member.Value, around with { Place = place, Path = ConfigPath.Child(around.Path, member.Name), ToSchemas = onTheWay ? around.ToSchemas - 1 : 0 }, top: false);
        }
    }

    /// <summary>
    /// What is around the values in a schema of a dialect haruspex doesn't read. What it may give itself as an address there is noted, and never sure: its <c>$id</c>, and its <c>id</c>, which draft 3 writes.
    /// </summary>
    private Around Unread(JsonObjectValue schema, Around around, bool top)
    {
        // The root's "$id" is in the address around it already.
        var inner = around;
        foreach (var member in schema.Members.Where(m => m.Name == "id" || (m.Name == "$id" && !top)).OrderBy(m => m.Name == "$id"))
        {
            if (member.Value is JsonStringValue { Value: var written } && Split(written) is var (location, fragment) && (location.Length > 0 || fragment.Length == 0) && Resolve(around.Address, location) is { } address)
            {
                Add(address, new HeldSchema(schema, location, around.Path, around.Draft));
                inner = around with { Address = top && schema.Members.Any(m => m.Name == "$id") ? around.Address : address, Clean = false };
            }
        }

        return inner;
    }

    /// <summary>What is around the values in <paramref name="schema"/>, whose own address, where it has one, is noted.</summary>
    private Around Entered(JsonObjectValue schema, Around around)
    {
        if (Keyword(schema, around.Draft) is { Value: JsonStringValue { Value: var written } })
        {
            var (location, fragment) = Split(written);
            if ((location.Length == 0 && fragment.Length > 0) || Resolve(around.Address, location) is not { } address)
                return around;
            around = around with { Address = address, Clean = around.Clean && IsValid(location) };
            Add(address, new HeldSchema(schema, location, around.Path, around.Draft)
            {
                Clean = around.Clean,

                // Text that is no URI may still be the same as a reference's.
                Sure = around is { Place: SchemaDialects.Held.Schema, Read: true } && fragment.Length == 0 && !IsOfFile(location),
            });
        }
        else if (Ignored(schema, around.Draft) is { } beside && Resolve(around.Address, beside) is { } unsure)
        {
            Add(unsure, new HeldSchema(schema, beside, around.Path, around.Draft) { Ignored = true });
        }

        return around;
    }
}
