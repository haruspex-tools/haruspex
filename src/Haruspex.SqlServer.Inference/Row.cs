using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>The row a query gives (<see cref="Typer"/>): each column's name and value, and how many rows there are.</summary>
/// <param name="Columns">Its columns, in order.</param>
/// <param name="Unlisted">Why its columns are not all listed, when they are not: a <c>SELECT *</c> that can't be expanded.</param>
/// <param name="Rows">How many rows the query returns.</param>
/// <param name="Sources">The sources of its FROM, for a view's keys.</param>
internal sealed record Row(EquatableArray<RowColumn> Columns, UnknownShape? Unlisted, IrCardinality Rows = IrCardinality.Many, EquatableArray<BoundSource>? Sources = null)
{
    /// <summary>
    /// Where an existence guard found the row this query reads, when nothing holds the row for it, so another session may
    /// have deleted it since (<see cref="FoundRow"/>): the reason a scalar subquery of it states for being empty.
    /// </summary>
    public SourceLocation? Raced { get; init; }

    /// <summary>
    /// How many rows the query returns were every row it reads committed, so that no hint takes a key away (<see cref="Cardinality.Of"/>), for
    /// the warning HAR2111 alone: no claim rests on it. A set operation's is <see cref="Rows"/>.
    /// </summary>
    public IrCardinality CommittedRows
    {
        get => Rows != IrCardinality.Many ? Rows : field;
        init;
    } = IrCardinality.Many;

    /// <summary>The keys its rows have, for the same warning alone (<see cref="Cardinality.KeysOut"/>); none for a set operation, and none where it returns one row at most.</summary>
    public EquatableArray<RelationKey> CommittedKeys { get; init; } = [];

    /// <summary>Whether a subquery or a function call may repeat its rows (<see cref="Cardinality.RepeatedBySubquery"/>), so that no key of what it reads is one of its own.</summary>
    public bool Repeated { get; init; }

    /// <summary>Whether the query never returns a row, for the same warning alone (<see cref="Cardinality.GivesNoRow"/>).</summary>
    public bool GivesNoRow { get; init; }

    /// <summary>Whether it always has a row: exactly one, or one that a scan may repeat, which takes none away.</summary>
    public bool AtLeastOne
    {
        get => field || Rows == IrCardinality.One;
        init;
    }

    /// <summary>How many rows it would have if the server sought every key (<see cref="CountedAs.Sought"/>), for the note HAR2112 alone.</summary>
    public IrCardinality SoughtRows { get; init; } = IrCardinality.Many;

    /// <summary>How many rows it has with no key to bound them (<see cref="CountedAs.Keyless"/>), for that note alone.</summary>
    public IrCardinality KeylessRows
    {
        get => Rows == IrCardinality.One ? IrCardinality.One : field;
        init;
    } = IrCardinality.Many;

    /// <summary>The same where an <c>APPLY</c> runs it for each row of another (<see cref="CountedAs.KeylessForEachRow"/>).</summary>
    public IrCardinality KeylessRowsForEachRow { get; init; } = IrCardinality.Many;

    /// <summary>The note that a scan costs it the claim of one row at most (<see cref="RepeatedRows"/>), or null when none does.</summary>
    public Diagnostic? RepeatedBy { get; init; }

    /// <summary>
    /// The row as it is where the query is a plain lookup and a statement's own, or read by a name in one that is (<see cref="CountedAs.Plain"/>); null where the query
    /// isn't plain, or reads nothing that a columnstore index or an indexed view may have scanned.
    /// </summary>
    public Row? AsPlain { get; init; }

    /// <summary>The row as it is where the query has no FROM and is a statement's own (<see cref="CountedAs.Statement"/>); null where it isn't such a query, or is one row at most whatever reads it.</summary>
    public Row? AsStatement { get; init; }

    /// <summary>What from outside the query it looks up a row by a key with, so that it may repeat a row it is read for (<see cref="Cardinality.LookedUp(BoundQuery, ReadScope, bool, bool, bool)"/>).</summary>
    public KeyedBy LookedUp { get; init; }

    /// <summary>The same where an <c>EXISTS</c> or <c>IN</c> reads it, so that a second match of a table it reads itself adds nothing.</summary>
    public KeyedBy LookedUpInTest { get; init; }

    /// <summary>
    /// Whether <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> over the query may write several objects, for the warning that says so
    /// (<see cref="SeveralObjects"/>); no claim rests on it. False for a query without that clause. A set operation's row leaves it null, where its
    /// <see cref="Rows"/> say it: it is false where they don't, since a query of it never returns a row.
    /// </summary>
    public bool? Several { get; init; }

    /// <summary>
    /// Whether nothing that the query reads, or a set operation's first query, is a table to <c>AUTO</c>, for the same warning; false for any other row whose
    /// <see cref="Sources"/> say it.
    /// </summary>
    public bool FirstReadsNoTable { get; init; }

    /// <summary>
    /// The columns whose names <c>FOR JSON</c> checks, for the same warning, where <see cref="Columns"/> lists none: those a <c>GROUP BY ALL</c> query writes, and a
    /// set operation's first query's. Their values aren't known.
    /// </summary>
    public EquatableArray<RowColumn> Named { get; init; } = [];

    /// <summary>Whether a <c>*</c> over columns that aren't known may give a name twice, for the same warning.</summary>
    public bool MayRepeatName { get; init; }
}
