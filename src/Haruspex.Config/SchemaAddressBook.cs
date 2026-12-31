using Haruspex.Diagnostics;

namespace Haruspex.Config;

/// <summary>The addresses of the schemas in each file read, worked out once for each address the file itself may have.</summary>
internal sealed class SchemaAddressBook
{
    private readonly Dictionary<JsonValue, Dictionary<string, SchemaAddresses>> known = new(ReferenceEqualityComparer.Instance);

    /// <summary>The addresses in a file.</summary>
    /// <param name="root">The file's root.</param>
    /// <param name="place">The address the file has without one of its own (<see cref="SchemaWay.Places"/>).</param>
    public SchemaAddresses Of(JsonValue root, string place)
    {
        if (!known.TryGetValue(root, out var places))
            known[root] = places = new Dictionary<string, SchemaAddresses>(StringComparer.Ordinal);
        if (!places.TryGetValue(place, out var addresses))
            places[place] = addresses = new SchemaAddresses(root, place);
        return addresses;
    }

    /// <summary>
    /// The schema a reference names by its address, where a file read holds one with it; null where none does, so that it names a file
    /// (docs/decisions/0302-a-file-may-hold-the-schema-an-address-names.md).
    /// </summary>
    /// <param name="from">The home the reference is resolved from.</param>
    /// <param name="document">Its document.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="draft">The draft it is read by.</param>
    /// <param name="shown">A file's name, as a message says it.</param>
    public SchemaMatch? Find(SchemaHome from, SchemaDocument document, JsonStringValue reference, SchemaDraft draft, Func<string, string> shown)
    {
        var (location, fragment) = SchemaAddresses.Split(reference.Value);
        if (location.Length == 0 || from.Doubt is not null || SchemaDialects.IsOpenApi(draft))
            return null;
        var way = from.Way;
        var found = from.Inside ? null : Beside(document, location);
        if (way.Holds(reference, location, found ?? "", from.Addresses, this) is not { } holder)
            return null;
        if (!ReferenceEquals(holder, way))
            return Doubtful($", which is the address of a schema in {shown(holder.File)} too", "Refer to that schema by its file and a pointer, such as plan.json#/$defs/person, or give the file another name.");

        const string Pointer = "Refer to that schema by a pointer, such as #/$defs/person";
        var held = new List<HeldSchema>();
        var addresses = new List<string>();
        foreach (var (address, place) in from.Addresses.Zip(way.Places))
        {
            var here = Of(way.Root, place);
            var name = SchemaAddresses.Resolve(address, location);
            var named = name is null ? [] : here.Named(name);
            if (named.Count > 1)
                return Doubtful(", which is the address of two schemas in the same file", $"{Pointer}, or give each an address of its own.");
            if (name is null || named is not [var one] || !one.Sure || one.Ignored || !here.IsClean(from.Value) || (one.Written is { } written && !SchemaAddresses.Alike(written, location)) || (held.Count > 0 && !ReferenceEquals(held[0].Schema, one.Schema)))
                return Doubtful(", which is the address of a schema in the same file too", $"{Pointer}, or give the file another name.");
            held.Add(one);
            addresses.Add(name);
        }

        if (fragment.Length == 0 && SchemaAddresses.Refers(held[0].Schema, reference))
            return Doubtful(", which is the address of the schema it is in", "Give that schema an address of its own, or none.");
        if (!ReferenceEquals(held[0].Schema, way.Root) && (found == way.File || addresses.Contains(SchemaAddresses.Place(way.File))))
            return Doubtful(", which is the address of a schema in the same file, and of the file", $"{Pointer}, or give it an address of its own.");
        if (way.From?.Holds(reference, location, "", from.Addresses, this) is { } other)
            return Doubtful($", which is the address of a schema in {shown(other.File)} too", "Give each schema an address of its own.");

        // Draft 4 lets a tool use the schema held or fetch the one named (7.2.3), and a name without a scheme is a file beside this one.
        return draft == SchemaDraft.Draft4 && !Uri.TryCreate(location, UriKind.Absolute, out _)
            ? Doubtful(", which is the address of a schema in the same file too", $"{Pointer}, or give the file another name.")
            : new SchemaMatch(from.At(document, held[0], [.. addresses]), "", "");
    }

    /// <summary>The file a reference names by its place on disk; null where it names none there haruspex would read.</summary>
    /// <param name="document">The document it is in.</param>
    /// <param name="location">The reference, without its fragment.</param>
    public static string? Beside(SchemaDocument document, string location) =>
        !DeclaredSchema.IsRemote(location) && Uri.UnescapeDataString(location) is var name && !SharePath.Is(name) && SchemaFiles.MayName(name)
            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document.File) ?? "", name))
            : null;

    private static SchemaMatch Doubtful(string why, string remedy) => new(null, why, remedy);

    /// <summary>Whether two or more schemas of its file have the address of <paramref name="home"/>, from any address the file may have, so that where a pointer starts isn't sure.</summary>
    public bool Shares(SchemaHome home) => home.Way.Places.Zip(home.Addresses).Any(p => Of(home.Way.Root, p.First).Shared(p.Second));
}
