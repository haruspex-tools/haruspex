using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// PIVOT and UNPIVOT: each a relation over its input, the table source or join written before it. Every rule here is observed
// on SQL Server 2025 RTM-CU10 in PivotObservationTests (the differential tests); the Inference README's "PIVOT and UNPIVOT"
// gives them with the tests' names.
public sealed partial class Binder
{
    /// <summary>
    /// The scope of a <c>PIVOT</c>'s or <c>UNPIVOT</c>'s input: the sources of the table source or join before it, bound as
    /// that FROM would bind them, reading the scope beyond as it would. They are seen by the operator alone: after it only
    /// its alias names a column (observed: The_input_of_pivot_and_unpivot_is_seen_by_the_operator_alone, 4104).
    /// </summary>
    private QueryScope Input(Adding adding, TableReference input)
    {
        var sources = new List<BoundSource>();
        AddSources(new Adding(sources, adding.Parent, adding.Names, adding.Lateral), input, optionalSideOf: null);
        return new QueryScope(adding.Outer, sources, adding.Names);
    }

    /// <summary>
    /// A <c>PIVOT</c>. Its columns are its input's (all of a join's, observed: A_pivot_or_unpivot_after_a_join_reads_the_whole_join)
    /// less the aggregated and the <c>FOR</c> column, in order, then one for each name in its <c>IN</c> list, named as written
    /// between its brackets, <c>[02025]</c> and <c>[ 2025]</c> included (observed: A_pivot_column_is_named_as_its_in_item_is_written).
    /// SQL Server refuses two input columns of one name (8156), two <c>IN</c> names it compares as one (8156: <c>[a]</c> and
    /// <c>[A]</c> under a case-insensitive catalogue, <c>[a]</c> and <c>[a ]</c> under any), and an <c>IN</c> name equal to any
    /// input column's, the aggregated and the <c>FOR</c> column's too (265) (observed: Pivot_refuses_a_name_given_twice). Where the
    /// catalog's collation only may take two of them for one, the operator isn't known (<see cref="PivotTable.Unresolved"/>).
    /// </summary>
    private PivotTable Pivot(Adding adding, PivotedTableReference pivot)
    {
        var input = Input(adding, pivot.TableReference);
        var read = Columns(input.Sources, pivot);
        PivotTable Refuse(string why) => new(pivot, input, read, [], null, null, SqlServerRefuses("PIVOT", pivot.Alias, why), null);
        PivotTable NotKnown(string what, NamePair pair) => new(pivot, input, read, [], null, null, MayRefuse("PIVOT", pivot.Alias, what, pair), null);

        if (read is not ExpandedStar { Columns: var columns })
            return new(pivot, input, read, [], null, null, null, null);
        var repeatedColumns = Repeated(columns.Select(c => c.Name));
        if (repeatedColumns is { IsOne: true } twice)
            return Refuse($"its input has two columns named {twice.Second} (8156).");

        // The grammar allows one value column and a column reference in FOR, nothing else (102).
        if (pivot.ValueColumns is not [var value])
            return Refuse("its aggregate reads more than one column, which SQL Server refuses (102).");
        if (InputColumn(value, input, columns) is not { } aggregated)
            return Refuse($"its aggregate reads {FragmentText.OneLine(value)}, which is not a column of its input (207, or 107 for a qualifier it lacks).");
        if (InputColumn(pivot.PivotColumn, input, columns) is not { } over)
            return Refuse($"its FOR column {FragmentText.OneLine(pivot.PivotColumn)} is not a column of its input (207).");

        List<StarColumn> grouping = [.. columns.Where(c => c != aggregated && c != over)];
        var names = pivot.InColumns.Select(i => i.Value).ToList();
        var repeatedNames = Repeated(names);
        if (repeatedNames is { IsOne: true } repeated)
            return Refuse($"its IN list names {repeated.Second} twice (8156).");
        var clash = Shared(columns.Select(c => c.Name), names);
        if (clash is { IsOne: true } same)
            return Refuse($"its IN list names {same.Second}, which is a column of its input (265).");
        if (repeatedColumns is { } columnPair)
            return NotKnown("two columns of its input", columnPair);
        if (repeatedNames is { } namePair)
            return NotKnown("two names of its IN list", namePair);
        if (clash is { } mayClash)
            return NotKnown("a column of its input and a name of its IN list", mayClash);

        return new(pivot, input, read, [.. grouping], aggregated, over, null, [.. grouping.Select(g => g.Name), .. names]);
    }

    /// <summary>
    /// An <c>UNPIVOT</c>. Its columns are its input's (all of a join's) less those in its <c>IN</c> list, in order, then the value
    /// column and the name column (observed: Unpivot_gives_the_other_columns_then_the_value_then_the_name). SQL Server refuses two
    /// input columns of one name (8156), an <c>IN</c> column that is not the input's (207, or 107 for a qualifier its input doesn't
    /// have), one listed twice (277), and a value or name column named as a kept column (265) or as each other (8156) (observed:
    /// Unpivot_refuses_a_column_it_cannot_find_or_a_name_given_twice).
    /// </summary>
    private UnpivotTable Unpivot(Adding adding, UnpivotedTableReference unpivot)
    {
        var input = Input(adding, unpivot.TableReference);
        var read = Columns(input.Sources, unpivot);
        UnpivotTable Refuse(string why) => new(unpivot, input, read, [], [], SqlServerRefuses("UNPIVOT", unpivot.Alias, why), null);
        UnpivotTable NotKnown(string what, NamePair pair) => new(unpivot, input, read, [], [], MayRefuse("UNPIVOT", unpivot.Alias, what, pair), null);

        if (read is not ExpandedStar { Columns: var columns })
            return new(unpivot, input, read, [], [], null, null);
        var repeatedColumns = Repeated(columns.Select(c => c.Name));
        if (repeatedColumns is { IsOne: true } twice)
            return Refuse($"its input has two columns named {twice.Second} (8156).");

        var listed = new List<StarColumn>();
        foreach (var reference in unpivot.InColumns)
        {
            if (InputColumn(reference, input, columns) is not { } column)
                return Refuse($"its IN list names {FragmentText.OneLine(reference)}, which is not a column of its input (207, or 107 for a qualifier it lacks).");
            if (listed.Contains(column))
                return Refuse($"its IN list names {column.Name} twice (277).");
            listed.Add(column);
        }

        List<StarColumn> kept = [.. columns.Where(c => !listed.Contains(c))];
        var (value, name) = (unpivot.ValueColumn.Value, unpivot.PivotColumn.Value);
        var clash = Shared(kept.Select(c => c.Name), [value, name]);
        if (clash is { IsOne: true } same)
            return Refuse($"its value or name column is named {same.First}, as a column it keeps is (265).");
        var both = Repeated([value, name]);
        if (both is { IsOne: true })
            return Refuse($"its value and name columns are both named {name} (8156).");
        if (repeatedColumns is { } columnPair)
            return NotKnown("two columns of its input", columnPair);
        if (clash is { } mayClash)
            return NotKnown("a column it keeps and its value or name column", mayClash);
        if (both is { } mayBeBoth)
            return NotKnown("its value and name columns", mayBeBoth);

        return new(unpivot, input, read, [.. kept], [.. listed], null, [.. kept.Select(c => c.Name), value, name]);
    }

    /// <summary>The input's column a reference in the operator names, or null when it names none of them.</summary>
    private StarColumn? InputColumn(ColumnReferenceExpression reference, QueryScope input, IEnumerable<StarColumn> columns)
    {
        var resolved = Resolve(reference, input);
        return columns.FirstOrDefault(c => c.Column == resolved);
    }

    /// <summary>A name given twice, or two that may be one; null when every name is surely distinct. A pair surely one is given first.</summary>
    private NamePair? Repeated(IEnumerable<string> names)
    {
        List<string> listed = [.. names];
        return Pair(listed.SelectMany((second, i) => listed.Take(i).Select(first => (first, second))));
    }

    /// <summary>A name of one list that is one of the other's, or may be; null when none may. A pair surely one is given first.</summary>
    private NamePair? Shared(IEnumerable<string> ones, IReadOnlyList<string> others) =>
        Pair(others.SelectMany(second => ones.Select(first => (first, second))));

    /// <summary>The first two that SQL Server takes for one under the catalog's collation, else the first two that it may.</summary>
    private NamePair? Pair(IEnumerable<(string First, string Second)> names)
    {
        NamePair? mayBe = null;
        foreach (var (first, second) in names)
        {
            if (Model.Names.Is(first, second))
                return new NamePair(first, second, IsOne: true);
            if (mayBe is null && Model.Names.May(first, second))
                mayBe = new NamePair(first, second, IsOne: false);
        }

        return mayBe;
    }

    private static string SqlServerRefuses(string operation, Identifier? alias, string why) => $"SQL Server refuses the {operation} {alias?.Value}: {why}";

    private string MayRefuse(string operation, Identifier? alias, string what, NamePair pair) =>
        $"The {operation} {alias?.Value} gives {what} the names {pair.First} and {pair.Second}, which SQL Server refuses if it takes them for one: which depends on how {Model.Names.Describe} compares names, which haruspex doesn't model.";

    /// <summary>Two names that are one, or that may be.</summary>
    private readonly record struct NamePair(string First, string Second, bool IsOne);
}
