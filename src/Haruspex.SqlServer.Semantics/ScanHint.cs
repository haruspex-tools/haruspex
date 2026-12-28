using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A hint that has SQL Server read a table by an index it names, or by a scan, rather than by the key a query fixes. Another session that
/// moves a row along that index while the query reads it makes the read meet the row twice, or miss it, at the default isolation level too
/// (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md; observed: A_hint_that_scans_returns_a_row_twice). A hint this doesn't
/// know counts as one.
/// </summary>
/// <param name="Index">
/// The one index the hint names; null when it names none, several, or one by number. Rows that match a key keep their place in the
/// key's own index, whatever else of them changes, so a hint that names it repeats nothing.
/// </param>
public sealed record ScanHint(string? Index)
{
    /// <summary>A scan of whatever index the server picks.</summary>
    public static ScanHint Any { get; } = new((string?)null);

    /// <summary>
    /// What a table's own hints make of its read; null when none of them scans. <c>NOEXPAND</c> does: it reads a view by an index of the view's
    /// own, which need not be on the key, and those indexes aren't read here (observed: Noexpand_reads_a_view_by_an_index_that_may_return_a_row_twice).
    /// </summary>
    internal static ScanHint? Of(IEnumerable<TableHint> hints)
    {
        ScanHint? found = null;
        foreach (var hint in hints)
        {
            var scan = hint switch
            {
                IndexTableHint { IndexValues: [{ Identifier.Value: var name }] } => new ScanHint(name),
                ForceSeekTableHint { IndexValue: null } => null,
                ForceSeekTableHint { IndexValue.Identifier.Value: var name } => new ScanHint(name),
                { HintKind: TableHintKind.ForceSeek } and not ForceSeekTableHint => null,
                _ => ChoosesNoIndex(hint.HintKind) ? null : Any,
            };
            found = scan is null || found is null || scan == found ? scan ?? found : Any;
        }

        return found;
    }

    /// <summary>
    /// Whether a join of the FROM clause has a hint. Any does, <c>LOOP</c> too: the server then joins in the order written, so it may read whole the table the
    /// key belongs to (observed: A_hint_that_fixes_the_order_of_joins_returns_a_row_twice).
    /// </summary>
    internal static bool InJoins(TableReference reference) => reference switch
    {
        QualifiedJoin join => join.JoinHint != JoinHint.None || InJoins(join.FirstTableReference) || InJoins(join.SecondTableReference),
        JoinTableReference join => InJoins(join.FirstTableReference) || InJoins(join.SecondTableReference),
        JoinParenthesisTableReference parenthesis => InJoins(parenthesis.Join),
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="statement"/> has a hint that may have it scan any table it reads: on a join anywhere in it, which fixes the order of
    /// every other (observed: A_hint_on_one_join_has_the_whole_statement_scan), or in its <c>OPTION</c>. A block's or an IF's own statements are asked about
    /// by themselves, so only its condition counts here.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static bool InStatement(TSqlStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        if (statement is StatementWithCtesAndXmlNamespaces { OptimizerHints: var hints } && InOption(hints))
            return true;
        var joins = new HintedJoins();
        switch (statement)
        {
            case IfStatement @if:
                @if.Predicate.Accept(joins);
                break;
            case WhileStatement @while:
                @while.Predicate.Accept(joins);
                break;
            case BeginEndBlockStatement or TryCatchStatement:
                break;
            default:
                statement.Accept(joins);
                break;
        }

        return joins.Found;
    }

    private sealed class HintedJoins : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(QualifiedJoin node) => Found |= node.JoinHint != JoinHint.None;
    }

    /// <summary>
    /// Whether a statement's <c>OPTION</c> has a hash or merge join, the order of its joins, a table hint that scans, a plan, or a hint
    /// not known here. The others are ones a lookup by key was observed to seek under
    /// (A_hint_that_names_no_way_to_read_a_table_leaves_a_lookup_by_key_a_seek).
    /// </summary>
    private static bool InOption(IEnumerable<OptimizerHint> hints)
    {
        // cspell:disable (names of T-SQL's hints, and of ScriptDom's for them)
        return hints.Any(h => h switch
        {
            TableHintsOptimizerHint table => Of(table.TableHints) is not null,
            UseHintList use => !use.Hints.All(n => n.Value.ToUpperInvariant() is "FORCE_LEGACY_CARDINALITY_ESTIMATION" or "DISABLE_OPTIMIZER_ROWGOAL"),
            _ => h.HintKind is not (OptimizerHintKind.LoopJoin or OptimizerHintKind.Fast or OptimizerHintKind.Recompile
                or OptimizerHintKind.MaxDop or OptimizerHintKind.MaxRecursion or OptimizerHintKind.OptimizeFor or OptimizerHintKind.HashGroup),
        });
        // cspell:enable
    }

    private static bool ChoosesNoIndex(TableHintKind hint) =>
        hint is TableHintKind.NoLock or TableHintKind.ReadUncommitted or TableHintKind.ReadCommitted or TableHintKind.ReadCommittedLock
            or TableHintKind.RepeatableRead or TableHintKind.Serializable or TableHintKind.HoldLock or TableHintKind.UpdLock or TableHintKind.XLock
            or TableHintKind.Rowlock or TableHintKind.PagLock or TableHintKind.TabLock or TableHintKind.TabLockX or TableHintKind.NoWait or TableHintKind.ReadPast;
}
