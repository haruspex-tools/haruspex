using Haruspex.Collections;

namespace Haruspex.Config;

/// <summary>
/// The schema a pointer without a file starts at: the nearest one around it that gives itself an address, or its file's root
/// (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
/// <param name="Value">The schema.</param>
/// <param name="Path">Its place, as problems write one.</param>
/// <param name="Addresses">Its address, which its references are resolved against, from each its file may have without one of its own (<see cref="SchemaWay.Places"/>).</param>
/// <param name="Draft">The draft around it.</param>
/// <param name="Way">How its file was reached.</param>
internal sealed record SchemaHome(JsonValue Value, string Path, EquatableArray<string> Addresses, SchemaDraft Draft, SchemaWay Way)
{
    /// <summary>Whether it is a schema inside its file, and not the file's root.</summary>
    public bool Inside { get; init; }

    /// <summary>Why no pointer can be sure to start here, as a message says it after "refers to it from"; null when one can.</summary>
    public string? Doubt { get; init; }

    /// <summary>The root of <paramref name="document"/>, where a pointer starts when no schema around it has an address.</summary>
    /// <param name="document">The document, which a declaration names.</param>
    public static SchemaHome Of(SchemaDocument document) => Of(document, SchemaWay.To(FullPath(document.File), document.Root), SchemaDraft.Draft202012);

    /// <summary>The root of <paramref name="document"/>, which a reference under this names.</summary>
    /// <param name="document">The document.</param>
    /// <param name="location">The reference, without its fragment.</param>
    /// <param name="draft">The draft of the schema that refers to it: OpenAPI before 3.1 reads the files it refers to by its own rules.</param>
    public SchemaHome On(SchemaDocument document, string location, SchemaDraft draft) =>
        Of(document, Way.On(FullPath(document.File), document.Root, location, Addresses), SchemaDialects.IsOpenApi(draft) ? draft : SchemaDraft.Draft202012);

    /// <summary>A schema this one's file holds, which a reference under this names by its address.</summary>
    /// <param name="document">The file.</param>
    /// <param name="schema">The schema, or the file's root.</param>
    /// <param name="addresses">Its address, from each of <see cref="SchemaWay.Places"/>.</param>
    public SchemaHome At(SchemaDocument document, HeldSchema schema, EquatableArray<string> addresses)
    {
        if (ReferenceEquals(schema.Schema, document.Root))
            return Of(document, Way, SchemaDraft.Draft202012);
        var path = document.RootPath.Length == 0 || schema.Path.StartsWith('[') ? document.RootPath + schema.Path : document.RootPath + "." + schema.Path;
        return new SchemaHome(schema.Schema, path, addresses, schema.Draft, Way) { Inside = true };
    }

    private static SchemaHome Of(SchemaDocument document, SchemaWay way, SchemaDraft draft) => new(document.Root, document.RootPath, way.OfRoot(), draft, way);

    private static string FullPath(string file) => OpenApiDocuments.IsUrl(file) ? file : System.IO.Path.GetFullPath(file);

    /// <summary>
    /// The home of what is in <paramref name="schema"/>, itself included: the schema, where it gives itself an address, and else this.
    /// </summary>
    /// <param name="schema">The schema, below the file's root.</param>
    /// <param name="path">Its place.</param>
    /// <param name="draft">The draft it is read by, its own <c>$schema</c> counted.</param>
    /// <param name="known">Whether its place says it is a schema: otherwise it may be data.</param>
    public SchemaHome In(JsonObjectValue schema, string path, SchemaDraft draft, bool known)
    {
        // A schema found by its address is its own home already.
        if (ReferenceEquals(schema, Value) || SchemaAddresses.Keyword(schema, draft) is not { } keyword || (!known && keyword.Value is not JsonStringValue))
            return this;
        var home = new SchemaHome(schema, path, Addresses, draft, Way) { Inside = true };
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
        EquatableArray<string> addresses = [.. Addresses.Select(a => SchemaAddresses.Resolve(a, location)).OfType<string>()];
        return addresses.Count == Addresses.Count
            ? home with { Addresses = addresses }
            : home with { Doubt = $"a schema with \"{keyword.Name}\": \"{written}\", which is no URI" };
    }
}
