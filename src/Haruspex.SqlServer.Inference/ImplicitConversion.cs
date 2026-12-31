using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A conversion SQL Server makes for itself, and refuses the module for: one it makes only when asked to (257), or not at all (206), by its
/// chart (<see cref="ConversionChart"/>; every pair observed: <c>RefusedConversionObservationTests</c>).
/// </summary>
/// <param name="From">The value's type.</param>
/// <param name="To">The type it is converted to.</param>
/// <param name="Error">The error: 257 or 206, or 42204 for a vector of another length.</param>
internal sealed record ImplicitConversion(OperandType From, OperandType To, int Error)
{
    /// <summary>The error of a vector beside one of another length.</summary>
    public const int Dimensions = 42204;

    /// <summary>The conversion of <paramref name="value"/> to <paramref name="target"/> where the server refuses it; null where it doesn't, or either type isn't known.</summary>
    /// <param name="value">The value's type; a NULL literal converts to any.</param>
    /// <param name="target">What takes it.</param>
    public static ImplicitConversion? Refused(OperandType? value, OperandType? target) =>
        value is not { Type: { } from } || target is not { Type.Type: var to } ? null : KindOf(from, to) switch
        {
            ConversionKind.Explicit => new ImplicitConversion(value, target, 257),
            ConversionKind.Refused => new ImplicitConversion(value, target, 206),
            _ => null,
        };

    /// <summary>
    /// How a value of <paramref name="from"/> converts to <paramref name="to"/>: as the chart says, but that <c>sql_variant</c> holds no
    /// <c>max</c> value, which the chart, being of types without lengths, doesn't say (observed: <c>CastGridTests</c>).
    /// </summary>
    /// <param name="from">The value's type.</param>
    /// <param name="to">The type it is converted to.</param>
    public static ConversionKind KindOf(ScalarType from, BuiltInType to)
    {
        ArgumentNullException.ThrowIfNull(from);
        return from.IsMax && to == BuiltInType.SqlVariant ? ConversionKind.Refused : ConversionChart.Of(from.Type, to);
    }

    /// <summary>
    /// The first of <paramref name="values"/> that the server can't convert to the type they take together, the one that ranks highest
    /// (<see cref="BuiltInType.Precedence"/>); NULL literals don't count. Null where every one converts, or one's type isn't known, or a vector is
    /// beside a string (<see cref="VectorBesideString"/>).
    /// </summary>
    /// <param name="values">The values' types, in the order written.</param>
    public static ImplicitConversion? Refused(IReadOnlyList<OperandType?> values) => Refused(values, Highest);

    /// <summary>
    /// The first of <paramref name="values"/> that a set operation can't convert to the type its column takes (<see cref="HighestInSetOperation"/>), as <see cref="Refused(IReadOnlyList{OperandType?})"/>.
    /// </summary>
    /// <param name="values">The types of a column's values, in the order written.</param>
    /// <param name="ofLengths">Whether a vector beside one of another length counts (42204).</param>
    public static ImplicitConversion? RefusedInSetOperation(IReadOnlyList<OperandType?> values, bool ofLengths = true) => Refused(values, HighestInSetOperation, ofLengths);

    private static ImplicitConversion? Refused(IReadOnlyList<OperandType?> values, Func<IEnumerable<OperandType>, OperandType> highestOf, bool ofLengths = false)
    {
        var known = values.OfType<OperandType>().Where(v => v.Type is not null).ToList();
        if (known.Count == 0 || values.Any(v => v is null) || VectorBesideString(values))
            return null;
        var highest = highestOf(known);
        return known.Select(v => Refused(v, highest) ?? (ofLengths && DiffersInLength(v, highest) ? new ImplicitConversion(v, highest, Dimensions) : null)).FirstOrDefault(r => r is not null);
    }

    /// <summary>
    /// Whether, of values taken together by a set operation, <c>VALUES</c>, <c>CASE</c>, <c>COALESCE</c>, <c>IIF</c> or <c>CHOOSE</c>, a vector is among <paramref name="types"/>, and a string or what may be one. The string is what the two take together, though it ranks below the vector,
    /// and of a length haruspex has no rule for, so nothing is said of what they give (observed:
    /// <c>RefusedConversionObservationTests.What_two_values_become_together_is_refused_a_column_only_where_the_server_refuses_it</c>).
    /// </summary>
    /// <param name="types">Types; null is one not known.</param>
    public static bool VectorBesideString(IReadOnlyList<OperandType?> types) =>
        types.Any(t => t?.Type?.Type == BuiltInType.Vector) && types.Any(t => t is null or { Type.IsString: true });

    /// <summary>
    /// The first of the highest rank. A type of no published rank (<c>json</c>, <c>vector</c>, and those of the CLR) is above every type that has one (observed:
    /// <c>RefusedConversionObservationTests</c>), and json above a vector.
    /// </summary>
    /// <param name="types">Types, at least one, none of them a NULL literal's.</param>
    public static OperandType Highest(IEnumerable<OperandType> types) => types.OrderBy(t => t.Type?.Type.Precedence ?? 0).ThenBy(t => t.Type?.Type == BuiltInType.Vector).First();

    /// <summary>Whether both are vectors, of two lengths that are known.</summary>
    private static bool DiffersInLength(OperandType one, OperandType other) =>
        one is { Declared: true, Type: { } a } && other is { Declared: true, Type: { } b } && a.Type == BuiltInType.Vector && b.Type == BuiltInType.Vector && a.Precision != b.Precision;

    /// <summary>
    /// The first of the highest rank in a column of a set operation: <c>json</c>, <c>xml</c>, the types of the CLR, then by the published list, with <c>varbinary(max)</c> above <c>varbinary(n)</c> and a
    /// vector beside the second (observed: <c>SetOperationOrderObservationTests</c>). The list has <c>sql_variant</c> above <c>xml</c>, which the server doesn't. Of vectors it is the longest.
    /// </summary>
    /// <param name="types">Types, at least one, none of them a NULL literal's.</param>
    public static OperandType HighestInSetOperation(IEnumerable<OperandType> types)
    {
        var ranked = types.OrderBy(t => t.Type is { } type ? RankInSetOperation(type) : 0).ToList();
        return ranked[0].Type?.Type == BuiltInType.Vector ? ranked.Where(t => t.Type?.Type == BuiltInType.Vector).MaxBy(t => t.Type?.Precision) ?? ranked[0] : ranked[0];
    }

    private static int RankInSetOperation(ScalarType type) =>
        type.Type == BuiltInType.Json ? -3
        : type.Type == BuiltInType.Xml ? -2
        : type.Type == BuiltInType.Vector ? 2 * (BuiltInType.VarBinary.Precedence ?? 0)
        : type.Type.Precedence is not { } published ? -1
        : (2 * published) - (type.IsMax && type.Type == BuiltInType.VarBinary ? 1 : 0);
}
