using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// PRODUCT, an aggregate and a window function, and the approximate percentiles APPROX_PERCENTILE_CONT and APPROX_PERCENTILE_DISC,
// aggregates alone. README.md, "SUM, AVG and the statistical aggregates", gives the rules; the observations are in
// FunctionObservationTests.ProductAndPercentiles.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>PRODUCT(x)</c> as an aggregate: of <see cref="ProductType"/>, NULL as <c>SUM</c> is, over no rows without GROUP BY and
    /// when every value is, and where the product overflows or is rounded (<see cref="Multiplying"/>). <c>HAVING</c> proves it as
    /// it does any aggregate. It claims nothing of its size or sign: past an overflow the server may go on from the next value,
    /// so even a product of values that a CHECK keeps positive can be any of them (observed:
    /// Product_past_its_type_is_null_or_a_wrong_value_by_the_order_of_its_rows).
    /// </summary>
    private Value Product(FunctionCall call, ReadScope scope)
    {
        var argument = Expression(call.Parameters[0], scope.InAggregate());
        if (argument.Shape is UnknownShape)
            return argument;
        if (argument.IsLiveJson || TypeOf(argument) is not { } of || ProductType(of) is not { } type)
            return NotModelled(call, RefusedProduct);
        return ProvedAggregate(call, scope)
            ? Typed(type, [], call)
            : Typed(type, NullReasons.Join([.. argument.NullableBecause, .. Aggregate(call, scope)], Multiplying(call, of)), call);
    }

    private const string RefusedProduct = "SQL Server refuses PRODUCT of anything but an integer, a decimal, money, a float or a real.";

    /// <summary>
    /// The type of PRODUCT, over a window too (observed: Product_is_typed_by_its_argument_and_a_decimal_with_places_has_6): int for
    /// an integer narrower than bigint, bigint, float for float and real, and money; a decimal of no places is (38,0), and one of
    /// any other scale (38,6), whatever its own, decimal or numeric as its argument is. Null for a type the server refuses.
    /// </summary>
    private static ScalarType? ProductType(ScalarType of) =>
        of is { IsDecimal: true, Scale: not 0 } ? new ScalarType(of.Type, Precision: 38, Scale: 6) : SumType(of);

    /// <summary>
    /// Why multiplying values of this type may give NULL: the product passing its type's range, which any type can, however few its
    /// digits, and a decimal with places rounded to six under NUMERIC_ROUNDABORT on. Whether an overflow ends in NULL or in a wrong
    /// value is for the order the rows are read in, so the detail says both.
    /// </summary>
    private EquatableArray<IrNullReason> Multiplying(FunctionCall call, ScalarType of) =>
    [
        .. Overflow(call).Select(r => r with { Detail = "the product may pass its type's range on the way, which leaves NULL or a wrong value" }),
        .. of is { IsDecimal: true, Scale: not 0 } ? PrecisionLoss(call) : [],
    ];

    /// <summary>
    /// What an aggregate call computes over, whose columns say which query's aggregate it is: its arguments, but the value an
    /// approximate percentile is ordered by, its argument being only the percentile (observed:
    /// The_approximate_percentiles_are_float_or_their_argument_and_null_over_no_values, one row over none).
    /// </summary>
    internal static IEnumerable<ScalarExpression> ValuesOf(FunctionCall call)
    {
        var function = BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate);
        return (function == AggregateFunctions.ApproxPercentileCont || function == AggregateFunctions.ApproxPercentileDisc) && call.WithinGroupClause?.OrderByClause is { } order
            ? order.OrderByElements.Select(o => o.Expression)
            : call.Parameters;
    }

    /// <summary>
    /// <c>APPROX_PERCENTILE_CONT(p) WITHIN GROUP (ORDER BY x)</c>, a float over a number or a bit, and <c>APPROX_PERCENTILE_DISC</c>, one
    /// of the values of x the query reads, so x's type and facts, over the same less a decimal. NULLs are skipped, so NULL when every x is, and over
    /// no rows without GROUP BY. p changes neither: one that is NULL or outside 0 to 1 is an error (8727). Two computations over
    /// the same rows may differ, but one query computes a call written once, or twice alike, once for each group (observed:
    /// The_approximate_percentiles_differ_between_computations_and_a_query_computes_each_once). Where the query groups by ROLLUP,
    /// CUBE or GROUPING SETS the value may be another group's, never NULL where the group has one of its own, so x is read without
    /// what HAVING or a branch proves of the group (observed: An_approximate_percentile_of_a_rollup_cube_or_grouping_set_may_be_another_groups_value).
    /// </summary>
    private Value ApproximatePercentile(FunctionCall call, ReadScope scope, bool discrete)
    {
        if (call.WithinGroupClause?.OrderByClause?.OrderByElements is not [var element])
            return NotModelled(call, "SQL Server refuses an approximate percentile without one value to order by.");
        if (LiteralOf(element.Expression) is not null)
            return NotModelled(call, "SQL Server refuses a percentile ordered by a constant.");
        var argument = Expression(element.Expression, scope.InAggregate().InAnyGroup());
        if (argument.Shape is UnknownShape)
            return argument;
        var of = argument.IsLiveJson ? null : TypeOf(argument);
        if (of is not ({ IsNumber: true } or { IsBit: true }) || (discrete && of.IsDecimal))
        {
            return NotModelled(call, discrete
                ? "SQL Server refuses APPROX_PERCENTILE_DISC of anything but an integer, money, a float, a real or a bit."
                : "SQL Server refuses APPROX_PERCENTILE_CONT of anything but a number or a bit.");
        }

        EquatableArray<IrNullReason> because = ProvedAggregate(call, scope) ? [] : [.. argument.NullableBecause, .. Aggregate(call, scope)];
        return discrete ? argument.WithNullableBecause(because) : Typed(ScalarType.Of(BuiltInType.Float), because, call);
    }
}
