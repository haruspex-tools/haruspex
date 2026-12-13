using Haruspex.Emit.Types.Model;
using static Haruspex.Emit.Types.Model.TypeExpression;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>
/// A union in the fewest words that say the same type: a union inside it opened, each variant once, a literal left out beside
/// its own kind (<c>string | "a"</c> is <c>string</c>), and <c>unknown</c> alone where it is one of them. TypeScript reduces a union so
/// itself; this is so that the module reads as what the compiler sees.
/// </summary>
internal static class Unions
{
    /// <summary>
    /// The union of <paramref name="variants"/>. The notes around a variant are kept around the whole, since a variant may be left out
    /// as part of another: as they are where every variant but null has them, and otherwise as true of one of its forms.
    /// </summary>
    public static TypeExpression Of(params IEnumerable<TypeExpression> variants)
    {
        var all = variants.SelectMany(Flat).ToList();
        var bare = all.Select(v => v.Bare).ToList();
        List<TypeExpression> kept = bare.Contains(Unknown)
            ? [Unknown]
            : [.. bare.Distinct().Where(v => !(v is Text && bare.Contains(String)) && !(v is Number && bare.Contains(Numeric)))];
        var union = kept.Count == 1 ? kept[0] : new Union([.. kept]);
        return Around(OfVariants([.. all.Where(v => v.Bare != Null).Select(Around)]), union);
    }

    /// <summary>The notes around a type, the outermost first.</summary>
    private static IReadOnlyList<string> Around(TypeExpression type) => type is Noted noted ? [noted.Note, .. Around(noted.Type)] : [];

    /// <summary><paramref name="type"/> with <paramref name="notes"/> around it, the first outermost.</summary>
    private static TypeExpression Around(IEnumerable<string> notes, TypeExpression type) => notes.Reverse().Aggregate(type, (t, note) => new Noted(t, note));

    /// <summary><c>string</c>.</summary>
    public static Keyword String { get; } = new("string");

    /// <summary><c>number</c>.</summary>
    public static Keyword Numeric { get; } = new("number");

    /// <summary><c>unknown</c>, which null and every other type is part of.</summary>
    public static Keyword Unknown { get; } = new("unknown");

    private static Keyword Null { get; } = new("null");

    /// <summary><paramref name="type"/>, or null as well when <paramref name="nullable"/>.</summary>
    public static TypeExpression Nullable(TypeExpression type, bool nullable) => nullable ? Around(Around(type), Of(type.Bare, Null)) : type;

    /// <summary>A union inside another as its variants, each with the notes around the union, which are true of each.</summary>
    private static IEnumerable<TypeExpression> Flat(TypeExpression type) =>
        type.Bare is Union union ? union.Variants.SelectMany(v => Flat(Around(Around(type), v))) : [type];
}
