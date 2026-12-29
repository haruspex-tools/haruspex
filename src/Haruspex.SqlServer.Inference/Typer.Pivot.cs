using System.Collections.Frozen;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// PIVOT and UNPIVOT, each a relation over its input (Binder.Pivot.cs binds them). README.md in this folder ("PIVOT and UNPIVOT")
// gives the rules, each observed on SQL Server 2025 RTM-CU10 in PivotObservationTests (the differential tests), and
// docs/decisions/0154-pivot-and-unpivot-are-relations-over-their-input.md why they are typed so.
internal sealed partial class Typer
{
    /// <summary>The aggregates a PIVOT is typed with: those whose rule over a group is observed there (PivotObservationTests).</summary>
    private static readonly FrozenSet<BuiltInFunction> PivotAggregates = new[]
    {
        AggregateFunctions.Count, AggregateFunctions.CountBig, AggregateFunctions.Sum, AggregateFunctions.Avg, AggregateFunctions.Min,
        AggregateFunctions.Max, AggregateFunctions.Stdev, AggregateFunctions.StdevP, AggregateFunctions.Var, AggregateFunctions.VarP,
    }.ToFrozenSet();

    /// <summary>
    /// A <c>PIVOT</c>: its input grouped by every column it does not name, as <c>GROUP BY</c> groups, so one row for each distinct
    /// set of their values over every input row (a NULL its own group, and a row whose <c>FOR</c> value matches no <c>IN</c> name,
    /// or is NULL, still making its group), and none over no rows, even with no column to group by (observed:
    /// A_pivot_groups_by_every_column_it_does_not_name_and_returns_no_row_over_no_rows). The grouping columns are read as a star
    /// over the input reads them, so keep their types and facts. Each <c>IN</c> column is the aggregate over its group's rows
    /// whose <c>FOR</c> column holds its value, typed as the aggregate is in a grouped query: <c>SUM</c>, <c>AVG</c>, <c>MIN</c>,
    /// <c>MAX</c> and the statistics are NULL for a group with no such row (<c>empty-aggregate</c>), and <c>COUNT</c> and
    /// <c>COUNT_BIG</c> are 0 there (observed: A_pivot_column_with_no_matching_row_is_null_but_a_count_is_zero). No key is kept:
    /// the grouping columns are one in every row, but haruspex does not record a relation's keys from its grouping.
    /// </summary>
    private LocalRelationValues Pivot(PivotTable pivot, ReadScope scope)
    {
        var syntax = pivot.Syntax;
        var at = At(syntax);
        if (pivot.Unresolved is { } why)
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, why, at));
        var input = Attach(scope.In(pivot.Input)).Operating();
        if (Unread(pivot.Read, input, at) is { } unread)
            return LocalRelationValues.Unknown(unread);
        if (pivot is not { Columns: { } names, Aggregated: not null, For: { } over })
            throw new InvalidOperationException($"The PIVOT {pivot.Name} is neither unresolved nor listed.");

        var aggregate = syntax.AggregateFunctionIdentifier.Identifiers;
        var function = aggregate is [var one] ? BuiltInFunctions.Named(one.Value, FunctionForm.Aggregate) : null;

        // CHECKSUM_AGG is refused, not being invariant to NULLs (406, observed: Pivot_refuses_an_aggregate_that_is_not_invariant_to_nulls).
        if (function == AggregateFunctions.ChecksumAgg)
            return Refuses(pivot.Name, "PIVOT", "CHECKSUM_AGG is not invariant to NULLs (406).", at);

        // Each IN name is converted to the FOR column's type, and one that doesn't convert is refused (8114 and 473, observed:
        // Pivot_refuses_an_in_name_that_does_not_convert_to_the_for_columns_type). Only an integer's conversion is checked here:
        // a query refused for another returns no row, so nothing typed of its rows is false.
        if (Read(over, input, at).Value.Shape is ScalarShape { BuiltIn.Family: TypeFamily.Integer }
            && syntax.InColumns.FirstOrDefault(i => !IsInteger(i.Value)) is { } wrong)
        {
            return Refuses(pivot.Name, "PIVOT", $"its IN name {wrong.Value} is not a value of its FOR column's type (8114, 473).", at);
        }

        var grouping = pivot.Grouping.Select(c => Read(c, input, at)).ToList();
        var call = PivotCall(syntax);
        var cell = function is not null && PivotAggregates.Contains(function)
            ? Expression(call, input)
            : Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{pivot.Name}: {Text(syntax.AggregateFunctionIdentifier)} is an aggregate PIVOT is not typed with yet.", At(syntax.AggregateFunctionIdentifier)));
        var from = Reads(call, input);
        var count = syntax.InColumns.Count;

        return new LocalRelationValues(names, [.. grouping.Select(g => g.Value), .. Enumerable.Repeat(cell, count)], null)
        {
            // With no column to group by, one row over any input and none over none (observed in the same test).
            Rows = grouping.Count == 0 ? IrCardinality.AtMostOne : IrCardinality.Many,
            From = [.. grouping.Select(g => g.From), .. Enumerable.Repeat(from, count)],
            Descriptions = [.. grouping.Select(g => g.Description), .. Enumerable.Repeat<string?>(null, count)],
            NullLiterals = [.. grouping.Select(g => g.IsNullLiteral)],
            Widths = [.. grouping.Select(g => g.Widths), .. Enumerable.Repeat(StringOf(cell) is null ? CharacterWidths.Unknown : WidthsOf(call, input), count)],
        };
    }

    /// <summary>
    /// Whether an <c>IN</c> name converts to an integer as SQL Server converts it: digits, a sign before them, and spaces around
    /// (observed: <c>[02025]</c>, <c>[ 2025]</c> and <c>[+2025]</c> are 2025). Its range is not checked.
    /// </summary>
    private static bool IsInteger(string name)
    {
        var digits = name.Trim(' ').TrimStart('+', '-');
        return digits.Length > 0 && digits.All(char.IsAsciiDigit) && name.Trim(' ').Length - digits.Length <= 1;
    }

    /// <summary>
    /// The aggregate a <c>PIVOT</c> computes, as the call it stands for, <c>agg(value)</c>, placed where its name and argument are
    /// written so that it is located and named as written. The typer reads it as it reads any aggregate.
    /// </summary>
    private static FunctionCall PivotCall(PivotedTableReference pivot)
    {
        var name = pivot.AggregateFunctionIdentifier;
        var argument = pivot.ValueColumns[0];
        var tokens = pivot.ScriptTokenStream;
        var last = argument.LastTokenIndex;
        for (var i = last + 1; tokens is not null && i <= pivot.LastTokenIndex; i++)
        {
            if (tokens[i].TokenType == TSqlTokenType.RightParenthesis)
            {
                last = i;
                break;
            }
        }

        var call = new FunctionCall
        {
            FunctionName = name.Identifiers[^1],
            ScriptTokenStream = tokens,
            FirstTokenIndex = name.FirstTokenIndex,
            LastTokenIndex = last,
        };
        call.Parameters.Add(argument);
        return call;
    }

    /// <summary>
    /// An <c>UNPIVOT</c>: for each input row, a row for each <c>IN</c> column whose value is not NULL, so none for a row whose
    /// every one is (observed: Unpivot_drops_a_null_and_gives_a_row_for_each_other_value). The kept columns are read as a star over
    /// the input reads them. The value column is never null, unless the server may compute one of the <c>IN</c> columns again (observed:
    /// The_value_of_an_unpivot_can_be_null_over_a_marked_clr_function), and holds only what every <c>IN</c> column's value holds (their
    /// join); SQL Server requires them all of one type, its length, precision, scale and collation included, refusing <c>int</c>
    /// beside <c>bigint</c>, <c>varchar(10)</c> beside <c>varchar(20)</c>, <c>decimal</c> beside <c>numeric</c> and two collations
    /// (8167, observed: Unpivot_refuses_columns_of_different_types_even_of_one_family). The name column is
    /// <c>nvarchar(128)</c>, never null, and one of the <c>IN</c> columns' names as the input declares them, whatever their case in
    /// the <c>IN</c> list (observed: Unpivot_names_each_value_by_its_column_as_the_input_declares_it). No key is kept.
    /// The value and the name are masked in every row when any <c>IN</c> column is, and the kept columns only by their own masks
    /// (observed: Unpivot_masks_its_value_and_its_name_when_one_listed_column_is_masked).
    /// </summary>
    private LocalRelationValues Unpivot(UnpivotTable unpivot, ReadScope scope)
    {
        var syntax = unpivot.Syntax;
        var at = At(syntax);
        if (unpivot.Unresolved is { } why)
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, why, at));
        var input = Attach(scope.In(unpivot.Input)).Operating();
        if (Unread(unpivot.Read, input, at) is { } unread)
            return LocalRelationValues.Unknown(unread);
        if (unpivot.Columns is not { } names)
            throw new InvalidOperationException($"The UNPIVOT {unpivot.Name} is neither unresolved nor listed.");

        var kept = unpivot.Kept.Select(c => Read(c, input, at)).ToList();
        var listed = unpivot.Listed.Select(c => Read(c, input, at)).ToList();
        if (Clash(unpivot.Listed, listed) is { } clash)
            return Refuses(unpivot.Name, "UNPIVOT", clash, at);

        var value = ListedValue(unpivot, listed, at);
        var name = NameColumn(unpivot.Listed, at);
        if (listed.Select(c => c.Value.MaskedBy).FirstOrDefault(m => m is not null) is { } by)
            (value, name) = (value.Masked(by, at), name.Masked(by, at));

        return new LocalRelationValues(names, [.. kept.Select(c => c.Value), value, name], null)
        {
            From = [.. kept.Select(c => c.From), [.. listed.SelectMany(c => c.From).Distinct()], []],
            Descriptions = [.. kept.Select(c => c.Description), null, null],
            NullLiterals = [.. kept.Select(c => c.IsNullLiteral), listed.All(c => c.IsNullLiteral)],
            Widths = [.. kept.Select(c => c.Widths), listed.Select(c => c.Widths).Aggregate((all, one) => all.Meet(one)), CharacterWidths.Unknown],
        };
    }

    /// <summary>
    /// Why SQL Server refuses an <c>UNPIVOT</c>'s columns as of different types (8167), when haruspex can tell: two whose types
    /// differ in any argument or name, or two strings of one type whose collations the project gives and which differ. Null when
    /// no two are seen to differ. A collation the project doesn't give (a derived table's string column) is not compared, so a
    /// query the server refuses for it may be typed; it returns no row, so nothing typed of its rows is false.
    /// </summary>
    private string? Clash(EquatableArray<StarColumn> columns, List<RowColumn> read)
    {
        if (read.Any(c => c.Value.Why is not null))
            return null;
        var first = read[0];
        for (var i = 1; i < read.Count; i++)
        {
            if (first.Value.Shape is not ScalarShape a || read[i].Value.Shape is not ScalarShape b || !a.SameType(b))
                return $"the type of column {columns[i].Name} conflicts with the type of the others in its IN list (8167).";
        }

        var collations = columns
            .Select(c => c.Column is TableColumn { Table: var table, Column: var column } ? SchemaRules.EffectiveCollation(model, table, column) : null)
            .OfType<string>()
            .Distinct(NameComparison.Folded)
            .ToList();
        return (first.Value.Shape as ScalarShape)?.BuiltIn?.IsString == true && collations.Count > 1
            ? $"its IN list's columns are of the collations {string.Join(" and ", collations)}, which conflict (8167)."
            : null;
    }

    /// <summary>
    /// The value column of an <c>UNPIVOT</c>: what each of its columns holds, joined, never null, since a NULL makes no row, unless the
    /// server may compute one again after leaving the NULLs out (<see cref="Proved"/>). It is no constant, even over literals, so an
    /// <c>int</c> counts its type's digits (observed:
    /// The_value_of_an_unpivot_counts_its_types_digits_but_a_literal_it_keeps_its_own). Unknown when any is, and for JSON, which is not
    /// observed through it.
    /// </summary>
    private static Value ListedValue(UnpivotTable unpivot, List<RowColumn> read, SourceLocation at)
    {
        var what = $"{unpivot.Name}.{unpivot.Syntax.ValueColumn.Value}";
        if (read.Select(c => c.Value.AsOperand()).FirstOrDefault(v => v.Shape is UnknownShape) is { } unknown)
            return unknown;
        if (read.Any(c => c.Value.IsLiveJson))
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"{what}: JSON through UNPIVOT is not modelled.", at));
        var joined = read.Skip(1).Aggregate(read[0].Value, (a, b) => Value.Join(a, b.Value, at, what));
        return joined.PickedFromRows(Proved(joined.NullableBecause, joined.ComputedAgain));
    }

    /// <summary>The name column of an <c>UNPIVOT</c>: <c>nvarchar(128)</c>, never null, one of its columns' names as declared.</summary>
    private static Value NameColumn(EquatableArray<StarColumn> columns, SourceLocation at)
    {
        var shape = (ScalarShape)SqlTypes.ToConvertedShape(ScalarType.CharacterString(national: true, varying: true, 128), at);
        var set = new IrValueSet(
            [.. columns.Select(c => new IrValue(c.Name, IsString: true))],
            IrValueMatch.Exact,
            [new IrFactSource(IrFactSourceKind.Engine, $"UNPIVOT's name column at {at}")]);
        return new Value(shape.WithFacets(shape.Type.Facets is { } facets ? facets with { Values = set } : new IrFacets(Values: set)), []);
    }

    /// <summary>Why an operator's input can't be read: what a star over it would say.</summary>
    private static UnknownShape? Unread(StarExpansion read, ReadScope input, SourceLocation at) => read switch
    {
        ExpandedStar => null,
        UnlistedStar { Source: var source } => input.Of(source).Why is { } why
            ? why with { At = at }
            : throw new InvalidOperationException($"Binding could not list the columns of {Text(source.Syntax)}, whose values are known."),
        UnexpandedStar { Problem: var problem } => Unknown(problem),
    };

    /// <summary>An operator SQL Server refuses: unknown, saying why.</summary>
    private static LocalRelationValues Refuses(string name, string operation, string why, SourceLocation at) =>
        LocalRelationValues.Unknown(Unsupported(IrUnknownReason.Refused, $"SQL Server refuses the {operation} {name}: {why}", at));
}
