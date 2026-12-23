using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Reads of a row an existence guard found (FoundRow): which query reads it, and whether the row is still held for the read.
// Typer.Guards.cs reads the guard; README.md in this folder, "Guards", gives the rules and their observations.
internal sealed partial class Cardinality
{
    /// <summary>
    /// What a query reads, when it reads one table as it is now, whole, filtered by WHERE alone: the source, the table, and the
    /// conjuncts of WHERE that compare a column of it with <c>=</c> to a variable or a literal (<see cref="FoundRow"/>). With
    /// <paramref name="every"/>, every conjunct must be one, so that nothing else filters the rows; null otherwise. A read
    /// <c>FOR SYSTEM_TIME</c> gives the rows of another time, <c>AS OF</c> included, and one with <c>TABLESAMPLE</c> some of the
    /// table's, so neither finds a row because the other read did (observed: A_row_a_guard_holds_is_not_in_a_read_of_the_past_or_of_a_sample).
    /// </summary>
    internal (BoundSource Source, Table Table, EquatableArray<FoundRow.Equality> Equalities)? Read(QuerySpecification query, ReadScope scope, bool every)
    {
        if (query is not { GroupByClause: null, HavingClause: null, FromClause.TableReferences: [NamedTableReference { TemporalClause: null, TableSampleClause: null }] }
            || scope.Bound.Sources is not [{ Target: TableTarget { Table: var table }, History: false } source])
        {
            return null;
        }

        var equalities = new List<FoundRow.Equality>();
        foreach (var conjunct in query.WhereClause?.SearchCondition is { } where ? Conjuncts(where) : [])
        {
            if (Equality(conjunct, source, scope) is { } equality)
                equalities.Add(equality);
            else if (every)
                return null;
        }

        return (source, table, [.. equalities]);
    }

    /// <summary>A conjunct that compares a column of <paramref name="source"/> with <c>=</c> to a variable or a literal.</summary>
    private FoundRow.Equality? Equality(BooleanExpression conjunct, BoundSource source, ReadScope scope)
    {
        if (conjunct is not BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals } comparison)
            return null;
        foreach (var (column, other) in new[] { (comparison.FirstExpression, comparison.SecondExpression), (comparison.SecondExpression, comparison.FirstExpression) })
        {
            if (Typer.Strip(column) is not ColumnReferenceExpression reference
                || binder.Resolve(reference, scope.Bound) is not TableColumn bound
                || !ReferenceEquals(bound.Source, source))
            {
                continue;
            }

            var name = bound.Column.Name.ToUpperInvariant();
            switch (Typer.Strip(other))
            {
                case VariableReference variable:
                    return new(name, Binder.Resolve(variable, scope.Names).Name, null);
                case Literal literal and not NullLiteral:
                    return new(name, null, $"{literal.LiteralType}{(literal is StringLiteral { IsNational: true } ? "N" : "")}:{literal.Value}");
            }
        }

        return null;
    }

    /// <summary>
    /// The row an existence guard found that a query reads, if it is a read of one: the guard's table, every conjunct of its
    /// WHERE one of the guard's equalities, so that the guard's row passes it. One still held for the read comes first.
    /// </summary>
    internal (FoundRow Found, bool Held)? Guard(QuerySpecification query, ReadScope scope)
    {
        if (scope.State.Found.Count == 0 || Read(query, scope, every: true) is not var (source, table, equalities) || equalities.Count == 0)
            return null;
        (FoundRow Found, bool Held)? best = null;
        foreach (var found in scope.State.Found.Where(f => f.Table == table.Name && equalities.All(f.Equalities.Contains)))
        {
            var held = Holds(found, source, scope);
            if (best is null || (held && !best.Value.Held))
                best = (found, held);
        }

        return best;
    }

    /// <summary>
    /// Whether the read still sees the row the guard found. A snapshot keeps it only for a read at snapshot isolation without a
    /// table hint (observed: Snapshot_isolation_in_an_open_transaction_reads_the_row_the_guard_saw). A lock the guard holds keeps
    /// it as it is committed now, so only for a read of what is committed now: one with a hint of its own that reads past the
    /// snapshot, or one at a level the body set that is not <c>SNAPSHOT</c>. A read at snapshot isolation reads the
    /// transaction's snapshot, which may have begun before the row was committed, whether the body began the snapshot
    /// transaction or its caller did, and a caller's even when it read nothing before the call (observed:
    /// A_lock_the_guard_holds_keeps_the_row_only_for_a_read_of_what_is_committed_now,
    /// A_callers_snapshot_transaction_that_has_read_nothing_still_misses_the_row_the_guard_waited_for).
    /// A read with <c>READPAST</c> skips a row another session has locked, which the guard's lock doesn't always prevent: found by a
    /// unique index it locks that index's key alone, and a shared lock allows another's update lock (observed:
    /// A_read_with_readpast_skips_the_row_a_guard_holds_where_another_session_has_it_locked).
    /// The caller's level is not seen, so where the body set none, a read with no hint is raced (decision 0053; provisional, the
    /// alternative being to assume the caller is not in an open snapshot transaction, as decision 0016 assumes it doesn't read
    /// uncommitted).
    /// </summary>
    private static bool Holds(FoundRow found, BoundSource source, ReadScope scope)
    {
        if (!found.Held)
            return false;
        var hints = (source.Syntax as NamedTableReference)?.TableHints ?? [];
        if (hints.Any(h => h.HintKind == TableHintKind.ReadPast))
            return false;
        var level = scope.State.Isolation;
        if (found.Snapshot)
            return level == IsolationLevel.Snapshot && hints.Count == 0;
        return hints.Any(h => ReadsWhatIsCommitted(h.HintKind)) || level is not (null or IsolationLevel.Snapshot);
    }

    /// <summary>
    /// Whether a table hint makes a read at snapshot isolation read what is committed now rather than the snapshot:
    /// <c>READCOMMITTEDLOCK</c>, or one that takes a lock (observed in
    /// A_read_at_snapshot_isolation_reads_what_is_committed_now_only_with_a_hint_that_takes_a_lock: <c>UPDLOCK</c> and <c>XLOCK</c> fail the
    /// call with 3960 on a row changed since the snapshot began, which returns nothing rather than a wrong row). Any other hint,
    /// such as <c>ROWLOCK</c>, <c>TABLOCK</c>, <c>PAGLOCK</c> or <c>NOWAIT</c>, takes no lock at snapshot isolation, and the
    /// read still reads the snapshot (observed in the same test), so having a hint is not enough.
    /// </summary>
    private static bool ReadsWhatIsCommitted(TableHintKind hint) =>
        hint == TableHintKind.ReadCommittedLock || Typer.HoldsLock(hint);
}
