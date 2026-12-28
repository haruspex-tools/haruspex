using System.Collections.Frozen;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using F = Haruspex.SqlServer.Semantics.BuiltInFunctions;

namespace Haruspex.SqlServer.Inference;

// SHORTEST_PATH's aggregates, WITHIN GROUP (GRAPH PATH), computed over each path's steps, and the FOR PATH tables they read. Why
// each is the ordinary aggregate over at least one step: docs/decisions/0191-a-shortest-path-s-aggregate-is-the-ordinary-aggregate-over-at-least-one-step.md.
// The observations are in the differential tests' GraphTableObservationTests.ShortestPath.cs.
internal sealed partial class Typer
{
    /// <summary>The aggregates the server takes with <c>WITHIN GROUP (GRAPH PATH)</c> (observed: A_graph_path_aggregate_has_the_ordinary_aggregates_type).</summary>
    private static readonly FrozenSet<BuiltInFunction> PathAggregates = new[]
    {
        AggregateFunctions.Count, AggregateFunctions.CountBig, AggregateFunctions.Sum, AggregateFunctions.Avg, AggregateFunctions.Min,
        AggregateFunctions.Max, AggregateFunctions.StringAgg, WindowFunctions.LastValue,
    }.ToFrozenSet();

    /// <summary>The error the server gives each function it refuses with <c>WITHIN GROUP (GRAPH PATH)</c>, where it was observed.</summary>
    private static readonly FrozenDictionary<BuiltInFunction, int> PathRefusals = new Dictionary<BuiltInFunction, int>
    {
        [AggregateFunctions.Stdev] = 13951,
        [AggregateFunctions.StdevP] = 13951,
        [AggregateFunctions.Var] = 13951,
        [AggregateFunctions.VarP] = 13951,
        [AggregateFunctions.ChecksumAgg] = 13951,
        [AggregateFunctions.ApproxCountDistinct] = 13951,
        [AggregateFunctions.Grouping] = 13961,
        [AggregateFunctions.JsonArrayAgg] = 174,
        [WindowFunctions.FirstValue] = 10753,

        // Observed in ClauseObservationTests: A_percentile_within_group_graph_path_is_refused.
        [WindowFunctions.PercentileCont] = 10753,
    }.ToFrozenDictionary();

    /// <summary>
    /// What a graph path aggregate needs: below 110 the server doesn't parse <c>WITHIN GROUP</c> (102), and refuses <c>LAST_VALUE</c>
    /// over a path (10753), as it compiles the statement.
    /// </summary>
    /// <param name="function">The aggregate, if the catalogue has it.</param>
    internal static LevelNeeded PathNeeds(BuiltInFunction? function) => new(110, function == WindowFunctions.LastValue ? "10753" : "102", WhenRun: false);

    /// <summary>
    /// An aggregate over a path's steps, <c>WITHIN GROUP (GRAPH PATH)</c>: the ordinary aggregate's type, over every column type
    /// (observed: A_graph_path_aggregate_has_the_ordinary_aggregates_type), and NULL only where its argument is, since a path has
    /// at least one step (a quantifier starts at 1, 13942). <c>SUM</c>, <c>AVG</c>, <c>MIN</c>, <c>MAX</c> and <c>STRING_AGG</c>
    /// skip NULLs, so are NULL where every step's value is; <c>LAST_VALUE</c> is the last step's value, NULL where that is; <c>COUNT</c>
    /// and <c>COUNT_BIG</c> are never NULL, though the server describes <c>COUNT_BIG</c> as nullable (observed:
    /// A_graph_path_aggregate_is_null_only_where_its_argument_is). The caller's settings reach them as the ordinary aggregates'
    /// (a <c>SUM</c> past int's range is NULL under ANSI_WARNINGS and ARITHABORT off). <c>STRING_AGG</c> past its limit is cut short
    /// rather than refused (observed: A_graph_path_string_agg_past_its_limit_is_cut_short_without_an_error), so its text claims
    /// nothing of its items. Each argument is read in another row, a step's, where what a filter proved of the current one doesn't
    /// hold.
    /// </summary>
    private Value PathAggregate(FunctionCall call, ReadScope scope)
    {
        var function = F.Named(call.FunctionName.Value, FunctionForm.Aggregate) ?? F.Named(call.FunctionName.Value, FunctionForm.Window);
        var name = (function?.Name ?? Text(call.FunctionName)).ToUpperInvariant();

        if (Lacking($"{name} WITHIN GROUP (GRAPH PATH)", PathNeeds(function), call) is { } lacked)
            return lacked;
        if (function is not null && PathRefusals.TryGetValue(function, out var error))
            return NotModelled(call, $"SQL Server refuses {name} WITHIN GROUP (GRAPH PATH) ({error}).");
        if (function is null || !PathAggregates.Contains(function))
            return NotModelled(call, $"{name} WITHIN GROUP (GRAPH PATH) was not observed.");

        // DISTINCT, IGNORE NULLS and OVER beside it are syntax errors (observed: The_server_refuses_what_a_graph_path_aggregate_cannot_read).
        if ((CallClauses.Of(call) & ~(Clause.WithinGroup | Clause.GraphPath)) is var other and not Clause.None)
            return NotModelled(call, $"SQL Server refuses {CallClauses.Written(other)} in {name} WITHIN GROUP (GRAPH PATH).");
        if (call.Parameters.Count != (function == AggregateFunctions.StringAgg ? 2 : 1))
            return NotModelled(call, $"SQL Server refuses {name} WITHIN GROUP (GRAPH PATH) with {call.Parameters.Count} arguments.");
        if (call.Parameters.Any(p => p is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard }))
            return NotModelled(call, $"SQL Server refuses {name}(*) WITHIN GROUP (GRAPH PATH), a syntax error.");
        if (StepsRefused(call, scope) is { } refused)
            return refused;

        var step = scope.OnAPathsSteps();
        return function switch
        {
            _ when function == AggregateFunctions.Count => Count(call, step, big: false),
            _ when function == AggregateFunctions.CountBig => Count(call, step, big: true),
            _ when function == AggregateFunctions.Sum => Sum(call, step),
            _ when function == AggregateFunctions.Avg => Average(call, step, AggregateFunctions.Avg),
            _ when function == AggregateFunctions.Min => MinOrMax(call, step, AggregateFunctions.Min),
            _ when function == AggregateFunctions.Max => MinOrMax(call, step, AggregateFunctions.Max),

            _ when function == AggregateFunctions.StringAgg => Joined(StringAggregate(call, step)),
            _ => LastStep(call, step),
        };

        // The type and its bound stand; the text may end inside an item, so it claims nothing of the items or the separators.
        static Value Joined(Value joined) => joined with { Digits = joined.Digits };
    }

    /// <summary>
    /// <c>LAST_VALUE</c> over a path: the last step's value, with its type, its facts and its reasons, and even the digits of
    /// what it folds to (observed:
    /// A_graph_paths_last_value_counts_the_digits_of_what_its_argument_folds_to_but_min_and_max_their_types).
    /// An id stays one (observed
    /// to nest as its object under <c>FOR JSON</c>); any other JSON, or a value that is not a scalar, is not modelled.
    /// </summary>
    private Value LastStep(FunctionCall call, ReadScope scope)
    {
        var argument = Expression(call.Parameters[0], scope.InAggregate());
        if (argument.Shape is UnknownShape)
            return argument;
        if (argument.IsGraphId)
            return argument;
        return argument.IsLiveJson || argument.Shape is not ScalarShape
            ? NotModelled(call, "LAST_VALUE WITHIN GROUP (GRAPH PATH) of a value that is not a scalar is not modelled.")
            : argument;
    }

    /// <summary>
    /// The server's refusal of an argument that reads no FOR PATH table's column (13952), or reads another table's (13954) (observed:
    /// The_server_refuses_what_a_graph_path_aggregate_cannot_read); null when every column it reads is a FOR PATH table's.
    /// </summary>
    private Value? StepsRefused(FunctionCall call, ReadScope scope)
    {
        var columns = new ColumnReferences();
        foreach (var parameter in call.Parameters)
            parameter.Accept(columns);
        var steps = 0;
        foreach (var column in columns.Found)
        {
            switch (binder.Resolve(column, scope.Bound))
            {
                case TableColumn { Source: var source } when OnPath(source):
                case GraphColumn { Source: var path } when OnPath(path):
                    steps++;
                    break;
                case TableColumn or GraphColumn or RelationColumn or UnlistedColumn:
                    return NotModelled(call, $"SQL Server refuses {Text(column)} in an aggregate WITHIN GROUP (GRAPH PATH), since it is no FOR PATH table's (13954).");

                // Typing the argument makes it unknown with the binder's reason.
                case Unresolved:
                    break;
            }
        }

        return steps == 0
            ? NotModelled(call, "SQL Server refuses an aggregate WITHIN GROUP (GRAPH PATH) that reads no FOR PATH table's column (13952).")
            : null;
    }

    /// <summary>Whether a source is a <c>FOR PATH</c> table, whose columns are a path's steps.</summary>
    internal static bool OnPath(BoundSource source) => source.Syntax is NamedTableReference { ForPath: true };

    /// <summary>
    /// A FOR PATH table's column read outside a graph-path aggregate, which the server refuses when the procedure is created
    /// (13961; observed: A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate); null anywhere else.
    /// </summary>
    private Value? OffPath(BoundSource source, ColumnReferenceExpression column, ReadScope scope) =>
        !scope.OnPathSteps && OnPath(source)
            ? Value.Unknown(Unsupported(IrUnknownReason.Refused, $"SQL Server refuses {Text(column)} outside an aggregate WITHIN GROUP (GRAPH PATH), since it is a FOR PATH table's (13961).", At(column)))
            : null;

    /// <summary>
    /// A call outside a graph-path aggregate whose argument reads a FOR PATH table's column, which the server refuses (13961); null
    /// for any other.
    /// </summary>
    private Value? OffPathArgument(FunctionCall call, ReadScope scope)
    {
        if (scope.OnPathSteps)
            return null;
        var columns = new ColumnReferences();
        foreach (var parameter in call.Parameters)
            parameter.Accept(columns);
        foreach (var column in columns.Found)
        {
            var refused = binder.Resolve(column, scope.Bound) switch
            {
                TableColumn bound => OffPath(bound.Source, column, scope),
                GraphColumn graph => OffPath(graph.Source, column, scope),
                _ => null,
            };
            if (refused is not null)
                return refused;
        }

        return null;
    }

    /// <summary>
    /// The column references in an expression, but those inside an aggregate <c>WITHIN GROUP (GRAPH PATH)</c> in it, which are read
    /// over the path's steps where the server allows them, and are checked when that aggregate is typed (observed:
    /// A_scalar_function_over_a_graph_path_aggregate_is_accepted_and_run).
    /// </summary>
    private sealed class ColumnReferences : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Found { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Found.Add(node);

        public override void ExplicitVisit(FunctionCall node)
        {
            if (!IsGraphPathAggregate(node))
                base.ExplicitVisit(node);
        }
    }
}
