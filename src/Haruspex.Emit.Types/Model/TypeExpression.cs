using System.Globalization;
using Haruspex.Collections;

namespace Haruspex.Emit.Types.Model;

/// <summary>A TypeScript type, as records that compare by value: what the lowering builds and the printer writes.</summary>
internal abstract record TypeExpression
{
    private TypeExpression()
    {
    }

    /// <summary>A type TypeScript itself names: <c>string</c>, <c>null</c>, <c>unknown</c>.</summary>
    public sealed record Keyword(string Name) : TypeExpression;

    /// <summary>A type the module declares or imports.</summary>
    public sealed record Reference(string Name) : TypeExpression;

    /// <summary>The type an object the module declares has at one key, <c>Node["next"]</c>: that of a key that may be left out holds <c>undefined</c>.</summary>
    public sealed record Member(Reference Object, string Key) : TypeExpression;

    /// <summary>A global type, with its type arguments.</summary>
    public sealed record Global(GlobalType Type, EquatableArray<TypeExpression> Arguments) : TypeExpression;

    /// <summary>Any JSON value: a recursive type the module defines under a name nothing else in it takes.</summary>
    public sealed record JsonValue : TypeExpression;

    /// <summary>One string.</summary>
    public sealed record Text(string Value) : TypeExpression;

    /// <summary>One number, in the exact decimal text the IR gives.</summary>
    public sealed record Number(string Value) : TypeExpression;

    /// <summary><c>T[]</c>.</summary>
    public sealed record ArrayOf(TypeExpression Items) : TypeExpression;

    /// <summary><c>[A, B]</c>.</summary>
    public sealed record TupleOf(EquatableArray<TypeExpression> Items) : TypeExpression;

    /// <summary><c>A | B</c>, of two variants or more (<see cref="Lowering.Unions"/>).</summary>
    public sealed record Union(EquatableArray<TypeExpression> Variants) : TypeExpression;

    /// <summary>An object, its keys in order; an open one may have any other key too.</summary>
    public sealed record ObjectOf(EquatableArray<TypeProperty> Properties, bool Open = false) : TypeExpression;

    /// <summary>A type with a sentence for its reader, which the comment above the property or declaration gives.</summary>
    public sealed record Noted(TypeExpression Type, string Note) : TypeExpression;

    /// <summary>The type without the notes around it.</summary>
    public TypeExpression Bare => this is Noted noted ? noted.Type.Bare : this;

    /// <summary>The type with <paramref name="note"/>, or as it is when there is none.</summary>
    public TypeExpression With(string? note) => note is null ? this : new Noted(this, note);

    /// <summary>
    /// The notes of this type, each once, those of an object inside it left to that object's own properties. A note inside the type
    /// says where it holds: of each item or value of a container, or of one variant of a union, since a reader of
    /// <c>string | number</c> would otherwise take what is said of the string for true of both.
    /// </summary>
    public IReadOnlyList<string> Notes() => [.. (this switch
    {
        Noted noted => noted.Type.Notes().Prepend(noted.Note),
        ArrayOf array => array.Items.Notes().Select(n => "Each item: " + n),
        TupleOf tuple => tuple.Items.SelectMany((item, i) => item.Notes().Select(n => $"Item {(i + 1).ToString(CultureInfo.InvariantCulture)}: {n}")),
        Global global => global.Arguments.SelectMany(a => a.Notes()).Select(n => "Each value: " + n),
        Union union => OfVariants([.. union.Variants.Where(v => v is not Keyword { Name: "null" }).Select(v => v.Notes())]),
        Keyword or Reference or Member or JsonValue or Text or Number or ObjectOf => [],
    }).Distinct(StringComparer.Ordinal)];

    /// <summary>What begins a note that is true of one variant of a union, and not of every one.</summary>
    private const string OneForm = "In one of its forms: ";

    /// <summary>The notes of a union's variants other than null: as it is where every one has it, and otherwise as true of one.</summary>
    public static IEnumerable<string> OfVariants(IReadOnlyList<IReadOnlyList<string>> variants) =>
        variants.SelectMany(v => v).Distinct(StringComparer.Ordinal)
            .Select(n => n.StartsWith(OneForm, StringComparison.Ordinal) || variants.All(v => v.Contains(n, StringComparer.Ordinal)) ? n : OneForm + n);

    /// <summary>This type and every type inside it, a note's before those of the type it is about.</summary>
    /// <param name="intoObjects">Whether an object's properties are among them.</param>
    public IEnumerable<TypeExpression> Within(bool intoObjects = true) =>
        Parts(intoObjects).SelectMany(p => p.Within(intoObjects)).Prepend(this);

    /// <summary>The types directly inside this one.</summary>
    private IEnumerable<TypeExpression> Parts(bool intoObjects) => this switch
    {
        Keyword or Reference or JsonValue or Text or Number => [],
        Member member => [member.Object],
        Global global => global.Arguments,
        ArrayOf array => [array.Items],
        TupleOf tuple => tuple.Items,
        Union union => union.Variants,
        ObjectOf obj => intoObjects ? obj.Properties.Select(p => p.Type) : [],
        Noted noted => [noted.Type],
    };
}
