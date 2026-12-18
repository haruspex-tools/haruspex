using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Why SQL Server surely refuses to create a view, function, procedure or trigger as the project writes it: the error it gives and
/// what creates the object instead, each observed (<c>BindingObservationTests.RefusedObjects</c>). Such an object never exists, so
/// what reads it is unknown, and the project is warned of it (decision 0225).
/// </summary>
/// <remarks>
/// <para>
/// Each refusal is a check, tried in the order SQL Server reports them where several apply (observed:
/// <c>Where_several_refusals_apply_the_server_reports_one_first</c>): first a body's own (<see cref="OfBody"/>), then a view's or
/// inline function's columns (<see cref="OfColumns"/>). Another refusal is added as one more check in its place in that order.
/// </para>
/// <para>
/// Only a refusal that is sure is one: a pair of names the collation only may take for one, which the server may create, is not.
/// Its readers are unknown all the same (<see cref="RepeatedCte"/>), with a reason that says it may be refused.
/// </para>
/// </remarks>
/// <param name="Why">What is wrong, ending with the error, such as <c>two of its columns are named id, which SQL Server refuses (error 4506)</c>.</param>
/// <param name="Remedy">What creates the object instead, such as <c>rename one of the two</c>.</param>
public sealed record ModuleRefusal(string Why, string Remedy)
{
    /// <summary>The reason, naming the object, as a warning and every reader of the object give it.</summary>
    /// <param name="name">The object's name.</param>
    /// <param name="kind"><c>view</c>, <c>function</c>, <c>procedure</c> or <c>trigger</c>.</param>
    public string Detail(string name, string kind) => $"{name}: {Why}, so the {kind} cannot be created; {Remedy}.";

    /// <summary>
    /// What refuses a definition whatever kind of object it is: a <c>WITH</c> anywhere in it that surely names a CTE twice (239), after
    /// a <c>RETURN</c> too, since the whole body is compiled at CREATE. Null when nothing does.
    /// </summary>
    /// <remarks>
    /// Inference's own scans for a refused body (<c>Typer.NotCreated</c>, <c>ProcedureCalls.NotCreated</c>) decide what readers of
    /// the object are told; a refusal they learn that is sure belongs here too, as a check after this one, so that the object is
    /// warned of as well.
    /// </remarks>
    /// <param name="definition">A view's query or a module's body.</param>
    /// <param name="names">How the database compares names.</param>
    public static ModuleRefusal? OfBody(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment? definition, NameComparison names) =>
        RepeatedCte.In(definition, names) is { Refused: true } repeated ? new ModuleRefusal(repeated.Why, "rename one of the two") : null;

    /// <summary>
    /// What refuses a view or inline function for its columns, in the order SQL Server checks them: a column list of another length
    /// than the query's columns (8158 when the query has more, 8159 when fewer); a name twice in the column list (8156); two columns
    /// of a name the collation surely takes for one (4506); a column without a name (4511 in a view, 4514 in an inline function).
    /// A column list of the right length names every column, so the query's own names count only where there is none. Null when
    /// none applies, and when the query's names aren't known, so nothing is said of them.
    /// </summary>
    /// <remarks>
    /// Null exactly where <see cref="BoundQuery.Listed"/> lists the columns, given known names (held by
    /// <c>A_view_is_warned_of_exactly_where_its_columns_are_not_listed</c>): this says why that lists none.
    /// </remarks>
    /// <param name="columnList">The view's column list, empty when it has none; always empty for a function.</param>
    /// <param name="queryNames">The query's column names, null for a column without one; null when they aren't known.</param>
    /// <param name="names">How the database compares names.</param>
    /// <param name="view">Whether it is a view, which may have a column list, rather than an inline function, which may not.</param>
    public static ModuleRefusal? OfColumns(IReadOnlyList<string> columnList, EquatableArray<string?>? queryNames, NameComparison names, bool view)
    {
        ArgumentNullException.ThrowIfNull(columnList);
        ArgumentNullException.ThrowIfNull(names);
        if (queryNames is not { } query)
            return null;
        var listed = view ? ", or list the view's columns" : "";
        if (columnList.Count > 0)
        {
            if (columnList.Count != query.Count)
            {
                return new ModuleRefusal(
                    $"its query has {Columns(query.Count)} and its column list names {columnList.Count}, which SQL Server refuses (error {(query.Count > columnList.Count ? 8158 : 8159)})",
                    query.Count == 1 ? "name the query's column in the list" : $"name each of the query's {query.Count} columns in the list");
            }

            return Twice(columnList, names) is { } inList
                ? new ModuleRefusal($"its column list names {inList} twice, which SQL Server refuses (error 8156)", "name each column once")
                : null;
        }

        if (Twice(query, names) is { } twice)
            return new ModuleRefusal($"two of its columns are named {twice}, which SQL Server refuses (error 4506)", $"give one of the two another name with AS{listed}");
        var unnamed = query.ToList().FindIndex(string.IsNullOrEmpty);
        return unnamed >= 0
            ? new ModuleRefusal($"its column {unnamed + 1} has no name, which SQL Server refuses (error {(view ? 4511 : 4514)})", $"name it with AS{listed}")
            : null;
    }

    private static string Columns(int count) => count == 1 ? "1 column" : $"{count} columns";

    /// <summary>
    /// A name as a message shows it: without the trailing spaces SQL Server ignores in it, as <see cref="CommonTables.Repeated"/>
    /// shows a CTE's, and in brackets where what is left starts or ends with white space, which would otherwise not be seen.
    /// </summary>
    private static string Shown(string name)
    {
        var trimmed = name.TrimEnd(' ');
        return trimmed.Length > 0 && !char.IsWhiteSpace(trimmed[0]) && !char.IsWhiteSpace(trimmed[^1]) ? trimmed : $"[{trimmed.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    /// <summary>
    /// The later of the first two names the collation surely takes for one, as SQL Server names it in the error; null when there are none.
    /// </summary>
    private static string? Twice(IReadOnlyList<string?> list, NameComparison names)
    {
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i] is { Length: > 0 } later && list.Take(i).Any(earlier => earlier is { Length: > 0 } && names.Compare(earlier, later) == NameMatch.Same))
                return Shown(later);
        }

        return null;
    }
}
