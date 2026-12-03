using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>One result set.</summary>
/// <param name="Encoding">How the result is delivered: as rows, or as JSON text to be parsed.</param>
/// <param name="Type">The shape of the result: for a rowset, an array of row objects.</param>
/// <param name="AbsentBecause">
/// Why the result can arrive with no value at all (<see cref="IrNullRule.NoRows"/>): a top-level <c>FOR JSON</c> query that matches
/// no rows returns no row, not an empty array or object, though its result set arrives. Readers follow one convention, stated in
/// README.md: an absent JSON result reads as <c>null</c>, whatever its type. Why it may be missing altogether is
/// <see cref="MissingBecause"/>.
/// </param>
public sealed record IrResult(IrEncoding Encoding, IrType Type, EquatableArray<IrNullReason> AbsentBecause)
{
    /// <summary>The reasons given, each of the rule <see cref="IrNullRule.NoRows"/>, which the schema requires: any other throws.</summary>
    public EquatableArray<IrNullReason> AbsentBecause { get; init => field = Absence(value); } = Absence(AbsentBecause);

    /// <summary>Whether the result can arrive with no value at all, which <see cref="AbsentBecause"/> explains.</summary>
    public bool MayBeAbsent => AbsentBecause.Count > 0;

    /// <summary>
    /// Why the result set may be missing from what arrives, not there at all, so that the sets after it arrive in its place: its
    /// statement may not run (<see cref="IrNullRule.NotRun"/>), only one of two combined databases returns it
    /// (<see cref="IrNullRule.NotInBoth"/>), or its declaration says it may be absent, which doesn't say how
    /// (<see cref="IrNullRule.Declared"/>). Readers follow one convention, stated in README.md: a missing set reads as <c>[]</c> for a
    /// rowset and <c>null</c> for a JSON result. Empty when the set is returned by every call that returns the sets before it.
    /// </summary>
    /// <remarks>Each reason must be of one of those three rules, which the schema requires: any other throws.</remarks>
    public EquatableArray<IrNullReason> MissingBecause
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = IrReasonRules.Only(value, "IrResult.MissingBecause", IrNullRule.NotRun, IrNullRule.NotInBoth, IrNullRule.Declared);
        }
    } = [];

    /// <summary>Whether the result set may be missing from what arrives, which <see cref="MissingBecause"/> explains.</summary>
    public bool MayBeMissing => MissingBecause.Count > 0;

    /// <summary>
    /// Whether the result may come to a reader as nothing, absent or missing: a JSON result then reads as <c>null</c> and a rowset as
    /// <c>[]</c>, so a schema of what is read takes either alike.
    /// </summary>
    public bool MayBeAbsentOrMissing => MayBeAbsent || MayBeMissing;

    /// <summary>
    /// The name the config file gives the set, a key of the object its function returns (<c>order</c>, <c>lines</c>), or null
    /// when its sets are unnamed. An object's sets are named all or none, each name an identifier, unique among them
    /// (<c>docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md</c>). A name a target can't hold as a key, such
    /// as the keys the mssql emitter's functions return beside the sets, is that target's emitter's to refuse.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// How many rows the result's query returns when it runs: a rowset's rows, or the objects of a FOR JSON result (the
    /// items of its array, or its one object without the array wrapper). Whether the result set may be missing is
    /// <see cref="MissingBecause"/>, not this. <see cref="IrCardinality.Many"/> claims nothing.
    /// </summary>
    public IrCardinality Cardinality { get; init; } = IrCardinality.Many;

    /// <summary>
    /// The fewest items an array result has when it is read by the reader conventions in README.md ("Results"), or null when
    /// none is proved or the result is not an array: one for a JSON array, since <c>FOR JSON</c> over no rows returns no row,
    /// which reads as null rather than <c>[]</c>; one for a rowset that returns one row and is never missing, since a missing
    /// rowset reads as <c>[]</c>; and never fewer than the array's own <see cref="IrArray.MinItems"/>. A union of arrays is not
    /// bounded, which only claims less.
    /// </summary>
    public int? FewestItems => Type is IrArray array ? Fewest(array) : null;

    /// <summary>
    /// The most items an array result has, or null when it is unbounded or the result is not an array: one when the query returns
    /// at most one row, and never more than the array's own <see cref="IrArray.MaxItems"/>.
    /// </summary>
    public int? MostItems => Type is IrArray array ? Most(array) : null;

    /// <summary>
    /// The fewest items <paramref name="array"/> has when it arrives as this result: the result's type, or one variant of a union
    /// of arrays. The bound from the rows holds whichever branch runs: a <c>FOR JSON</c> query over no rows returns no row in any
    /// branch, and <see cref="Cardinality"/> is of every call. <see cref="IrFit"/> reads a database's union so; the emitters
    /// write no such bound on a union's variants, so <see cref="FewestItems"/> claims it only of one array.
    /// </summary>
    internal int? Fewest(IrArray array) =>
        Tighter(array.MinItems, Encoding == IrEncoding.Json || (Cardinality == IrCardinality.One && !MayBeAbsentOrMissing) ? 1 : null, Math.Max);

    /// <summary>The most items <paramref name="array"/> has when it arrives as this result, as <see cref="Fewest"/> is for the fewest.</summary>
    internal int? Most(IrArray array) => Tighter(array.MaxItems, Cardinality is IrCardinality.One or IrCardinality.AtMostOne ? 1 : null, Math.Min);

    private static int? Tighter(int? own, int? fromRows, Func<int, int, int> pick) =>
        own is { } a && fromRows is { } b ? pick(a, b) : own ?? fromRows;

    private static EquatableArray<IrNullReason> Absence(EquatableArray<IrNullReason> reasons) => IrReasonRules.Only(reasons, "IrResult.AbsentBecause", IrNullRule.NoRows);
}
