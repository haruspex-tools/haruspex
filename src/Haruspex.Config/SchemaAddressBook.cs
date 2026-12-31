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

    /// <summary>Whether two or more schemas of its file have the address of <paramref name="home"/>, from any address the file may have, so that where a pointer starts isn't sure.</summary>
    public bool Shares(SchemaHome home) => home.Way.Places.Zip(home.Addresses).Any(p => Of(home.Way.Root, p.First).Shared(p.Second));
}
