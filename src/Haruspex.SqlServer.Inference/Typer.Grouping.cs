using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a condition proves of the items of a query with subtotal rows (docs/decisions/0283-grouping-proves-that-a-row-does-not-total-over-an-item.md). <c>GROUPING(x)</c> is 1 in a row that totals over
/// x, so where a condition can't be passed with 1 there the row doesn't, and x is the group's own value. That may be null for its own reasons. A condition that can't be passed where x is null proves that
/// it isn't, for any reason.
/// </summary>
internal sealed partial class Typer
{
    /// <summary>Records the items that no row for which <paramref name="condition"/> is one of <paramref name="took"/> totals over, and those that are null in none.</summary>
    private void ProveItems(BooleanExpression condition, Truth took, ReadScope scope, GroupedExpressions grouped, Facts.Found found)
    {
        // The calls of the same items once, however often the condition names them: the answer is the same, and each asks for the whole condition.
        var asked = new List<List<GroupedExpressions.Item?>>();
        foreach (var call in Operands(condition).OfType<FunctionCall>().Where(IsGrouping))
        {
            var items = Named(call);
            if (asked.Any(a => a.SequenceEqual(items)))
                continue;
            asked.Add(items);
            foreach (var item in items.OfType<GroupedExpressions.Item>().Distinct())
            {
                // The one call and those of the same items; what another says beside it can be anything.
                var totalled = new Assumption(e => e is FunctionCall other && IsGrouping(other) && Named(other).SequenceEqual(items), other => GroupingIs(items, item, other));
                if (items.All(i => i is not null) && (Possible(condition, totalled) & took) == Truth.None)
                    found.Kept(grouped, item);
            }
        }

        // One the server may work out again after the test, or that may give another value then, proves nothing (observed:
        // GroupingProofObservationTests.An_item_the_server_may_compute_again_is_null_after_a_test_that_it_is_not; decision 0150).
        var tested = new HashSet<GroupedExpressions.Item>();
        foreach (var operand in Operands(condition))
        {
            if (grouped.ItemOf(operand, scope.Bound) is { } item && tested.Add(item) && (Possible(condition, e => ReferenceEquals(grouped.ItemOf(e, scope.Bound), item)) & took) == Truth.None
                && EvaluationsOf(operand, scope) is { MayDiffer: false, Again: null })
            {
                found.NotNull(grouped, item);
            }
        }

        List<GroupedExpressions.Item?> Named(FunctionCall call) => [.. call.Parameters.Select(p => grouped.ItemOf(p, scope.Bound))];
        static bool IsGrouping(FunctionCall call) => call is { CallTarget: null, OverClause: null, Parameters.Count: > 0 and <= 31 } && GroupRefusals.IsGrouping(call);
    }

    /// <summary>
    /// Whether <c>GROUPING</c> or <c>GROUPING_ID</c> of <paramref name="items"/> can equal <paramref name="other"/> in a row that totals over <paramref name="totalled"/>. Its number has a bit for each
    /// item, the last one's lowest, which is 1 where the row totals over it (observed: <c>GroupingProofObservationTests.Grouping_id_has_a_bit_for_each_argument_the_last_ones_lowest</c>).
    /// Only a whole number is decided.
    /// </summary>
    private static Truth GroupingIs(List<GroupedExpressions.Item?> items, GroupedExpressions.Item totalled, ScalarExpression other)
    {
        if (Strip(other) is not IntegerLiteral { Value: var written })
            return Truth.Any;
        var bits = items.Select((item, i) => ReferenceEquals(item, totalled) ? 1L << (items.Count - 1 - i) : 0).Sum();
        var all = (1L << items.Count) - 1;
        if (!long.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > all || (number & bits) != bits)
            return Truth.False;
        return bits == all ? Truth.True : Truth.True | Truth.False;
    }
}
