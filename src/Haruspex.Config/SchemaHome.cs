namespace Haruspex.Config;

/// <summary>
/// The schema a pointer without a file starts at: the nearest one around it that gives itself an address, or its file's root
/// (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
/// <param name="Value">The schema.</param>
/// <param name="Path">Its place, as problems write one.</param>
/// <param name="Address">Its address, which its references are resolved against.</param>
/// <param name="Draft">The draft around it.</param>
internal sealed record SchemaHome(JsonValue Value, string Path, string Address, SchemaDraft Draft)
{
    /// <summary>Whether it is a schema inside its file, and not the file's root.</summary>
    public bool Inside { get; init; }

    /// <summary>Why no pointer can be sure to start here, as a message says it after "refers to it from"; null when one can.</summary>
    public string? Doubt { get; init; }

    /// <summary>The root of <paramref name="document"/>, where a pointer starts when no schema around it has an address.</summary>
    /// <param name="document">The document.</param>
    /// <param name="from">The draft of the schema that refers to it, null for one a declaration names: OpenAPI before 3.1 reads the files it refers to by its own rules.</param>
    public static SchemaHome Of(SchemaDocument document, SchemaDraft? from = null) =>
        new(document.Root, document.RootPath, SchemaAddresses.OfRoot(document.Root, document.File), from is { } rules && SchemaDialects.IsOpenApi(rules) ? rules : SchemaDraft.Draft202012);

    /// <summary>
    /// The home of what is in <paramref name="schema"/>, itself included: the schema, where it gives itself an address, and else this.
    /// </summary>
    /// <param name="schema">The schema, below the file's root.</param>
    /// <param name="path">Its place.</param>
    /// <param name="draft">The draft it is read by, its own <c>$schema</c> counted.</param>
    /// <param name="known">Whether its place says it is a schema: otherwise it may be data.</param>
    public SchemaHome In(JsonObjectValue schema, string path, SchemaDraft draft, bool known)
    {
        if (SchemaAddresses.Keyword(schema, draft) is not { } keyword || (!known && keyword.Value is not JsonStringValue))
            return this;
        var home = new SchemaHome(schema, path, Address, draft) { Inside = true };
        if (keyword.Value is not JsonStringValue { Value: var written })
            return home with { Doubt = $"a schema whose \"{keyword.Name}\" is no string" };
        if (!known)
            return home with { Doubt = $"inside a value with \"{keyword.Name}\": \"{written}\", which may be data and may be a schema with an address of its own" };

        // A fragment alone was a name up to draft 7, and moves nothing.
        var (location, fragment) = SchemaAddresses.Split(written);
        if (fragment.Length > 0 && location.Length == 0 && draft <= SchemaDraft.Draft7)
            return this;
        if (fragment.Length > 0 && draft != SchemaDraft.Draft4)
            return home with { Doubt = $"a schema with \"{keyword.Name}\": \"{written}\", whose fragment has no meaning in {SchemaDialects.Name(draft)}" };
        return SchemaAddresses.Resolve(Address, location) is { } address
            ? home with { Address = address }
            : home with { Doubt = $"a schema with \"{keyword.Name}\": \"{written}\", which is no URI" };
    }
}
