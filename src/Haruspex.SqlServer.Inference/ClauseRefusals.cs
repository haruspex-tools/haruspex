using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of what one clause of a statement says as a whole: how many rows a <c>TOP</c> or an <c>OFFSET</c>
/// takes, what an <c>ORDER BY</c> sorts by, and which columns an <c>INTO</c> or a table variable makes (observed:
/// <c>RefusedClauseObservationTests</c>). <see cref="ExpressionsAtCreate"/> gives it each clause in the scope the server binds it in.
/// </summary>
/// <remarks>
/// A clause is refused after what its expressions are, so each refusal is placed one past the end of the item it is of
/// (<see cref="After"/>), where nothing else can be.
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="reads">The columns its expressions read.</param>
/// <param name="model">The project's, for how names compare and its declared level.</param>
/// <param name="inFunction">Whether the module is a function, which may make no temporary table (2772).</param>
internal sealed class ClauseRefusals(OperandTypes types, Binder binder, ColumnReads reads, DatabaseModel model, bool inFunction)
{
    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);

    // ---- how many rows -----------------------------------------------------------------------------------------------------

    /// <summary>What a <c>TOP</c> takes that isn't a whole number, or a column of its own query.</summary>
    /// <param name="top">The clause, gone through already.</param>
    /// <param name="around">The scope it is read in, which is the one around its query.</param>
    /// <param name="own">The scope of its query; null for a write's, whose columns aren't there for it at all (207).</param>
    /// <param name="found">What is found so far.</param>
    /// <returns>Whether every name in it is there for it, so that a <c>PERCENT</c>'s value is converted, which is another check (<see cref="ConversionRefusals.Percentage"/>).</returns>
    public bool Top(TopRowFilter top, QueryScope around, QueryScope? own, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(top);
        if (OwnColumn(top.Expression, $"TOP {Text(top.Expression)}", own, found) || !AllThere(top.Expression))
            return false;
        if (!top.Percent)
            Whole(top.Expression, $"TOP {Text(top.Expression)}", "1060", around, found);
        return true;
    }

    /// <summary>What an <c>OFFSET</c> and its <c>FETCH</c> take that isn't a whole number, or a column of their own query.</summary>
    /// <param name="offset">The clause, gone through already.</param>
    /// <param name="around">The scope it is read in, which is the one around its query.</param>
    /// <param name="own">The scope of its query; null after a set operation, where no query's columns are there for it (207).</param>
    /// <param name="found">What is found so far.</param>
    public void Offset(OffsetClause offset, QueryScope around, QueryScope? own, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(offset);
        if (offset.FetchExpression is { } fetched && !OwnColumn(fetched, $"FETCH NEXT {Text(fetched)} ROWS", own, found))
            Whole(fetched, $"FETCH NEXT {Text(fetched)} ROWS", "1060", around, found);
        if (offset.OffsetExpression is { } skipped && !OwnColumn(skipped, $"OFFSET {Text(skipped)} ROWS", own, found))
            Whole(skipped, $"OFFSET {Text(skipped)} ROWS", "10743", around, found);
    }

    /// <summary>
    /// Refuses a number of rows that reads a column of its own query, in a subquery of it too. A name that is one of the query around it as well is that one's (observed), so
    /// only one that isn't found there counts.
    /// </summary>
    private bool OwnColumn(ScalarExpression count, string shown, QueryScope? own, List<PlacedRefusal> found)
    {
        if (!observed || own is null)
            return false;
        foreach (var (column, to) in reads.In(count))
        {
            if (to is MissingColumn && ColumnReads.SourceOf(binder.Resolve(column, own)) is { } source && own.Sources.Contains(source))
            {
                found.Add(new PlacedRefusal(count, After(count), new ModuleRefusal(
                    $"{shown} reads {FragmentText.OneLine(column)}, a column of its own query, which SQL Server refuses (error 4115)",
                    "give it one number for the whole query, such as a variable set before it")));
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether every column an expression names is one of a source where it stands: another is an error of its own, whatever type a <c>CAST</c> gives it.</summary>
    private bool AllThere(ScalarExpression expression) => reads.In(expression).All(r => ColumnReads.SourceOf(r.To) is not null);

    private void Whole(ScalarExpression count, string shown, string error, QueryScope around, List<PlacedRefusal> found)
    {
        // An aggregate or a window function may not be here at all (162, 4108), whatever it gives.
        if (!observed || !AllThere(count) || types.Of(count, around, binder) is not { } type || Parts.Of(count) is { Aggregates.Count: > 0 } or { HasWindow: true } || IsWhole(count, type))
        {
            return;
        }

        found.Add(new PlacedRefusal(count, After(count), new ModuleRefusal($"{shown} is given {type.Text}, which SQL Server refuses (error {error})", "give it an `int` or a `bigint`")));
    }

    /// <summary>Whether a number of rows, or of groups, is of a type that holds whole numbers, or may be one the server takes for one.</summary>
    /// <param name="count">The number.</param>
    /// <param name="type">Its type.</param>
    public static bool IsWhole(ScalarExpression count, OperandType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Type?.Type.IsAnyOf(BuiltInType.TinyInt, BuiltInType.SmallInt, BuiltInType.Int, BuiltInType.BigInt) == true
            || (type.Type?.Type.IsAnyOf(BuiltInType.Decimal, BuiltInType.Numeric) == true && !HasFraction(count, type));
    }

    /// <summary>
    /// Whether a <c>decimal</c> is refused: a variable is whatever its scale, but the server takes a constant without a fraction, such as 5000000000, <c>2.</c> or
    /// <c>CEILING(2.5)</c> (observed), so anything else counts only where its scale is known and isn't zero.
    /// </summary>
    private static bool HasFraction(ScalarExpression count, OperandType type) => count switch
    {
        ParenthesisExpression inner => HasFraction(inner.Expression, type),
        VariableReference => true,
        NumericLiteral literal => literal.Value.IndexOf('.', StringComparison.Ordinal) is >= 0 and var point && point < literal.Value.Length - 1,
        ScalarSubquery { QueryExpression: QuerySpecification { SelectElements: [SelectScalarExpression { Expression: { } only }] } } when IsNumber(only) => true,
        _ => type is { Declared: true, Type.Scale: > 0 },
    };

    /// <summary>Whether a value is a literal number, signed or in parentheses: a <c>decimal</c> one is refused in a subquery, 5000000000 too, as the server doesn't work it out there (observed).</summary>
    private static bool IsNumber(ScalarExpression value) => value switch
    {
        ParenthesisExpression inner => IsNumber(inner.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive or UnaryExpressionType.Negative } signed => IsNumber(signed.Expression),
        _ => value is NumericLiteral,
    };

    // ---- what is sorted by -------------------------------------------------------------------------------------------------

    /// <summary>What an item of a query's own <c>ORDER BY</c> sorts by that isn't a column of the query, nor an expression.</summary>
    /// <param name="item">The item.</param>
    /// <param name="query">The query, or a set operation's first, whose select list a position and a name are of.</param>
    /// <param name="combined">Whether the <c>ORDER BY</c> is a set operation's.</param>
    /// <param name="found">What is found so far.</param>
    public void Sorted(ExpressionWithSortOrder item, BoundSpecification query, bool combined, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(query);
        if (!observed || SortConstant.Of(item.Expression) is not { } sorted)
            return;
        var shown = $"ORDER BY {Text(item.Expression)}";
        if (sorted.Kind == SortConstant.Kinds.Variable)
        {
            Add("1008", $"{shown} sorts by a variable", "order by a column, or by a CASE over the variable that gives one");
        }
        else if (sorted.Position is { } position)
        {
            var count = Count(query, binder);
            if (position < 1 || position > count)
                Add("108", $"{shown} names column {position.ToString(CultureInfo.InvariantCulture)} of the select list{(count is 1 ? ", which has 1" : count is { } all ? string.Create(CultureInfo.InvariantCulture, $", which has {all}") : "")}", "order by a column's name, or by its position in the select list");
        }
        else if (sorted.Text is not { } text || (text.Length == 0 && !(combined && Assigns(query))) || NamesNone(query, text))
        {
            Add("408", $"{shown} sorts by a constant", combined ? "order by a column of the first query" : "order by a column, or by (SELECT NULL) where any order will do");
        }

        void Add(string error, string what, string remedy) =>
            found.Add(new PlacedRefusal(item, After(item), new ModuleRefusal($"{what}, which SQL Server refuses (error {error})", remedy)));
    }

    /// <summary>How many columns a select list has, or null where a star in it can't be expanded.</summary>
    /// <param name="query">The query.</param>
    /// <param name="binder">The binder of the module.</param>
    public static int? Count(BoundSpecification query, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(binder);
        var count = 0;
        foreach (var element in query.Query.SelectElements)
        {
            if (element is not SelectStarExpression star)
                count++;
            else if (binder.Star(star, query.Scope) is ExpandedStar { Columns: var columns })
                count += columns.Count;
            else
                return null;
        }

        return count;
    }

    /// <summary>Whether a query assigns to variables, which the server refuses in a set operation before what it is sorted by (10734, observed).</summary>
    private static bool Assigns(BoundSpecification query) => query.Query.SelectElements.Any(e => e is SelectSetVariable);

    /// <summary>Whether a string surely names no column of the select list, as <c>ORDER BY 'a'</c> does where one is named <c>a</c>, and <c>ORDER BY ' '</c> where one has no name; an empty string names none (observed).</summary>
    private bool NamesNone(BoundSpecification query, string text) =>
        Binder.KnownNames(query) is { } names && !Assigns(query)
        && names.All(n => model.Names.Compare((n ?? "").TrimEnd(' '), text.TrimEnd(' ')) == NameMatch.Different);

    // ---- what is made ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A <c>SELECT … INTO</c> with a column without a name. One with a <c>FOR</c> clause is refused for that first (6819, 13602), and one that makes a
    /// temporary table in a function for that (2772).
    /// </summary>
    /// <param name="select">The statement.</param>
    /// <param name="query">Its query.</param>
    /// <param name="found">What is found so far.</param>
    public void Into(SelectStatement select, BoundQuery query, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(select);
        ArgumentNullException.ThrowIfNull(query);
        if (!observed || select.Into is not { } into || ForClauses.Of(query.Syntax) is not null || (inFunction && StatementNames.MakesTemporary(select)) || Binder.KnownNames(query) is not { } names)
            return;
        var unnamed = names.ToList().FindIndex(n => n is null);
        if (unnamed >= 0)
        {
            // Past what the last item of an ORDER BY is refused for.
            found.Add(new PlacedRefusal(query.Syntax, After(select) + 1, new ModuleRefusal(
                string.Create(CultureInfo.InvariantCulture, $"SELECT … INTO {FragmentText.OneLine(into)} has no name for column {unnamed + 1}, which SQL Server refuses (error 1038)"),
                "name it with AS")));
        }
    }

    /// <summary>
    /// A table variable, or the table a function returns, with two columns of one name. The server makes it before it resolves anything the module names, so it
    /// refuses the module for this over a missing table too (observed). A table variable's columns are compared by the server's collation, and those of the table a
    /// function returns by that and the database's: two that either takes for one are refused (observed: <c>NameCollationObservationTests</c>).
    /// </summary>
    /// <param name="shown">What the table is, as a message names it.</param>
    /// <param name="columns">Its columns' names.</param>
    /// <param name="compared">How they are compared: <see cref="NameComparison.Server"/> for a table variable's.</param>
    /// <param name="at">Its declaration; for the one a function returns, which isn't in the body, a fragment that is nowhere in it.</param>
    /// <param name="offset">Where it is checked: before what its columns hold.</param>
    /// <param name="found">What is found so far.</param>
    public void Declared(string shown, IReadOnlyList<string> columns, NameComparison compared, TSqlFragment at, int offset, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(compared);
        for (var i = 1; observed && i < columns.Count; i++)
        {
            if (columns.Take(i).Any(c => compared.Is(c, columns[i])))
            {
                found.Add(new PlacedRefusal(at, offset, new ModuleRefusal($"{shown} names the column {columns[i]} twice, which SQL Server refuses (error 2705)", "give one of the two another name") { OverMissingNames = true }));
                return;
            }
        }
    }

    /// <summary>Where a set operation is combined: past its two queries, and before an <c>ORDER BY</c> of its own.</summary>
    /// <param name="set">The operation.</param>
    public static int Combined(BoundSetOperation set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return End(set.Operation.SecondQueryExpression);
    }

    // ---- where ---------------------------------------------------------------------------------------------------------------

    /// <summary>Where a refusal of a whole item is placed: past anything in it, and before anything after it.</summary>
    /// <param name="item">The item.</param>
    public static int After(TSqlFragment item) => End(item) + 1;

    private static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    private static string Text(TSqlFragment fragment) => FragmentText.OneLine(fragment);
}
