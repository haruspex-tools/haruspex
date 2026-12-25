using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.Ir;

/// <summary>
/// Where each field of a document is, as a person names it on the command line: the object, then a path into its results in
/// the config file's syntax (<c>orders[].lines[].qty</c>), a result set by its name (<c>summary.total</c>) or, when the sets are
/// unnamed and there are several, by its place, counting from one (<c>#2.total</c>). What <c>haruspex explain</c> reads and what
/// generated comments tell the reader to run, so that the two name a field the same way
/// (<c>docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md</c>).
/// </summary>
/// <remarks>
/// A field is named from its type's identity (<see cref="IrTypeIdentity"/>), the path the inference found it at, with the result
/// set made a name or a place and its rows left out: <c>results[0][].qty</c> is <c>qty</c> when the object has one set.
/// A type with no identity, or one a function owns, which several objects may reach, is named by its type's name instead.
/// </remarks>
public static partial class IrFieldPlaces
{
    /// <summary>
    /// The object and path a field of <paramref name="typeName"/> is named by, as <c>explain</c> takes them; the type's name and
    /// the field's key when its type belongs to no one object.
    /// </summary>
    public static (string Target, string Path) Of(IrDocument document, string typeName, IrField field)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(field);
        var type = document.Types[typeName];
        if (type.Identity is { Owner: IrTypeOwner.Procedure or IrTypeOwner.Query } identity
            && document.Objects.FirstOrDefault(o => o.Id == identity.Object) is { } owner
            && Display(owner, identity.Path) is { } path)
        {
            return (owner.Id, Join(path, IrPath.Key(field, PositionOf(type, field))));
        }

        return (typeName, IrPath.Render([IrPath.Field(field, PositionOf(type, field))]));
    }

    /// <summary>The <c>haruspex explain</c> command that explains a field of <paramref name="typeName"/>.</summary>
    public static string Command(IrDocument document, string typeName, IrField field)
    {
        var (target, path) = Of(document, typeName, field);
        return $"haruspex explain {ShellWord(target)} {ShellWord(path)}";
    }

    /// <summary>
    /// The <c>haruspex explain</c> command for the field at <paramref name="irPath"/> (<c>results[0][].note</c>) of the object
    /// <paramref name="objectId"/> in <paramref name="document"/>, or null when no field of it is there: a change's place, as
    /// <c>haruspex check</c> reports it.
    /// </summary>
    public static string? Command(IrDocument document, string objectId, string irPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Objects.FirstOrDefault(o => o.Id == objectId) is not { } obj || Display(obj, irPath) is not { } path
            || Find(document, obj, path) is not { } place)
        {
            return null;
        }

        return $"haruspex explain {ShellWord(obj.Id)} {ShellWord(place.Path)}";
    }

    /// <summary>The <c>haruspex explain</c> command that explains an object's results.</summary>
    public static string Command(IrObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return $"haruspex explain {ShellWord(obj.Id)}";
    }

    /// <summary>
    /// Every field of every type that belongs to <paramref name="obj"/>, with the path it is named by, in the order the document's
    /// types are written.
    /// </summary>
    public static IReadOnlyList<IrFieldPlace> Fields(IrDocument document, IrObject obj)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(obj);
        var places = new List<IrFieldPlace>();
        foreach (var (name, type) in IrDocumentOrder.Types(document))
        {
            if (type.Identity is not { } identity || identity.Object != obj.Id || Display(obj, identity.Path) is not { } path)
                continue;
            places.AddRange(type.Fields.Select((f, i) => new IrFieldPlace(name, f, Join(path, IrPath.Key(f, i)))));
        }

        return places;
    }

    /// <summary>
    /// The field <paramref name="path"/> names in <paramref name="obj"/>'s results, or null. <c>[]</c> may be written or left
    /// out, since each names the same field: <c>lines.qty</c> is <c>lines[].qty</c>.
    /// </summary>
    public static IrFieldPlace? Find(IrDocument document, IrObject obj, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var wanted = Loose(path);
        return Fields(document, obj).Where(p => Loose(p.Path) == wanted).Select(p => (IrFieldPlace?)p).FirstOrDefault();
    }

    /// <summary>
    /// The columns without a name of the row <paramref name="path"/> names by the key a reader by name finds them under, <c>[""]</c>
    /// (<see cref="IrKeyedRow"/>): <c>[""]</c> for the one result's row, <c>#2[""]</c> for another's. Empty when it names no such key.
    /// </summary>
    public static IReadOnlyList<IrFieldPlace> Unnamed(IrDocument document, IrObject obj, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var key = IrPath.Key(IrKeyedRow.Key);
        if (!path.EndsWith(key, StringComparison.Ordinal))
            return [];
        var row = Loose(path[..^key.Length]);
        return [.. Fields(document, obj).Where(p => p.Field.Unnamed && Loose(p.Path[..p.Path.LastIndexOf("[#", StringComparison.Ordinal)]) == row)];
    }

    /// <summary>
    /// The path a person names a place by, from the IR's (<c>results[1][].total</c>): the set by its name or place, and its rows
    /// left out, a rowset's or a JSON array's. Null for a path that is not inside the object's results.
    /// </summary>
    private static string? Display(IrObject obj, string irPath)
    {
        if (!IrPath.TryParse(irPath, out var segments, out _) || segments is not [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..]
            || obj.Results is not { } results || index >= results.Count)
        {
            return null;
        }

        var set = results.Count == 1 ? "" : results[index].Name ?? ("#" + (index + 1).ToString(CultureInfo.InvariantCulture));
        var rest = segments.Skip(2).ToList();
        if (results[index].Type is IrArray && rest is [IrPathItems, ..])
            rest.RemoveAt(0);
        return Join(set, IrPath.Render(rest));
    }

    /// <summary>
    /// Where <paramref name="field"/> is among its type's fields, from zero: that very field where it is one of them, since two
    /// columns without a name may be equal, and else the first equal to it.
    /// </summary>
    internal static int PositionOf(IrObjectType type, IrField field)
    {
        for (var i = 0; i < type.Fields.Count; i++)
        {
            if (ReferenceEquals(type.Fields[i], field))
                return i;
        }

        return type.Fields.ToList().IndexOf(field);
    }

    /// <summary>Two parts of a path, with a dot between where the second starts with a bare key.</summary>
    private static string Join(string first, string second) =>
        first.Length == 0 ? second.TrimStart('.')
        : second.Length == 0 ? first
        : second[0] is '.' or '[' or '<' or '{' ? first + second
        : first + "." + second;

    /// <summary>A path without its <c>[]</c>, which a person may leave out.</summary>
    private static string Loose(string path) => path.Replace("[]", "", StringComparison.Ordinal).TrimStart('.');

    /// <summary>
    /// A word as a shell takes it, so that a command written in a comment or a message runs as written: as it is when it holds
    /// nothing a shell reads, and otherwise in single quotes. A <c>*/</c> inside is split as <c>*'"/"'</c>, the same word to a shell,
    /// so that the command never ends the comment it is written in, nor needs the escape a comment would give it. An <c>@</c> that a
    /// documentation comment would read as a tag's, at the start or after a space, is quoted apart from the space in the same way.
    /// </summary>
    public static string ShellWord(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return word.Length > 0 && word[0] != '@' && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '/' or '-' or '@')
            ? word
            : "'" + Tag.Replace(word.Replace("'", "'\\''", StringComparison.Ordinal).Replace("*/", "*'\"/\"'", StringComparison.Ordinal), "'\"@\"'") + "'";
    }

    /// <summary>An <c>@</c> after what TypeScript counts as a space. One that starts a word is after the quote.</summary>
    [GeneratedRegex(@"(?<=[\s\p{Cf}])@", RegexOptions.CultureInvariant)]
    private static partial Regex Tag { get; }
}
