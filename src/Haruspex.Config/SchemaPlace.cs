using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>Where a declaration's schema is: what a reference in it, or in a schema it holds, is read from.</summary>
/// <param name="Document">The document it is in.</param>
/// <param name="Draft">The draft it is read by.</param>
/// <param name="Home">The schema a pointer in it starts at.</param>
internal sealed record SchemaPlace(SchemaDocument Document, SchemaDraft Draft, SchemaHome Home)
{
    /// <summary>
    /// Which marks (<see cref="KeyMarks"/>) let a key be left out though <c>required</c> lists it, by the OpenAPI document <paramref name="root"/>, or in a file
    /// it refers to; none for a file of schemas. OpenAPI 3.0 applies <c>required</c> to a key only written in a request alone, and to one only read in a reply
    /// alone; Swagger 2.0 has only the second. From 3.1 on both are annotations, and only a reply is known to leave out a key only written
    /// (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
    /// </summary>
    /// <param name="root">The document's root.</param>
    /// <param name="reply">Whether what is declared is a reply, an endpoint's response; whether anything else was a request or a reply isn't known.</param>
    public static KeyMarks MayLeaveOut(JsonValue root, bool reply) => (SchemaDialects.AtRoot(root, SchemaDraft.Draft202012).Draft, reply) switch
    {
        _ when !SchemaDialects.IsOpenApi(root) => KeyMarks.None,
        (SchemaDraft.OpenApi30, false) => KeyMarks.ReadOnly | KeyMarks.WriteOnly,
        (SchemaDraft.Swagger20, _) => reply ? KeyMarks.None : KeyMarks.ReadOnly,
        _ => reply ? KeyMarks.WriteOnly : KeyMarks.None,
    };

    /// <summary>
    /// The schemas that may apply to a value, read without reporting anything: a schema that can't be read (a reference that names nothing sure, or a dialect
    /// not read) may say anything.
    /// </summary>
    /// <param name="open">The file a path names from a document, or null when there is none to read.</param>
    /// <param name="addresses">The addresses of a document's schemas.</param>
    public static AppliedSchemas<SchemaPlace> Applied(Func<SchemaDocument, string, SchemaDocument?> open, Func<SchemaDocument, SchemaAddresses> addresses) =>
        new((place, _, schema) => place.In(schema), (applied, reference) => Refer(applied, reference, open, addresses));

    /// <summary>The place of <paramref name="schema"/>, held by one in this.</summary>
    private SchemaPlace In(JsonObjectValue schema)
    {
        // One in a dialect not read keeps the draft around it: only whether it says a key is read or written alone is asked, which every dialect writes so.
        var draft = SchemaDialects.Of(schema, Draft, Document.Root) ?? Draft;
        return this with
        {
            Draft = draft,
            Home = ReferenceEquals(schema, Document.Root) || !SchemaDialects.IsJsonSchema(Document.Root) ? Home : Home.In(schema, "", draft, known: true),
        };
    }

    private static Applied<SchemaPlace>? Refer(Applied<SchemaPlace> applied, JsonMember reference, Func<SchemaDocument, string, SchemaDocument?> open, Func<SchemaDocument, SchemaAddresses> addresses)
    {
        var place = applied.Place;
        var unknown = new Applied<SchemaPlace>(AppliedSchemas<SchemaPlace>.Unknown, place);
        if (reference is not { Name: "$ref", Value: JsonStringValue { Value: var target } })
            return unknown;
        var (location, fragment) = SchemaAddresses.Split(target);
        var (document, from) = (place.Document, place.Home);
        if (location.Length > 0)
        {
            var name = Uri.UnescapeDataString(location);
            if (DeclaredSchema.IsRemote(location) || SharePath.Is(name) || from.Inside)
                return unknown;
            var file = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document.File) ?? "", name));
            if ((!SchemaDialects.IsOpenApi(place.Draft) && addresses(document).Holds(location, file == Path.GetFullPath(document.File))) || open(document, file) is not { } loaded)
                return unknown;
            (document, from) = (loaded, SchemaHome.Of(loaded, place.Draft));
        }

        if (from.Doubt is not null
            || (!SchemaDialects.IsOpenApi(from.Draft) && addresses(document).Shared(from.Address))
            || JsonPointer.Resolve(from.Value, "", fragment) is not var (value, _)
            || SchemaDialects.Around(document, from, Uri.UnescapeDataString(fragment)) is not (var draft, null, { } home))
        {
            return unknown;
        }

        // A schema that is true or false says nothing of a key.
        return value is JsonObjectValue schema ? new Applied<SchemaPlace>(schema, new SchemaPlace(document, draft, home).In(schema)) : null;
    }
}
