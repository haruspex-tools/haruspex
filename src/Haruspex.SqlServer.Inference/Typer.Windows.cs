using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Window functions, a call with OVER. README.md in this folder ("Window functions") gives the rules and the
// observations they rest on (FunctionObservationTests in the differential tests).
internal sealed partial class Typer
{
    /// <summary>The least level that parses a <c>WINDOW</c> clause, which <c>OVER w</c> names (decision 0231).</summary>
    internal static LevelNeeded NamedWindowNeeds => new(160, "102", WhenRun: false);

    /// <summary>
    /// A window function. Its arguments are read as the select list's are, after grouping: a window is computed for each row
    /// the query returns, so an argument's reasons (a ROLLUP's NULL among them) are its own, and a partition is never empty.
    /// <list type="bullet">
    /// <item><c>ROW_NUMBER</c>, <c>RANK</c>, <c>DENSE_RANK</c> and <c>NTILE</c>: bigint, never null (NTILE of NULL or 0 is an
    /// error, 4116).</item>
    /// <item><c>COUNT</c> (int, which could overflow as COUNT without a window does) and <c>COUNT_BIG</c>: never null otherwise,
    /// 0 over an empty frame.</item>
    /// <item><c>SUM</c>, <c>MIN</c> and <c>MAX</c>: typed as the aggregates; NULL when every value in the frame is, so with the
    /// argument's reasons, and over a frame that may be empty (<c>empty-frame</c>), over a column never null too.</item>
    /// <item><c>PRODUCT</c>: typed as the aggregate (<see cref="ProductType"/>), and NULL as <c>SUM</c> is, by its own overflow.</item>
    /// <item><c>FIRST_VALUE</c> and <c>LAST_VALUE</c>: the argument with its facts, and <c>empty-frame</c>; the argument is read in
    /// another row, where what a branch proved of the current one doesn't hold (<see cref="Facts.InAnotherRow"/>). The same with
    /// <c>IGNORE NULLS</c>, which is NULL only where every value the frame reaches is, or the frame is empty.</item>
    /// <item><c>LAG</c> and <c>LEAD</c>: see <see cref="Offset"/>.</item>
    /// <item><c>PERCENTILE_CONT</c> (float, over a number or a bit) and <c>PERCENTILE_DISC</c> (its argument's type and facts): NULLs are
    /// skipped, so NULL only when every value in the partition is.</item>
    /// </list>
    /// Observed: Window_functions_are_typed_by_their_kind_or_their_argument,
    /// A_frame_that_may_leave_out_the_current_row_can_be_empty_and_give_null_over_a_never_null_column,
    /// Ranking_is_never_null_and_percentiles_are_null_only_over_all_null_input.
    /// </summary>
    private Value Window(FunctionCall call, ReadScope scope, BuiltInFunction function, WindowRule rule)
    {
        var name = function.Name;
        // Never null: the function table reads a call as a window only when it has OVER (FunctionTable).
        var over = call.OverClause!;

        // With IGNORE NULLS the server takes a NULL without a type for an int, but beside a default refuses it too (206; observed:
        // A_window_function_takes_null_only_where_it_ignores_nulls).
        if (call.Parameters is [var read, ..] && IsNullLiteral(read) && (!CallClauses.IgnoresNulls(call) || call.Parameters.Count > 2))
            return NotModelled(call, "SQL Server refuses it: a window function of a NULL without a type.");

        // A window the query's WINDOW clause names: below 160 the server doesn't parse the clause (102), as it compiles the statement.
        if (over.WindowName is { } windowName && Lacking($"OVER {windowName.Value}, a window the query's WINDOW clause names,", NamedWindowNeeds, call) is { } lacked)
            return lacked;

        // OVER w takes the partition, order and frame of w's definition in the query's WINDOW clause, whose frame may be empty
        // (A_window_named_in_a_window_clause_brings_its_frame_to_every_function_over_it); NamedWindows follows the names.
        var window = NamedWindows.Resolve(scope.Query, over, model.Names);
        if (window.Unresolved is { } why)
            return NotModelled(call, why);
        EquatableArray<IrNullReason> Framed() => rule.EmptyFrame && MayBeEmpty(window.Frame) ? [new IrNullReason(IrNullRule.EmptyFrame, At(call).ToString())] : [];
        EquatableArray<IrNullReason> Sample() => rule.TooFewValues ? [new IrNullReason(IrNullRule.TooFewValues, At(call).ToString())] : [];

        switch (rule.Result)
        {
            case WindowResult.Fixed:
                // Never null: a fixed result's rule names its type (the window rules of the function table).
                return Typed(ScalarType.Of(rule.Type!), rule.CountOverflow ? CountPastInt(call) : [], call);

            case WindowResult.Fraction:
                // A place among the partition's rows, the current one among them, so never null, whatever the rows are ordered by
                // (observed: Cume_dist_and_percent_rank_are_floats_from_0_to_1_and_never_null).
                return Within(Typed(ScalarType.Of(BuiltInType.Float), [], call), 0, 1, function.Name.ToUpperInvariant());

            case WindowResult.Sum:
            {
                var argument = Expression(call.Parameters[0], scope);
                if (argument.Shape is UnknownShape)
                    return argument;
                if (argument.IsLiveJson || TypeOf(argument) is not { } from || SumType(from) is not { } type)
                    return NotModelled(call, "SUM of a value of this type is not modelled yet.");
                EquatableArray<IrNullReason> because = [.. argument.NullableBecause, .. from is { IsDecimal: true, Precision: <= 19 } ? [] : Overflow(call), .. Framed()];
                return Typed(type, because, call);
            }

            case WindowResult.Product:
            {
                var argument = Expression(call.Parameters[0], scope);
                if (argument.Shape is UnknownShape)
                    return argument;
                if (argument.IsLiveJson || TypeOf(argument) is not { } from || ProductType(from) is not { } type)
                    return NotModelled(call, RefusedProduct);
                return Typed(type, [.. argument.NullableBecause, .. Multiplying(call, from), .. Framed()], call);
            }

            // AVG and the statistics as without a window (Average): a partition is never empty, but a frame may be, and a
            // sample statistic over a frame of one value is NULL.
            case WindowResult.Statistic:
            {
                var argument = Expression(call.Parameters[0], scope);
                if (argument.Shape is UnknownShape)
                    return argument;
                if (argument.IsLiveJson || TypeOf(argument) is not { } from || Statistic(rule.Average, from) is not var (type, overflows))
                    return NotModelled(call, $"{name.ToUpperInvariant()} of a value of this type is not modelled.");
                EquatableArray<IrNullReason> because =
                [
                    .. argument.NullableBecause,
                    .. Sample(),
                    .. overflows ? Overflow(call) : [],
                    .. AverageRounds(rule.Average, from) ? PrecisionLoss(call) : [],
                    .. Framed(),
                ];
                return Typed(type, because, call);
            }

            case WindowResult.Argument:
            {
                var argument = Expression(call.Parameters[0], rule.AnotherRow ? scope.InAnotherRow() : scope);
                if (argument.Shape is UnknownShape)
                    return argument;

                // One of the values of the type json, which nests as JSON wherever it goes. MIN and MAX of one are refused (8117), and
                // JSON held as text may nest as text (observed:
                // The_window_functions_that_give_a_value_back_give_json_that_nests_as_json).
                if (argument.IsTypeJson is true && argument.IsLiveJson && rule.AnotherRow)
                    return argument.PickedFromRows([.. argument.NullableBecause, .. Framed()]);
                if (argument.IsLiveJson || argument.Shape is not ScalarShape)
                    return NotModelled(call, "a window over a value that is not a scalar, or of the type json, is not modelled.");

                // Refused when the procedure is created (8117; observed: Min_and_max_of_a_bit_are_refused_with_or_without_a_window).
                if (rule.RefusesBit && TypeOf(argument) is { IsBit: true })
                    return NotModelled(call, $"SQL Server refuses {name.ToUpperInvariant()} of bit.");

                // And of xml, which can't be compared (8117; observed over the catalogue sweep, CatalogueSweepGridTests).
                if (rule.RefusesBit && TypeOf(argument) is { } xml && xml.Type == BuiltInType.Xml)
                    return NotModelled(call, $"SQL Server refuses {name.ToUpperInvariant()} of xml.");
                return argument.PickedFromRows([.. argument.NullableBecause, .. Framed()]);
            }

            case WindowResult.Offset:
                return Offset(call, scope, rule);

            default:
            {
                if (call.WithinGroupClause?.OrderByClause.OrderByElements is not [var element])
                    return NotModelled(call, "this window function is not modelled yet.");

                // Ordered by a constant, it is refused when the procedure is created (5308, 5309; observed:
                // Json_value_eomonth_string_agg_and_percentiles_refuse_arguments_they_cannot_read).
                if (LiteralOf(element.Expression) is not null || WorkedConstant.Of(element.Expression, e => summaries.OperandTypes.Of(e, scope.Bound, binder)) is not null)
                    return NotModelled(call, "SQL Server refuses a percentile ordered by a constant.");
                var argument = Expression(element.Expression, scope);
                if (argument.Shape is UnknownShape)
                    return argument;
                if (argument.IsLiveJson || argument.Shape is not ScalarShape)
                    return NotModelled(call, "a percentile of a value that is not a scalar is not modelled.");

                // Ordering needs values that compare, which xml's don't (305; observed over the catalogue sweep, CatalogueSweepGridTests).
                if (TypeOf(argument) is { } xml && xml.Type == BuiltInType.Xml)
                    return NotModelled(call, "SQL Server refuses a percentile ordered by xml, which can't be compared.");
                if (rule.Result == WindowResult.PercentileOfValues)
                    return argument.PickedFromRows(argument.NullableBecause);
                return TypeOf(argument) is { IsNumber: true } or { IsBit: true }
                    ? Typed(ScalarType.Of(BuiltInType.Float), argument.NullableBecause, call)
                    : NotModelled(call, "PERCENTILE_CONT of a value of this type is not modelled.");
            }
        }
    }

    /// <summary>A call with OVER of a function that is no window function inference reads.</summary>
    private Value WindowNotModelled(FunctionCall call) => NotModelled(call, "this window function is not modelled yet.");

    /// <summary>
    /// Whether a window's frame may hold no row: only an explicit frame can, and only one that may leave out the current row,
    /// starting after it or ending before it (<c>ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING</c>). Without a frame, the whole
    /// partition (without ORDER BY) or the rows up to the current one's peers (with it) are read, the current row among them.
    /// </summary>
    private static bool MayBeEmpty(WindowFrameClause? frame)
    {
        if (frame is null)
            return false;
        var startsByCurrent = frame.Top.WindowDelimiterType is WindowDelimiterType.UnboundedPreceding or WindowDelimiterType.ValuePreceding or WindowDelimiterType.CurrentRow;
        var endsByCurrent = frame.Bottom is null
            || frame.Bottom.WindowDelimiterType is WindowDelimiterType.CurrentRow or WindowDelimiterType.ValueFollowing or WindowDelimiterType.UnboundedFollowing;
        return !(startsByCurrent && endsByCurrent);
    }

    /// <summary>
    /// <c>LAG(x [, offset [, default]])</c> and <c>LEAD</c>: x's type. Past the partition's edge it is NULL (<c>window-edge</c>),
    /// unless a default is given, which is converted to x's type: a long string cut, <c>1.9</c> to 1, and an overflow an error,
    /// or NULL under a caller's ANSI_WARNINGS and ARITHABORT off; a decimal rounded to x's fewer places is NULL under
    /// NUMERIC_ROUNDABORT on as well (observed in PrecisionLossObservationTests). A NULL offset is NULL; offset 0 is the row itself (observed:
    /// Lag_and_lead_are_null_past_the_partitions_edge_unless_a_default_is_given_which_is_converted_to_the_columns_type).
    /// Without a default it gives x's values only, so x's facts; with one, which may be outside them, only the type's.
    /// x is read in another row, unless the offset is 0, so what a branch proved of the current row doesn't hold of it; the offset
    /// and the default are read in the current row (observed:
    /// A_branch_proves_nothing_of_the_other_rows_lag_lead_first_value_and_last_value_read). With <c>IGNORE NULLS</c>, offset 0 is
    /// the row itself only where x is proved not NULL there; <c>RESPECT NULLS</c> is the call without a clause.
    /// </summary>
    private Value Offset(FunctionCall call, ReadScope scope, WindowRule rule)
    {
        var parameters = call.Parameters;
        var itself = parameters.Count >= 2 && Strip(parameters[1]) is IntegerLiteral { Value: var n } && n.TrimStart('0').Length == 0;
        var value = Expression(parameters[0], rule.AnotherRow && !itself ? scope.InAnotherRow() : scope);
        if (value.Shape is UnknownShape)
            return value;

        // IGNORE NULLS changes only offset 0: over a NULL it reads on to the nearest row before (LEAD: after) whose value isn't,
        // within the partition, so it is the row itself only where the value is proved not NULL there, and otherwise a value of
        // another row. It never reaches past the edge, so is never the default (observed:
        // Lag_and_lead_ignoring_nulls_at_offset_0_read_on_from_a_null_row_and_never_give_the_default). At any other offset
        // what may be NULL is already: past the edge, NULL or the default as without the clause; and where the row the offset
        // reaches and every one beyond it are NULL, NULL whatever the default, which the value's own reasons say (observed:
        // Lag_and_lead_ignoring_nulls_give_the_default_only_past_the_partitions_edge_and_null_after_rows_of_nulls).
        if (itself && rule.AnotherRow && CallClauses.IgnoresNulls(call) && value.NullableBecause.Count > 0)
        {
            value = Expression(parameters[0], scope.InAnotherRow());
            if (value.Shape is UnknownShape)
                return value;
        }

        // A value of the type json nests as JSON wherever it goes; JSON held as text may nest as text.
        var ofTypeJson = value is { IsLiveJson: true, IsTypeJson: true };
        if (!ofTypeJson && (value.IsLiveJson || value.Shape is not ScalarShape))
            return NotModelled(call, "LAG or LEAD of a value that is not a scalar, or of the type json, is not modelled.");

        EquatableArray<IrNullReason> offsetBecause = [];
        if (parameters.Count >= 2 && !itself)
        {
            var offset = Expression(parameters[1], scope);
            if (offset.Shape is UnknownShape)
                return offset;
            offsetBecause = offset.NullableBecause;
        }

        if (parameters.Count < 3 || IsNullLiteral(parameters[2]))
        {
            EquatableArray<IrNullReason> edge = itself ? [] : [new IrNullReason(IrNullRule.WindowEdge, At(call).ToString())];
            return value.PickedFromRows([.. value.NullableBecause, .. edge, .. offsetBecause]);
        }

        var fallback = Expression(parameters[2], scope);
        if (fallback.Shape is UnknownShape)
            return fallback;
        if (ofTypeJson)
            return OffsetOfTypeJson(call, value, fallback, [.. value.NullableBecause, .. offsetBecause, .. itself ? [] : fallback.NullableBecause], scope);
        if (TypeOf(value) is not { } type)
            return NotModelled(call, "LAG or LEAD of a value of this type is not modelled.");
        var fits = (LiteralOf(parameters[2]) is ({ } literal, var negative) ? Conversions.Fits(literal, type, negative) : null)
            ?? (!fallback.IsLiveJson && OperandOf(fallback, parameters[2]) is { } from && Conversions.Converts(from, type));
        EquatableArray<IrNullReason> because = [.. value.NullableBecause, .. offsetBecause, .. itself ? [] : fallback.NullableBecause];
        if (itself)
            return OfLength(Typed(type, because, call), [value], type, At(call), beside: false);
        return OfLength(Typed(type, NullReasons.Join(because, ConversionReasons(summaries.Session, fallback, parameters[2], type, fits, At(call))), call), [value, fallback], type, At(call), beside: false);
    }

    /// <summary>
    /// <c>LAG(j, n, default)</c> and <c>LEAD</c> of a value of the type <c>json</c>: JSON of what the value and the default hold. A default that
    /// is a string is converted to <c>json</c>, which parses it, so what doesn't parse is an error (13609) under any options and never NULL;
    /// any other the server refuses (observed: The_window_functions_that_give_a_value_back_give_json_that_nests_as_json,
    /// A_text_default_of_lag_and_lead_over_json_is_parsed_or_is_an_error_and_any_other_is_refused).
    /// </summary>
    private Value OffsetOfTypeJson(FunctionCall call, Value value, Value fallback, EquatableArray<IrNullReason> because, ReadScope scope)
    {
        var written = call.Parameters[2];
        if (OfTypeJson(written, fallback, scope) is not true && !fallback.IsLiveJson && StringOf(fallback) is null)
            return NotModelled(call, "SQL Server refuses a default that is neither json nor a string.");
        var (json, content) = JsonContent([(call.Parameters[0], value), (written, fallback)]);
        if (!json && LiteralOf(written) is not null)
            return NotModelled(call, "its default is not JSON, so SQL Server fails wherever it is taken (13609).");
        var held = json && content is not null ? content
            : Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)} is of the type json, and what its default holds is not known.", At(call));
        return value.WithNullableBecause(because) with { Shape = held };
    }
}
