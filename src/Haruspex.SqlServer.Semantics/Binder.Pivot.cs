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
        AddSources(new Adding(sources, adding.Parent, adding.Names, adding.Lateral, scanned: ScanHint.InJoins(input)), input, optionalSideOf: null);
        return new QueryScope(adding.Outer, sources, adding.Names);
    }

    /// <summary>
    /// A <c>PIVOT</c>. Its columns are its input's (all of a join's, observed: A_pivot_or_unpivot_after_a_join_reads_the_whole_join)
    /// less the aggregated and the <c>FOR</c> column, in order, then one for each name in its <c>IN</c> list, named as written
    /// between its brackets, <c>[02025]</c> and <c>[ 2025]</c> included (observed: A_pivot_column_is_named_as_its_in_item_is_written).
    /// SQL Server refuses two input columns of one name (8156), two <c>IN</c> names it compares as one (8156: <c>[a]</c> and
    /// <c>[A]</c> under a case-insensitive catalogue, <c>[a]</c> and <c>[a ]</c> under any), and an <c>IN</c> name equal to any
    /// input column's, the aggregated and the <c>FOR</c> column's too (265) (observed: Pivot_refuses_a_name_given_twice). Names are compared ignoring case here, which under a
    /// case-sensitive catalogue refuses more than the server does and so claims less.
    /// </summary>
    private PivotTable Pivot(Adding adding, PivotedTableReference pivot)
    {
        var input = Input(adding, pivot.TableReference);
        var read = Columns(input.Sources, pivot);
        PivotTable Refuse(string why) => new(pivot, input, read, [], null, null, why, null);

        if (read is not ExpandedStar { Columns: var columns })
            return new(pivot, input, read, [], null, null, null, null);
        if (Repeated(columns.Select(c => c.Name)) is { } twice)
            return Refuse($"its input has two columns named {twice} (8156).");

        // The grammar allows one value column and a column reference in FOR, nothing else (102).
        if (pivot.ValueColumns is not [var value])
            return Refuse("its aggregate reads more than one column, which SQL Server refuses (102).");
        if (InputColumn(value, input, columns) is not { } aggregated)
            return Refuse($"its aggregate reads {FragmentText.OneLine(value)}, which is not a column of its input (207, or 107 for a qualifier it lacks).");
        if (InputColumn(pivot.PivotColumn, input, columns) is not { } over)
            return Refuse($"its FOR column {FragmentText.OneLine(pivot.PivotColumn)} is not a column of its input (207).");

        List<StarColumn> grouping = [.. columns.Where(c => c != aggregated && c != over)];
        var names = pivot.InColumns.Select(i => i.Value).ToList();
        if (Repeated(names) is { } repeated)
            return Refuse($"its IN list names {repeated} twice (8156).");
        if (names.FirstOrDefault(n => columns.Any(c => SameName(c.Name, n))) is { } clash)
            return Refuse($"its IN list names {clash}, which is a column of its input (265).");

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
        UnpivotTable Refuse(string why) => new(unpivot, input, read, [], [], why, null);

        if (read is not ExpandedStar { Columns: var columns })
            return new(unpivot, input, read, [], [], null, null);
        if (Repeated(columns.Select(c => c.Name)) is { } twice)
            return Refuse($"its input has two columns named {twice} (8156).");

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
        if (kept.FirstOrDefault(c => SameName(c.Name, value) || SameName(c.Name, name)) is { } clash)
            return Refuse($"its value or name column is named {clash.Name}, as a column it keeps is (265).");
        if (SameName(value, name))
            return Refuse($"its value and name columns are both named {name} (8156).");

        return new(unpivot, input, read, [.. kept], [.. listed], null, [.. kept.Select(c => c.Name), value, name]);
    }

    /// <summary>The input's column a reference in the operator names, or null when it names none of them.</summary>
    private StarColumn? InputColumn(ColumnReferenceExpression reference, QueryScope input, IEnumerable<StarColumn> columns)
    {
        var resolved = Resolve(reference, input);
        return columns.FirstOrDefault(c => c.Column == resolved);
    }

    /// <summary>A name given twice, compared as <see cref="SameName"/> does; null when every name is distinct.</summary>
    private static string? Repeated(IEnumerable<string> names)
    {
        var seen = new List<string>();
        foreach (var name in names)
        {
            if (seen.Any(s => SameName(s, name)))
                return name;
            seen.Add(name);
        }

        return null;
    }

    /// <summary>
    /// Whether SQL Server may take two column names for one: ignoring case, which a case-insensitive catalogue does, and trailing
    /// spaces, which every comparison of names does (observed: Pivot_refuses_a_name_given_twice).
    /// </summary>
    private static bool SameName(string a, string b) =>
        string.Equals(a.TrimEnd(' '), b.TrimEnd(' '), StringComparison.OrdinalIgnoreCase);
}
