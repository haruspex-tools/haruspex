using System.Globalization;
using Haruspex.Collections;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because a set operation can't combine its queries' columns, or can't compare them, by the error it gives first (docs/decisions/0288; every pair of types and
/// their chains observed: <c>SetOperationOrderObservationTests</c>). The type a column takes decides it: that of the highest rank among its values.
/// </summary>
/// <param name="types">The types of expressions.</param>
/// <param name="collations">The collations of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class SetOperationRefusals(OperandTypes types, OperandCollations collations, Binder binder, int? level)
{
    /// <summary>
    /// The error of the types an <c>INTERSECT</c> or an <c>EXCEPT</c> inside another can't compare, given before anything of the one around it is looked at. An <c>xml</c> and a <c>json</c> have none:
    /// the one around it is refused for them (5335), unless it can't combine them.
    /// </summary>
    private static readonly Dictionary<BuiltInType, int> Inside = new()
    {
        [BuiltInType.Text] = 402,
        [BuiltInType.NText] = 402,
        [BuiltInType.Image] = 402,
        [BuiltInType.Geography] = 403,
        [BuiltInType.Geometry] = 403,
        [BuiltInType.Vector] = 8117,
    };

    // What is worked out of each operation is kept, since every one around it asks again: a long list of EXCEPTs is one inside another (SetOperationGrowthTests).
    private readonly Dictionary<BoundSetOperation, List<Column>?> listed = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundSetOperation, BoundSetOperation?> unsettled = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundSetOperation, Dictionary<int, OperandType?>> within = new(ReferenceEqualityComparer.Instance);

    /// <summary>Adds what a chain of set operations is refused for, once its queries are bound.</summary>
    /// <param name="set">The outermost operation of the chain (<see cref="QueryChain"/>).</param>
    /// <param name="isInside">Whether it is an <c>INTERSECT</c> or an <c>EXCEPT</c> that is a query of another.</param>
    /// <param name="found">What is found so far.</param>
    public void Operation(BoundSetOperation set, bool isInside, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(found);
        if (!ModuleRefusal.ObservedAt(level) || Columns(set) is not { } columns)
            return;
        var (operation, offset) = (set.Operation, ClauseRefusals.Combined(set));
        var name = operation.BinaryQueryExpressionType.ToString().ToUpperInvariant() + (operation.All ? " ALL" : "");
        var isKnown = columns.TrueForAll(c => c is { HasUnknown: false, IsUnsettled: false });
        var refusal = operation.All ? NotConverted(columns, name, isKnown)
            : operation.BinaryQueryExpressionType == BinaryQueryExpressionType.Union ? NotCompared(columns, name, isKnown, isUnion: true) ?? NotConverted(columns, name, isKnown)
            : NotConverted(columns, name, isKnown) ?? (isInside && !columns.Exists(c => c.HasUnknown) ? NotComparedInside(columns, name, isKnown) : NotCompared(columns, name, isKnown, isUnion: false));
        if (refusal is not var (why, isFirst))
            return;

        // Vectors of two lengths are refused in a UNION ALL too, which goes unsaid. A conversion after them is said with a doubt.
        var isUnsaid = operation.All && why.Error == ImplicitConversion.Dimensions;
        if (!isFirst || isUnsaid)
            found.Add(PlacedRefusal.MayBe(operation, offset));
        if ((isUnsaid ? NotConverted(columns, name, isKnown, ofLengths: false)?.Why : why) is var (_, said))
            found.Add(new PlacedRefusal(operation, offset, said));
    }

    /// <summary>
    /// The first operation in <paramref name="query"/> that may be refused for a column whose type isn't known or isn't settled, or null. Nothing is said of that by itself, and the server gives it before
    /// anything of the query after it, and of the operation around the two (observed: <c>SetOperationOrderObservationTests</c>).
    /// </summary>
    /// <param name="outer">The operation it is a query of. One that is combined with it at once isn't refused by itself.</param>
    /// <param name="query">One of its two queries.</param>
    public BoundSetOperation? MayBeRefused(BoundSetOperation outer, BoundQuery query)
    {
        ArgumentNullException.ThrowIfNull(outer);
        if (QueryChain.OperationIn(query) is not { } inner)
            return null;
        if (!unsettled.TryGetValue(inner, out var inside))
            unsettled[inner] = inside = MayBeRefused(inner, inner.First) ?? MayBeRefused(inner, inner.Second);
        return inside ?? (QueryChain.Continues(outer, query) is null && (Columns(inner) is not { } columns || columns.Exists(c => c.HasUnknown || c.IsUnsettled)) ? inner : null);
    }

    /// <summary>
    /// Whether what a column before the one whose collations conflict is refused for comes before that conflict, or null where it may. A <c>UNION ALL</c> finds the conflict as it converts its first
    /// query's column, so only a value of that query before it comes first. A <c>UNION</c> compares column by column, and the others find a conflict before anything here.
    /// </summary>
    /// <param name="set">The outermost operation of the chain.</param>
    /// <param name="column">The number of the column whose collations conflict, from 1.</param>
    public bool? ComesBefore(BoundSetOperation set, int column)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.Operation is { All: false, BinaryQueryExpressionType: not BinaryQueryExpressionType.Union })
            return false;
        if (Columns(set)?.Take(column - 1).ToList() is not { } before)
            return null;
        if (set.Operation.All && before.Exists(c => c is { Refused: not null, RefusedIn: 0 }))
            return true;
        return before.Exists(c => c.HasUnknown || c.IsUnsettled) ? null : false;
    }

    /// <summary>The columns of a chain's queries, or null where none can be listed or they differ in number (205). A query whose columns can't be listed has none whose type is known.</summary>
    private List<Column>? Columns(BoundSetOperation set)
    {
        if (!listed.TryGetValue(set, out var known))
            listed[set] = known = Listed(set);
        return known;
    }

    private List<Column>? Listed(BoundSetOperation set)
    {
        var queries = QueryChain.Of(set);
        var given = queries.Select(q => types.Given(q, binder)).ToList();
        var met = collations.Met(set, binder);
        return given.OfType<IReadOnlyList<OperandType?>>().Select(g => g.Count).Distinct().ToList() is [var width]
            ? [.. Enumerable.Range(0, width).Select(i => new Column(i + 1, [.. given.Select(g => g?[i])])
            {
                MayConflict = MayConflict([.. given.Select(g => g?[i])], met?.ElementAtOrDefault(i)),
                Within = queries.Where((_, q) => given[q]?[i] is null).Select(q => Within(q, i)).FirstOrDefault(t => t is not null),
            })]
            : null;
    }

    /// <summary>
    /// The first type that can't be compared among the values of a column of the operation <paramref name="query"/> is, where another of them isn't known, so that what the column takes isn't either. The
    /// server refuses the module all the same, but for a vector, which may be beside a string.
    /// </summary>
    /// <param name="query">A query whose column's type isn't known.</param>
    /// <param name="column">The number of the column, from 0.</param>
    private OperandType? Within(BoundQuery query, int column)
    {
        if (QueryChain.OperationIn(query) is not { } inner)
            return null;
        if (!within.TryGetValue(inner, out var columns))
            within[inner] = columns = [];
        if (!columns.TryGetValue(column, out var known))
            columns[column] = known = QueryChain.Of(inner).Select(q => types.Given(q, binder)?.ElementAtOrDefault(column) is { } type ? Stands(type) : Within(q, column)).FirstOrDefault(t => t is not null);
        return known;

        static OperandType? Stands(OperandType type) => ComparedRefusals.IsIncomparable(type) && type.Type?.Type != BuiltInType.Vector ? type : null;
    }

    /// <summary>Whether two of a column's strings may have collations that conflict, or one may have none.</summary>
    /// <param name="values">The types of its values.</param>
    /// <param name="met">Their collations, or null where they aren't known.</param>
    private static bool MayConflict(IReadOnlyList<OperandType?> values, IReadOnlyList<StringCollation?>? met)
    {
        var strings = Enumerable.Range(0, values.Count).Where(i => HasCollation(values[i])).Select(i => met?[i]).ToList();
        return strings.Count > 1 && (strings.Exists(s => s is null or { Strength: CollationStrength.NoString or CollationStrength.None }) || CollationMeeting.Of(strings) is not { Conflict: null, Result: not null });
    }

    private static bool IsString(OperandType? value) => value?.Type?.IsString == true;

    private static bool HasCollation(OperandType? value) => IsString(value) || value?.Type?.Type == BuiltInType.Text || value?.Type?.Type == BuiltInType.NText;

    /// <summary>Whether a column whose values are of <paramref name="values"/> takes a type that can't be compared, or may.</summary>
    /// <param name="values">Their types; null is one not known.</param>
    public static bool MayTakeIncomparable(IReadOnlyList<OperandType?> values) =>
        values.Any(v => v is null) ? values.Any(ComparedRefusals.IsIncomparable) : new Column(1, [.. values]).Incomparable is not null;

    /// <summary>The first value that doesn't convert to the type its column takes: the server goes through the queries in turn, and through each one's columns.</summary>
    /// <param name="columns">The columns.</param>
    /// <param name="name">What the operation is called.</param>
    /// <param name="isKnown">Whether every type is known.</param>
    /// <param name="ofLengths">Whether a vector of another length counts.</param>
    private static ((int Error, ModuleRefusal Refusal) Why, bool IsFirst)? NotConverted(List<Column> columns, string name, bool isKnown, bool ofLengths = true) =>
        columns.Select(c => (Column: c, Refused: ofLengths ? c.Refused : c.RefusedForItsType)).Where(c => c.Refused is not null).OrderBy(c => c.Column.IndexOf(c.Refused)).FirstOrDefault() is { Refused: { } refused, Column: var column }
            ? ((refused.Error, ConversionRefusals.Why($"column {column.Number} of its {name}", refused, "convert its values to one type")), isKnown) : null;

    /// <summary>
    /// The first column of a type that can't be compared, of an operation that isn't inside another. A <c>UNION</c> looks at that, and at collations, column by column before any conversion, so what a later
    /// column is matters only to the others.
    /// </summary>
    private static ((int Error, ModuleRefusal Refusal) Why, bool IsFirst)? NotCompared(List<Column> columns, string name, bool isKnown, bool isUnion) =>
        (columns.Find(c => c is { HasUnknown: false, IsUnsettled: false, Incomparable: not null }) ?? columns.Find(c => c.Incomparable is not null)) is { Incomparable: { } type } column
            ? ((5335, ComparedRefusals.Why(name, type, column.Number, "5335")), isKnown || (isUnion && columns.Take(column.Number).All(c => c is { HasUnknown: false, IsUnsettled: false }))) : null;

    /// <summary>The first column of a type an operation inside another is refused for itself. One of <c>xml</c> or <c>json</c> before it is passed over, and is left to the operation around it.</summary>
    private static ((int Error, ModuleRefusal Refusal) Why, bool IsFirst)? NotComparedInside(List<Column> columns, string name, bool isKnown) =>
        columns.Find(c => c.Incomparable?.Type is { } type && Inside.ContainsKey(type.Type)) is { Incomparable: { Type.Type: var of } type } column
            ? ((Inside[of], ComparedRefusals.Why(name, type, column.Number, Inside[of].ToString(CultureInfo.InvariantCulture))), isKnown) : null;

    /// <summary>One column of the queries of a chain.</summary>
    /// <param name="Number">Its number, from 1.</param>
    /// <param name="Values">The types of its values; null is one not known.</param>
    private sealed record Column(int Number, EquatableArray<OperandType?> Values)
    {
        /// <summary>Whether two of its strings may have collations that conflict.</summary>
        public bool MayConflict { get; init; }

        /// <summary>The first type that can't be compared inside an operation that is one of its queries and gives a type not known, or null.</summary>
        public OperandType? Within { get; init; }

        /// <summary>Whether a value's type isn't known.</summary>
        public bool HasUnknown { get; } = Values.Any(v => v is null);

        /// <summary>The first conversion to the type it takes that the server refuses, or null.</summary>
        public ImplicitConversion? Refused { get; } = ImplicitConversion.RefusedInSetOperation(Values);

        /// <summary>The first of those conversions that isn't of a vector to another length, or null.</summary>
        public ImplicitConversion? RefusedForItsType { get; } = ImplicitConversion.RefusedInSetOperation(Values, ofLengths: false);

        /// <summary>Which query has the value <see cref="Refused"/> is of, from 0.</summary>
        public int RefusedIn => IndexOf(Refused);

        /// <summary>Which query has the value a conversion is of, from 0.</summary>
        /// <param name="refused">The conversion.</param>
        public int IndexOf(ImplicitConversion? refused) => Values.TakeWhile(v => v != refused?.From).Count();

        /// <summary>
        /// The type it takes where that can't be compared, or null. Beside a value of a type not known it is the first of the known ones that can't be, since it is refused whatever the other is; but a
        /// vector may be beside a string then, which is what the two become.
        /// </summary>
        public OperandType? Incomparable =>
            Values.Any(v => v is null) ? (ImplicitConversion.VectorBesideString(Values) ? null : Values.FirstOrDefault(ComparedRefusals.IsIncomparable)) ?? Within
            : ImplicitConversion.VectorBesideString(Values) || Values.All(v => v?.Type is null) ? null
            : ImplicitConversion.HighestInSetOperation(Values.OfType<OperandType>().Where(v => v.Type is not null)) is var type && ComparedRefusals.IsIncomparable(type) ? type : null;

        /// <summary>
        /// Whether the server may give another error for it than the rules here say, or one where they say none (observed: <c>SetOperationOrderObservationTests</c>). A vector is beside a binary, where the
        /// type it takes depends on their lengths and on the kind of module, or beside a string and something that ranks above both, or its length isn't known. Or two strings whose collations may conflict
        /// are beside another type (<see cref="CollationRefusals"/> compares only strings).
        /// </summary>
        public bool IsUnsettled =>
            (Values.Any(IsVector) && (Values.Any(v => v?.Type is { IsBinary: true, IsMax: false }) || Values.Any(v => IsVector(v) && v is { Declared: false }) || (Values.Any(IsString) && Values.Any(v => v is { Type: not null } && !IsVector(v) && !IsString(v)))))
            || (MayConflict && Values.Any(v => v is { Type: not null } && !HasCollation(v)));

        private static bool IsVector(OperandType? value) => value?.Type?.Type == BuiltInType.Vector;
    }
}
