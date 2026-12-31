using Haruspex.Collections;

namespace Haruspex.Config;

/// <summary>
/// How a file of schemas was reached: from the one a declaration names, by a reference in each file to the next. A file without an address of its own has the
/// one it was reached by, which may not be its place on disk (RFC 3986, 5.1.3), and an address a schema in an earlier file has may be what a reference
/// in a later one names (docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md).
/// </summary>
/// <param name="File">The file: a full path or a URL.</param>
/// <param name="Root">Its root.</param>
/// <param name="Places">Each address the file may have without one of its own: first its place on disk or its URL, then those it was reached by, where they differ.</param>
/// <param name="From">The way to the file that refers to it; null for the first.</param>
internal sealed record SchemaWay(string File, JsonValue Root, EquatableArray<string> Places, SchemaWay? From)
{
    /// <summary>The way to a file a declaration names.</summary>
    public static SchemaWay To(string file, JsonValue root) => new(file, root, Of(file, root, []), null);

    /// <summary>The way on to a file that a reference names from this one.</summary>
    /// <param name="file">The file.</param>
    /// <param name="root">Its root.</param>
    /// <param name="location">The reference, without its fragment.</param>
    /// <param name="addresses">What it is resolved against: the address, from each of <see cref="Places"/>, of the schema it is under.</param>
    public SchemaWay On(string file, JsonValue root, string location, IEnumerable<string> addresses) =>
        new(file, root, Of(file, root, addresses.Select(a => SchemaAddresses.Resolve(a, location))), this);

    /// <summary>The file's root's own address from each of <see cref="Places"/>.</summary>
    public EquatableArray<string> OfRoot() => [.. Places.Select(p => SchemaAddresses.OfRoot(Root, p))];

    /// <summary>
    /// The files and the addresses this way gives them, as text: two ways with the same text give every reference the same meaning. The files' order isn't
    /// in it, so that there are only so many of them.
    /// </summary>
    public string Key() => string.Join('\n', Files().Select(w => w.File + '\t' + string.Join('\t', w.Places)).Skip(1).Distinct().Order(StringComparer.Ordinal).Prepend(File + '\t' + string.Join('\t', Places)));

    /// <summary>
    /// The file, this one or an earlier one, that holds a schema a reference may mean by its address, null where none does. The root of the file the
    /// reference finds on disk doesn't count, since the reference means it either way.
    /// </summary>
    /// <param name="reference">The reference, whose own schema doesn't count where its draft ignores the address beside it.</param>
    /// <param name="location">The reference, without its fragment.</param>
    /// <param name="found">The file haruspex finds by it.</param>
    /// <param name="addresses">What it is resolved against, as for <see cref="On"/>.</param>
    /// <param name="book">The addresses of the files' schemas.</param>
    public SchemaWay? Holds(JsonValue reference, string location, string found, IEnumerable<string> addresses, SchemaAddressBook book)
    {
        var named = addresses.Select(a => SchemaAddresses.Resolve(a, location)).OfType<string>().Distinct().ToList();
        return Files().FirstOrDefault(w => w.Places.Any(p => named.Any(n => book.Of(w.Root, p).Has(n, reference, orRoot: w.File != found))));
    }

    /// <summary>This file and those before it, the last first.</summary>
    private IEnumerable<SchemaWay> Files()
    {
        for (var way = this; way is not null; way = way.From)
            yield return way;
    }

    /// <summary>
    /// The addresses a file may have, each once. Up to draft 7 one the root writes beside a <c>$ref</c> is ignored, and tools that bundle files write it there
    /// all the same, so it is one the file may have.
    /// </summary>
    private static EquatableArray<string> Of(string file, JsonValue root, IEnumerable<string?> reached)
    {
        List<string> places = [SchemaAddresses.Place(file), .. reached.OfType<string>()];
        if (SchemaAddresses.Ignored(root) is { } ignored)
            places = [.. places, .. places.Select(p => SchemaAddresses.Resolve(p, ignored)).OfType<string>()];
        return [.. places.Distinct()];
    }
}
