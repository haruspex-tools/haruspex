using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Why SQL Server surely refuses to create a view, function, procedure, trigger, table, type or sequence as the project writes it: the error it gives and
/// what creates the object instead, each observed (<c>RefusedObjectObservationTests</c>). Such an object never exists, so
/// what reads it is unknown, and the project is warned of it (decision 0225).
/// </summary>
/// <remarks>
/// <para>
/// Each refusal is a check, tried in the order SQL Server reports them where several apply (observed:
/// <c>Where_several_refusals_apply_the_server_reports_one_first</c>, <c>Where_several_derived_tables_are_refused_the_server_reports_one_first</c>):
/// first a body's own, a CTE named twice (239) and a CTE, derived table or <c>VALUES</c> list whose columns are not each named once
/// (<see cref="OfDerived"/>, <see cref="OfValues"/>), and a document whose names or <c>FROM</c> it refuses (<see cref="OfJson"/>,
/// <see cref="AutoWithoutTable"/>), in the order <see cref="Binder.Refused(Procedure, Func{SchemaObject, bool}, IReadOnlyList{PlacedRefusal}, IReadOnlySet{TSqlFragment}, IReadOnlySet{TSqlFragment})"/> takes them (decision
/// 0232); then a view's or inline function's columns (<see cref="OfColumns"/>). Another refusal is added as one more check in its
/// place in that order.
/// </para>
/// <para>
/// Only a refusal that is sure is one: a pair of names the collation only may take for one, which the server may create, is not.
/// Its readers are unknown all the same (<see cref="RepeatedCte"/>), with a reason that says it may be refused.
/// </para>
/// </remarks>
/// <param name="Why">What is wrong, ending with the error, such as <c>two of its columns are named id, which SQL Server refuses (error 4506)</c>.</param>
/// <param name="Remedy">What creates the object instead, such as <c>rename one of the two</c>.</param>
public sealed partial record ModuleRefusal(string Why, string Remedy)
{
    /// <summary>
    /// Whether the refusals decision 0234 adds were observed at <paramref name="level"/>: every one SQL Server 2025 has refuses them alike,
    /// so a level that isn't known changes nothing, and at any other nothing is said.
    /// </summary>
    /// <param name="level">A compatibility level, or null when none is known.</param>
    public static bool ObservedAt(int? level) => level is null or (>= 100 and <= 170);

    /// <summary>
    /// Where the statement the refusal is in starts, for a body's own refusal (<see cref="Binder.Refused(Procedure, Func{SchemaObject, bool}, IReadOnlyList{PlacedRefusal}, IReadOnlySet{TSqlFragment}, IReadOnlySet{TSqlFragment})"/>): a module
    /// the server creates all the same, because a name in it waits until it runs, fails when it reaches that statement. Null for
    /// any other refusal.
    /// </summary>
    public SourceLocation? Statement { get; init; }

    /// <summary>Whether it is a <c>WITH</c> that names a CTE twice (239), which a module created all the same fails at.</summary>
    public bool RepeatsCte { get; init; }

    /// <summary>Whether SQL Server refuses the module for it whatever tables and views the module names, there or not: it gives the error before it resolves them.</summary>
    public bool OverMissingNames { get; init; }

    /// <summary>
    /// Whether SQL Server refuses the module for it though a scalar function another statement calls is missing, which has only that statement wait (observed:
    /// <c>A_refused_assignment_is_refused_whether_or_not_a_function_another_statement_calls_is_there</c>). False where its own statement calls one, or a table variable's declaration does,
    /// or a CTE or a <c>MERGE</c> before it does, since one refused there for its arguments is the only error given (observed: <c>A_wrong_call_in_a_cte_or_a_merge_before_a_refused_assignment_is_the_only_error_given</c>).
    /// </summary>
    public bool OverMissingFunctions { get; init; }

    /// <summary>What a reader of the module is told where the server may take its text as it doesn't read, so that nothing need be refused or fail; null for any other refusal.</summary>
    public string? Doubt { get; init; }

    /// <summary>What a module the server creates all the same fails when it reaches: <c>its WITH</c>, or the statement.</summary>
    public string Reached => RepeatsCte ? "its WITH" : $"the statement at {Statement}";

    /// <summary>
    /// The refusal where the server may refuse what it names, a set operation's values, with another error than the one haruspex works out (decision 0305). Another fault of the module is no reason
    /// for this: every number is the one the server gives for what the message names, and not surely the first it gives.
    /// </summary>
    public ModuleRefusal OrAnother() =>
        Why.Contains(AnotherError, StringComparison.Ordinal) ? this : this with { Why = NamedError().Replace(Why, $"(error $1{AnotherError})") };

    private const string AnotherError = ", or another for the same values";

    [GeneratedRegex(@"\(error ([^()]*)\)")]
    private static partial Regex NamedError();

    /// <summary>
    /// What a warning says after <c>error</c> where SQL Server 2022 and 2025 refuse the same thing with different numbers, so that it is right on either: <c>198 on SQL Server 2022, 16907 on 2025</c>
    /// (decision 0298).
    /// </summary>
    /// <param name="on2022">2022's error, or the few it may be, as in <c>102 or 222</c>.</param>
    /// <param name="on2025">2025's error.</param>
    public static string ByVersion(string on2022, int on2025) => string.Create(CultureInfo.InvariantCulture, $"{on2022} on SQL Server 2022, {on2025} on 2025");

    /// <summary>The reason, naming the object, as a warning and every reader of the object give it.</summary>
    /// <param name="name">The object's name, or a query file's path.</param>
    /// <param name="kind"><c>view</c>, <c>function</c>, <c>procedure</c>, <c>trigger</c>, or <c>file</c> for a query file.</param>
    public string Detail(string name, string kind) =>
        kind == "file" ? $"{name}: {Why}, so the file cannot be run; {Remedy}." : $"{name}: {Why}, so the {kind} cannot be created; {Remedy}.";

    /// <summary>
    /// The reason where the refusal isn't sure because the definition also names something that may not exist when it is created (decision 0232).
    /// A view or inline function is refused either way, since the server resolves its names at CREATE (208); any other module may
    /// be created, its names waiting until it runs, and it then fails when it reaches the statement (<see cref="Reached"/>).
    /// </summary>
    /// <param name="name">The object's name, or a query file's path.</param>
    /// <param name="kind"><c>view</c>, <c>function</c>, <c>procedure</c>, or <c>file</c> for a query file.</param>
    /// <param name="resolvedAtCreate">Whether it is a view or inline function, whose names the server resolves at CREATE.</param>
    public string Either(string name, string kind, bool resolvedAtCreate) =>
        Doubt is { } doubt ? $"{name}: {doubt}; {Remedy}."
        : resolvedAtCreate ? $"{name}: {Why}, if it doesn't first refuse a name the project doesn't create; either way the {kind} cannot be created; {Remedy}."
        : kind == "file" ? $"{name}: {Why}, but it also names something that may not exist, so SQL Server either refuses to run the file or fails when it reaches {Reached}; {Remedy}."
        : $"{name}: {Why}, but it also names something that may not exist when it is created, so SQL Server either refuses to create the {kind} or creates it and fails when it reaches {Reached}; {Remedy}.";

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

    /// <summary>
    /// What refuses a module for a <c>FOR JSON</c> query, which gives each column a key: a column without a name (13605), wherever it
    /// stands; then, for <c>PATH</c>, the first column whose name has an empty part (13603) or whose key another column has (13601,
    /// <see cref="JsonPathKeys"/>). <c>AUTO</c> writes a dotted name as one key, and takes a name twice (observed:
    /// <c>A_for_json_value_s_names_are_refused_at_create</c>). Null when none applies.
    /// </summary>
    /// <param name="shown">What the refusal calls the clause (<see cref="ForQuery.Shown"/>).</param>
    /// <param name="keys">Its query's column names, null for a column without one.</param>
    /// <param name="auto">Whether it is <c>FOR JSON AUTO</c>.</param>
    public static ModuleRefusal? OfJson(string shown, IReadOnlyList<string?> keys, bool auto)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(keys);
        var unnamed = keys.ToList().FindIndex(string.IsNullOrEmpty);
        if (unnamed >= 0)
            return new ModuleRefusal($"{shown} has no name for column {unnamed + 1}, which SQL Server refuses (error 13605)", "name it with AS");
        if (auto)
            return null;
        string[] named = [.. keys.OfType<string>()];
        var taken = new JsonPathKeys();
        for (var i = 0; i < named.Length; i++)
        {
            var key = named[i];
            switch (taken.Add(key))
            {
                case JsonPathKey.EmptyPart:
                    return new ModuleRefusal($"{shown} names a column {Shown(key)}, which has an empty part and SQL Server refuses (error 13603)", "write the name without the empty part");
                case JsonPathKey.Taken:
                    return named.Take(i).Contains(key, StringComparer.Ordinal)
                        ? new ModuleRefusal($"{shown} names {Shown(key)} twice, which SQL Server refuses (error 13601)", "give one of the two another name with AS")
                        : new ModuleRefusal($"{shown} can't nest {Shown(key)} beside the columns before it, which SQL Server refuses (error 13601)", "give each column a key of its own, and put the columns of one nested object side by side");
            }
        }

        return null;
    }

    /// <summary>
    /// What refuses a module for a <c>FOR XML AUTO</c> or <c>FOR JSON AUTO</c> whose query reads no table (<see cref="ForQueries.NoTables"/>):
    /// 6800 or 13600.
    /// </summary>
    /// <param name="shown">What the refusal calls the clause (<see cref="ForQuery.Shown"/>).</param>
    /// <param name="xml">Whether it is <c>FOR XML</c>.</param>
    public static ModuleRefusal AutoWithoutTable(string shown, bool xml) =>
        new($"{shown} is AUTO over no table, which SQL Server refuses (error {(xml ? 6800 : 13600)})", $"write it as {(xml ? "RAW or PATH" : "PATH")}, or read a table in its FROM");

    /// <summary>
    /// What refuses a module, as SQL Server parses it, for <c>FOR XML</c> or <c>FOR JSON</c> on a query of a set operation (1086, <see cref="SetOperationFor"/>).
    /// </summary>
    /// <param name="place">What holds the set operation, such as <c>a subquery in it</c>.</param>
    /// <param name="clause"><c>FOR XML</c> or <c>FOR JSON</c>.</param>
    /// <param name="ends">Whether it ends the set operation, so that it was meant for the whole, or is on one query in parentheses, meant for that alone.</param>
    public static ModuleRefusal InSetOperation(string place, string clause, bool ends)
    {
        ArgumentNullException.ThrowIfNull(place);
        return ends
            ? new($"{place} has {clause} after a set operation, which SQL Server refuses (error 1086)", $"put the set operation in a derived table of its own, and {clause} on a query over it")
            : new($"{place} has {clause} on one query of a set operation, which SQL Server refuses (error 1086)", $"select that query's document as a value instead, SELECT (SELECT … {clause} …) AS document");
    }

    /// <summary>What refuses a module, as SQL Server parses it, for a document where rows are taken (6819 for XML, 13602 for JSON, <see cref="Semantics.DocumentForRows"/>).</summary>
    /// <param name="place">What has the clause, such as <c>a cursor's query</c>.</param>
    /// <param name="xml">Whether it is <c>FOR XML</c>.</param>
    public static ModuleRefusal DocumentForRows(string place, bool xml)
    {
        var clause = xml ? "FOR XML" : "FOR JSON";
        return new($"it has {clause} on {place}, which SQL Server refuses (error {(xml ? 6819 : 13602)})", $"remove it, or select the document as a value instead, SELECT (SELECT … {clause} …) AS document");
    }

    /// <summary>What refuses a module, as SQL Server parses it, for a <c>WITH</c> on a <c>SELECT</c> of values alone (422, <see cref="ConstantSelect"/>).</summary>
    /// <param name="name">The first CTE it defines.</param>
    public static ModuleRefusal UnreadCte(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new($"its WITH defines the CTE {Shown(name)} for a SELECT of values alone, which SQL Server refuses (error 422)", "remove the WITH, or read the CTE in the SELECT's FROM");
    }

    /// <summary>What refuses a module, as SQL Server parses it, for a minus before a string or binary literal (<see cref="Semantics.SignedLiteral"/>).</summary>
    /// <param name="text">The sign and what follows it.</param>
    /// <param name="type">The literal's type.</param>
    public static ModuleRefusal SignedLiteral(string text, string type) => new($"{text} has an operand of {type}, which SQL Server refuses (error 403)", "convert it to a number, or write it as one");

    /// <summary>What refuses a module, as SQL Server parses it, for a call by a name in brackets or quotes (<see cref="Semantics.BracketedCall"/>).</summary>
    /// <param name="written">The name as it is written.</param>
    /// <param name="name">The name.</param>
    /// <param name="error">The error the server gives there; null where it may take the name for a column's, and the subquery after it for another statement.</param>
    public static ModuleRefusal BracketedCall(string written, string name, int? error)
    {
        var what = $"it calls {written} by a name in brackets or quotes without a schema, which SQL Server refuses";
        return new(error is { } number ? string.Create(CultureInfo.InvariantCulture, $"{what} (error {number})") : what, $"write {name} without them, or with its schema if it is a function of the project")
        {
            Doubt = error is null ? $"it has {written} before a subquery in parentheses, which SQL Server either refuses or takes for a column and another statement" : null,
        };
    }

    /// <summary>What refuses a module, as SQL Server parses it, for a variable it doesn't declare (<see cref="Semantics.UndeclaredName"/>).</summary>
    /// <param name="name">The variable as it is written.</param>
    /// <param name="isTable">Whether it is read or written as a table, which has an error of its own.</param>
    /// <param name="isLater">Whether the module declares it after that.</param>
    public static ModuleRefusal UndeclaredName(string name, bool isTable, bool isLater) => new(
        $"it uses the {(isTable ? "table variable" : "variable")} {name} {(isLater ? "before the end of its DECLARE" : "without declaring it")}, which SQL Server refuses (error {(isTable ? "1087" : "137")})",
        isLater ? "declare it in a statement before that" : "declare it, or write the name of one it declares");

    /// <summary>What refuses a module for a variable of a type no variable has.</summary>
    /// <param name="name">The variable.</param>
    /// <param name="type">Its type as it is written.</param>
    public static ModuleRefusal LongVariable(string name, string type) =>
        new($"it declares {name} as {type}, a type SQL Server refuses a variable of (error 2739)", "declare it as varchar(max), nvarchar(max) or varbinary(max)");

    /// <summary>What refuses a module, as SQL Server parses it, for a <c>FOR BROWSE</c> (<see cref="BrowseClause"/>).</summary>
    /// <param name="place">What is wrong with where it stands, such as <c>closes a cursor's query</c>.</param>
    /// <param name="error">The error the server gives there.</param>
    public static ModuleRefusal Browse(string place, string error) => new($"its FOR BROWSE {place}, which SQL Server refuses (error {error})", "remove FOR BROWSE");

    /// <summary>What refuses a module, as SQL Server parses it, for a subquery where none may be (<see cref="MisplacedSubquery"/>).</summary>
    /// <param name="clause">What holds it, such as <c>PRINT</c>.</param>
    /// <param name="error">The error the server gives there.</param>
    /// <param name="remedy">What to write instead.</param>
    public static ModuleRefusal Subquery(string clause, int error, string remedy) => new($"its {clause} has a subquery, which SQL Server refuses (error {error})", remedy);

    /// <summary>
    /// What refuses a module for a derived table or CTE, in the order SQL Server checks them (observed:
    /// <c>Where_several_derived_tables_are_refused_the_server_reports_one_first</c>): with a column list, one of another length than
    /// the query's columns (8158 when the query has more, 8159 when fewer), then a name twice in the list (8156); without one, a
    /// column without a name (8155) anywhere before two of a name the collation surely takes for one (8156). Null when none
    /// applies, and when the query's names aren't known. Null exactly where <see cref="BoundQuery.Listed"/> lists the columns,
    /// given known names.
    /// </summary>
    /// <param name="relation"><c>derived table</c> or <c>CTE</c>.</param>
    /// <param name="name">Its name.</param>
    /// <param name="columnList">Its column list, empty when it has none.</param>
    /// <param name="queryNames">Its query's column names, null for a column without one; null when they aren't known.</param>
    /// <param name="names">How the database compares names.</param>
    public static ModuleRefusal? OfDerived(string relation, string name, IReadOnlyList<string> columnList, EquatableArray<string?>? queryNames, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(columnList);
        ArgumentNullException.ThrowIfNull(names);
        if (queryNames is not { } query)
            return null;
        var shown = $"its {relation} {Shown(name)}";
        if (columnList.Count > 0)
            return OfList($"the query of {shown} has {Columns(query.Count)}", query.Count, shown, columnList, names);
        var unnamed = query.ToList().FindIndex(string.IsNullOrEmpty);
        if (unnamed >= 0)
            return new ModuleRefusal($"{shown} has no name for column {unnamed + 1}, which SQL Server refuses (error 8155)", $"name it with AS, or list the {relation}'s columns");
        return Twice(query, names, asWritten: true) is { } twice
            ? new ModuleRefusal($"{shown} names {twice} twice, which SQL Server refuses (error 8156)", $"give one of the two another name with AS, or list the {relation}'s columns")
            : null;
    }

    /// <summary>
    /// What refuses a module for a <c>VALUES</c> list in a <c>FROM</c>: rows of different numbers of values (10709); without a column
    /// list, its columns have no names (8155); with one, a list of another length than its rows (8158, 8159), then a name twice in
    /// the list (8156). Null when none applies.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="columnList">Its column list, empty when it has none.</param>
    /// <param name="rows">How many values each row has.</param>
    /// <param name="names">How the database compares names.</param>
    public static ModuleRefusal? OfValues(string name, IReadOnlyList<string> columnList, IReadOnlyList<int> rows, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(columnList);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(names);
        if (rows.Count == 0)
            return null;
        var shown = $"its VALUES list {Shown(name)}";
        if (rows.Any(r => r != rows[0]))
            return new ModuleRefusal($"the rows of {shown} have different numbers of values, which SQL Server refuses (error 10709)", "give every row the same number of values");
        if (columnList.Count == 0)
            return new ModuleRefusal($"{shown} has no name for column 1, which SQL Server refuses (error 8155)", "list the VALUES list's columns");
        return OfList($"the rows of {shown} have {Columns(rows[0])}", rows[0], shown, columnList, names);
    }

    /// <summary>What refuses a column list of a relation with <paramref name="count"/> columns: its length (8158, 8159), then a name twice (8156).</summary>
    private static ModuleRefusal? OfList(string has, int count, string shown, IReadOnlyList<string> columnList, NameComparison names)
    {
        if (columnList.Count != count)
        {
            return new ModuleRefusal(
                $"{has} and its column list names {columnList.Count}, which SQL Server refuses (error {(count > columnList.Count ? 8158 : 8159)})",
                count == 1 ? "name the one column in the list" : $"name each of the {count} columns in the list");
        }

        return Twice(columnList, names, asWritten: true) is { } inList
            ? new ModuleRefusal($"the column list of {shown} names {inList} twice, which SQL Server refuses (error 8156)", "name each column once")
            : null;
    }

    private static string Columns(int count) => count == 1 ? "1 column" : $"{count} columns";

    /// <summary>
    /// A name as a message shows it: without the trailing spaces SQL Server ignores in it, as <see cref="CommonTables.Repeated"/>
    /// shows a CTE's, and in brackets where what is left starts or ends with white space, which would otherwise not be seen.
    /// </summary>
    /// <param name="name">The name.</param>
    public static string Shown(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.TrimEnd(' ');
        return trimmed.Length > 0 && !char.IsWhiteSpace(trimmed[0]) && !char.IsWhiteSpace(trimmed[^1]) ? trimmed : $"[{trimmed.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    /// <summary>
    /// The later of the first two names the collation surely takes for one, as SQL Server names it in the error; null when there are
    /// none. A derived table's, CTE's or <c>VALUES</c> list's 8156 names it as written, its trailing spaces kept
    /// (<paramref name="asWritten"/>; observed: 'B ' for <c>[b]</c> and <c>[B ]</c>, in a select list and a column list alike),
    /// in brackets where it starts or ends with white space; a view's are shown as <see cref="Shown"/> shows them.
    /// </summary>
    private static string? Twice(IReadOnlyList<string?> list, NameComparison names, bool asWritten = false)
    {
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i] is { Length: > 0 } later && list.Take(i).Any(earlier => earlier is { Length: > 0 } && names.Compare(earlier, later) == NameMatch.Same))
            {
                if (!asWritten)
                    return Shown(later);
                return !char.IsWhiteSpace(later[0]) && !char.IsWhiteSpace(later[^1]) ? later : $"[{later.Replace("]", "]]", StringComparison.Ordinal)}]";
            }
        }

        return null;
    }
}
