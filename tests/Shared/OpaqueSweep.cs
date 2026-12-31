using System.Globalization;
using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// A value that is not one of the scalars haruspex models, never null, through everything that takes a value: each function,
/// aggregate and window function of <see cref="CatalogueSweep"/>, in each argument, and the operators, expressions and
/// statements that pass a value on. Such a value is JSON, or of a type haruspex has no model of. What reads one may not take
/// it for a value of its own result's type, so an expression over one is unknown and may be null, or typed by a rule that
/// holds whatever the value, unless it gives the value back as it is. Two tests share it: <c>OpaqueSweepTests</c> holds what
/// is claimed, and <c>OpaqueSweepGridTests</c> runs each claim on SQL Server.
/// </summary>
internal static class OpaqueSweep
{
    /// <summary>The table every expression reads, with a column of each such type, never null, and JSON that may be null.</summary>
    public const string Table = """
        CREATE TABLE dbo.g (
            id int NOT NULL PRIMARY KEY, i int NOT NULL, dt date NOT NULL, dt23 datetime2(3) NOT NULL, dto3 datetimeoffset(3) NOT NULL,
            v10 varchar(10) NOT NULL, nv10 nvarchar(10) NOT NULL, bin4 binary(4) NOT NULL,
            j json NOT NULL, c nvarchar(max) NOT NULL, jn json NULL, cn nvarchar(max) NULL,
            tx text NOT NULL, ntx ntext NOT NULL, img image NOT NULL,
            h hierarchyid NOT NULL, sv sql_variant NOT NULL, g geography NOT NULL, gm geometry NOT NULL);
        """;

    /// <summary>Its columns of a type SQL Server 2022 lacks.</summary>
    public static readonly (string Name, string Type)[] JsonColumns = [("j", "json"), ("jn", "json")];

    /// <summary>
    /// The rows of <see cref="Table"/>, one statement each: JSON, one longer than the short string it is cast to,
    /// and text, variants and CLR values that are not JSON.
    /// </summary>
    public static IReadOnlyList<string> Rows { get; } = RowsOf(withJson: true);

    /// <summary><see cref="Rows"/>, or what they are of the table without its columns of the type <c>json</c>, for a server that lacks it.</summary>
    /// <param name="withJson">Whether the table has them.</param>
    public static IReadOnlyList<string> RowsOf(bool withJson) =>
    [
        .. new[]
        {
            ("N'{\"a\":1}'", "'zz'", "'/1/'", "N'zz'", "'POINT(1 2)'"),
            ("N'[1,2]'", "''", "'/'", "5", "'POINT EMPTY'"),
            ("N'[]'", "'7'", "'/1/2/'", "CAST('2020-01-01' AS date)", "'POINT(7 8)'"),
            ("N'[{\"b\":null}]'", "'{'", "'/3/'", "0x01", "'POINT(3 4)'"),
            ("N'{\"a\":\"' + REPLICATE(N'y', 500) + N'\"}'", "REPLICATE('t', 500)", "'/4/'", "N''", "'POINT(5 6)'"),
        }.Select((r, n) =>
            $"INSERT INTO dbo.g VALUES ({n.ToString(CultureInfo.InvariantCulture)}, 1, '2020-01-02', '2020-01-02', '2020-01-02', 'ab', N'ab', 0x01020304, "
            + $"{(withJson ? r.Item1 + ", " : "")}{r.Item1}, {(withJson ? (n % 2 == 0 ? r.Item1 : "NULL") + ", " : "")}{(n % 2 == 0 ? r.Item1 : "NULL")}, {r.Item2}, {r.Item2}, 0x0102, {r.Item3}, {r.Item4}, {r.Item5}, {r.Item5});"),
    ];

    /// <summary>
    /// The operands: JSON of the <c>json</c> type, its text as long as it is and cut short, JSON built or changed here and its
    /// text, each also where it may be null, and a column of each type that is not modelled, with the text of one.
    /// </summary>
    public static readonly string[] Operands =
    [
        "j", "CAST(j AS nvarchar(max))", "CAST(CAST(j AS nvarchar(max)) AS nvarchar(400))", "CAST(j AS varchar(5))",
        "JSON_MODIFY(JSON_QUERY(c), '$.b', 1)", "jn", "JSON_MODIFY(JSON_QUERY(cn), '$.b', N'')", "CAST(jn AS nvarchar(max))", "JSON_OBJECT('k': 1)", "CAST(JSON_OBJECT('k': 1) AS nvarchar(max))",
        "tx", "ntx", "img", "h", "sv", "g", "gm", "CAST(sv AS nvarchar(400))",
    ];

    /// <summary>The aggregates over a group, beside those <see cref="CatalogueSweep.Functions"/> calls.</summary>
    private static readonly string[] Aggregates =
        ["COUNT({0})", "COUNT_BIG({0})", "SUM({0})", "AVG({0})", "MIN({0})", "MAX({0})", "STDEV({0})", "STDEVP({0})", "VAR({0})", "VARP({0})"];

    /// <summary>The expressions that are not calls: operators, conversions, and those that choose a value.</summary>
    public static readonly string[] Expressions =
    [
        "({0})", "-{0}", "+{0}", "~{0}", "{0} + 1", "1 - {0}", "{0} * 2", "{0} / 2", "{0} % 2", "{0} & 1", "{0} + 'x'", "N'[' + {0} + N']'", "{0} || 'x'",
        "{0} COLLATE Latin1_General_BIN2",
        "CAST({0} AS nvarchar(max))", "CAST({0} AS varchar(max))", "CAST({0} AS nvarchar(3))", "CAST({0} AS char(3))", "CAST({0} AS nvarchar)",
        "TRY_CAST({0} AS nvarchar(max))", "TRY_CAST({0} AS nvarchar(3))", "TRY_CONVERT(nvarchar(3), {0})", "CONVERT(nvarchar(max), {0})", "CAST(CAST({0} AS nvarchar(3)) AS nvarchar(max))",
        "CAST({0} AS json)", "TRY_CAST({0} AS json)", "CAST({0} AS varbinary(max))", "CAST({0} AS datetime2)", "CAST({0} AS sql_variant)", "CAST({0} AS xml)",
        "ISNULL({0}, {0})", "ISNULL({0}, 'zz')", "ISNULL(NULLIF(v10, 'ab'), {0})", "COALESCE({0}, 'zz')", "COALESCE(NULLIF(v10, 'ab'), {0})",
        "CASE WHEN id = 1 THEN {0} END", "CASE WHEN id = 1 THEN {0} ELSE {0} END", "CASE WHEN id = 1 THEN {0} ELSE 'zz' END", "CASE WHEN id = 1 THEN 'zz' ELSE {0} END",
        "CASE WHEN id = 1 THEN {0} ELSE NULL END", "CASE id WHEN 1 THEN {0} WHEN 2 THEN NULL ELSE {0} END", "CASE WHEN {0} IS NULL THEN 1 END", "CASE {0} WHEN {0} THEN 1 ELSE 2 END",
        "IIF(id = 1, {0}, 'zz')", "IIF(id = 1, {0}, NULL)", "CHOOSE(id, {0}, 'zz')", "IIF(1 = 1, N'x', {0})", "IIF(1 = 1, {0}, N'x')", "IIF(1 = 2, {0}, N'x')", "CHOOSE(2, {0}, N'x')", "ISNULL(CAST(NULL AS nvarchar(max)), {0})",
        "GREATEST({0}, N'x')", "GREATEST(N'x', {0})", "LEAST({0}, N'x')", "LEAST(N'x', {0})", "GREATEST({0}, {0})", "LEAST({0}, {0})", "FORMAT(1, {0})", "REPLACE(N'xax', N'a', {0})", "CONCAT({0}, NULL)",
        "TRIM({0})", "SUBSTRING({0}, 1, 5)", "STUFF(N'xax', 1, 1, {0})", "LAG({0}, 1, N'x') OVER (ORDER BY id)", "NULLIF({0}, 'zz')", "NULLIF('zz', {0})",
        "(SELECT {0})", "(SELECT {0} WHERE id = 1)", "(SELECT TOP (1) {0} FROM dbo.g AS o ORDER BY o.id)", "(SELECT MAX(x.a) FROM (SELECT {0} AS a) AS x)",
        "(SELECT {0} AS a FOR JSON PATH)", "JSON_QUERY((SELECT {0} AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))",
        "JSON_ARRAY({0}, 1)", "JSON_ARRAY(NULLIF(id, 1), {0} NULL ON NULL)", "JSON_OBJECT('a': {0} ABSENT ON NULL)",
    ];

    /// <summary>The statements that pass a value through a table, a variable or another query to the column <c>e</c>.</summary>
    public static readonly string[] Statements =
    [
        "SELECT e FROM (SELECT {0} AS e FROM dbo.g) AS d",
        "WITH d AS (SELECT {0} AS e FROM dbo.g) SELECT e FROM d",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0})) AS v (e)",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0}), (NULL)) AS v (e)",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0}), ('zz')) AS v (e)",
        "SELECT v.e FROM dbo.g OUTER APPLY (SELECT {0} AS e WHERE id = 1) AS v",
        "SELECT d.e FROM dbo.g AS a LEFT JOIN (SELECT id, {0} AS e FROM dbo.g WHERE id = 1) AS d ON d.id = a.id",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT {0} FROM dbo.g",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT NULL",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT 'zz'",
        "SELECT 'zz' AS e UNION SELECT {0} FROM dbo.g",
        "SELECT {0} AS e FROM dbo.g EXCEPT SELECT 'zz'",
        "SELECT {0} AS e INTO #o FROM dbo.g; SELECT e FROM #o",
        "SELECT {0} AS e INTO #o FROM dbo.g; SELECT LEN(e) AS e FROM #o",
        "DECLARE @t TABLE (e nvarchar(max) NOT NULL); INSERT @t SELECT {0} FROM dbo.g; SELECT e FROM @t",
        "DECLARE @t TABLE (e nvarchar(3) NULL); INSERT @t SELECT {0} FROM dbo.g; SELECT e FROM @t",
        "DECLARE @v nvarchar(max) = (SELECT TOP (1) {0} FROM dbo.g ORDER BY id); SELECT @v AS e",
        "DECLARE @v nvarchar(3); SELECT @v = {0} FROM dbo.g; SELECT @v AS e",
        "DECLARE @v json = (SELECT TOP (1) {0} FROM dbo.g ORDER BY id); SELECT @v AS e",
        "SELECT {0} AS e FROM dbo.g GROUP BY {0}",
        "SELECT u.e FROM (SELECT id, {0} AS a, {0} AS b FROM dbo.g) AS s UNPIVOT (e FOR n IN (a, b)) AS u",
        "SELECT p.[1] AS e FROM (SELECT id, 1 AS k, {0} AS a FROM dbo.g) AS s PIVOT (MAX(a) FOR k IN ([1])) AS p",
    ];

    /// <summary>
    /// The only takers whose result may be claimed to be JSON text: those that give their argument back as it is, or NULL; those
    /// that convert it to <c>json</c>, which refuses anything else; and those that build JSON of it. Anything else changes the text
    /// or may give another value, and most of what does so leaves JSON that no longer parses (<c>UPPER</c> writes <c>TRUE</c>,
    /// <c>LEFT</c> cuts it), so a function not named here claims none.
    /// </summary>
    public static readonly string[] KeepJson =
    [
        // Its argument as it is, or NULL.
        "CHOOSE(id, {0}, {0})",
        "IIF(id > 1, {0}, {0})",
        "NULLIF({0}, {0})",
        "COALESCE({0}, NULL)",
        "({0})",
        "+{0}",
        "{0} COLLATE Latin1_General_BIN2",
        "CAST({0} AS nvarchar(max))",
        "TRY_CAST({0} AS nvarchar(max))",
        "CONVERT(nvarchar(max), {0})",
        "ISNULL({0}, {0})",
        "ISNULL({0}, 'zz')",
        "CASE WHEN id = 1 THEN {0} END",
        "CASE WHEN id = 1 THEN {0} ELSE {0} END",
        "CASE WHEN id = 1 THEN {0} ELSE NULL END",
        "CASE id WHEN 1 THEN {0} WHEN 2 THEN NULL ELSE {0} END",
        "IIF(id = 1, {0}, NULL)",
        "NULLIF({0}, 'zz')",
        "(SELECT {0})",
        "(SELECT {0} WHERE id = 1)",
        "(SELECT TOP (1) {0} FROM dbo.g AS o ORDER BY o.id)",
        "SELECT e FROM (SELECT {0} AS e FROM dbo.g) AS d",
        "WITH d AS (SELECT {0} AS e FROM dbo.g) SELECT e FROM d",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0})) AS v (e)",
        "SELECT v.e FROM dbo.g CROSS APPLY (VALUES ({0}), (NULL)) AS v (e)",
        "SELECT v.e FROM dbo.g OUTER APPLY (SELECT {0} AS e WHERE id = 1) AS v",
        "SELECT d.e FROM dbo.g AS a LEFT JOIN (SELECT id, {0} AS e FROM dbo.g WHERE id = 1) AS d ON d.id = a.id",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT {0} FROM dbo.g",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT NULL",
        "SELECT {0} AS e FROM dbo.g EXCEPT SELECT 'zz'",
        "SELECT {0} AS e INTO #o FROM dbo.g; SELECT e FROM #o",
        "DECLARE @t TABLE (e nvarchar(max) NOT NULL); INSERT @t SELECT {0} FROM dbo.g; SELECT e FROM @t",
        "DECLARE @v nvarchar(max) = (SELECT TOP (1) {0} FROM dbo.g ORDER BY id); SELECT @v AS e",
        "SELECT {0} AS e FROM dbo.g GROUP BY {0}",
        "FIRST_VALUE({0}) OVER (ORDER BY id)",
        "LAST_VALUE({0}) OVER (ORDER BY id)",
        "LAG({0}) OVER (ORDER BY id)",
        "LEAD({0}, 1, {0}) OVER (ORDER BY id)",

        // Converted to json.
        "CAST({0} AS json)",
        "TRY_CAST({0} AS json)",
        "DECLARE @v json = (SELECT TOP (1) {0} FROM dbo.g ORDER BY id); SELECT @v AS e",

        // JSON built of it.
        "JSON_QUERY({0})",
        "JSON_MODIFY({0}, '$.a', 1)",
        "JSON_MODIFY(N'{}', '$.a', {0})",
        "JSON_OBJECT('k': {0})",
        "JSON_ARRAY({0})",
        "JSON_ARRAYAGG({0})",
        "JSON_OBJECTAGG('k': {0})",
        "(SELECT {0} AS a FOR JSON PATH)",
        "JSON_QUERY((SELECT {0} AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))",
        "JSON_ARRAY({0}, 1)",
        "JSON_ARRAY(NULLIF(id, 1), {0} NULL ON NULL)",
        "JSON_OBJECT('a': {0} ABSENT ON NULL)",

        // Text beside a value of the type json, which the server converts to json, or fails.
        "COALESCE({0}, 'zz')",
        "COALESCE(NULLIF(v10, 'ab'), {0})",
        "CASE WHEN id = 1 THEN {0} ELSE 'zz' END",
        "CASE WHEN id = 1 THEN 'zz' ELSE {0} END",
        "IIF(id = 1, {0}, 'zz')",
        "IIF(1 = 1, N'x', {0})",
        "IIF(1 = 1, {0}, N'x')",
        "IIF(1 = 2, {0}, N'x')",
        "CHOOSE(id, {0}, 'zz')",
        "CHOOSE(2, {0}, N'x')",
        "SELECT {0} AS e FROM dbo.g UNION ALL SELECT 'zz'",
    ];

    /// <summary>
    /// The forms of <see cref="KeepJson"/> that give no row over any operand: each always takes its text, which isn't JSON, so converting it
    /// to <c>json</c> is an error (13609).
    /// </summary>
    public static readonly string[] AlwaysAnError = ["IIF(1 = 1, N'x', {0})", "IIF(1 = 2, {0}, N'x')", "CHOOSE(2, {0}, N'x')"];

    /// <summary>What takes the operand, and the operand, with the statement that reads the two as the column <c>e</c>.</summary>
    public sealed record Use(string Taker, string Operand, string Body);

    /// <summary>Everything that takes a value, over each operand, in a stable order.</summary>
    public static IReadOnlyList<Use> Uses { get; } =
    [
        .. CatalogueSweep.Functions.Where(f => f.Contains("{0}", StringComparison.Ordinal))
            .Concat(CatalogueSweep.Windows.Where(f => f.Contains("{0}", StringComparison.Ordinal))).Concat(Aggregates).Concat(Expressions)
            .SelectMany(t => Operands.Select(o => new Use(t, o, $"SELECT {Over(t, o)} AS e FROM dbo.g"))),
        .. Statements.SelectMany(t => Operands.Select(o => new Use(t, o, Over(t, o)))),
    ];

    private static string Over(string taker, string operand) => taker.Replace("{0}", operand, StringComparison.Ordinal);

    /// <summary>What haruspex says of the column <c>e</c> of a use, or that it gives the procedure no such column.</summary>
    /// <param name="Use">The use.</param>
    /// <param name="Field">The column, or null where the result is not one row type with it.</param>
    /// <param name="Unknowns">How many unknowns the procedure's part of the IR lists.</param>
    public sealed record Said(Use Use, IrField? Field, int Unknowns)
    {
        /// <summary>
        /// Whether it says nothing of the value but that it may be null: an unknown says so, and that it is one is listed.
        /// </summary>
        public bool IsNothing => Field is null or { Type: IrUnknownType, Nullable: true };

        /// <summary>The claim, on one line: the type and its facets, or that it is JSON text or unknown, and why it may be null.</summary>
        public string Claim
        {
            get
            {
                var line = new StringBuilder(Field?.Type switch
                {
                    null => "no column",
                    IrJsonText { Content: null } => "json text",
                    IrJsonText => "json text of known content",
                    IrUnknownType => "unknown",
                    IrScalar => new CatalogueSweep.Outcome("", Field with { NullableBecause = [] }, null).ToString()[" -> ".Length..],
                    var other => other.GetType().Name,
                });
                return line.Append(Field is { Nullable: false } ? ", never null" : "").ToString();
            }
        }
    }

    /// <summary>
    /// What haruspex says of each use, inferred as a procedure of its own over <see cref="Table"/>, in the order of
    /// <see cref="Uses"/>.
    /// </summary>
    public static IReadOnlyList<Said> Infer()
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Table);
        for (var n = 0; n < Uses.Count; n++)
            dir.File($"p{n.ToString(CultureInfo.InvariantCulture)}.sql", $"CREATE PROCEDURE dbo.p{n.ToString(CultureInfo.InvariantCulture)} AS\n{Uses[n].Body};\n");

        var project = SqlProject.Load(dir.Path);
        if (project.Diagnostics.Count > 0)
            throw new InvalidOperationException(string.Join("\n", project.Diagnostics));
        var document = project.Infer(project.Procedures).Expected();
        var byNumber = document.Objects.ToDictionary(o => int.Parse(string.Concat(o.Name.Reverse().TakeWhile(char.IsAsciiDigit).Reverse()), CultureInfo.InvariantCulture));
        var unknowns = document.Unknowns.ToLookup(u => u.Object);
        return [.. Uses.Select((use, n) =>
        {
            var field = byNumber[n].Results is [{ Type: IrArray { Items: IrRef row } }] ? document.Types[row.Name].Fields?.SingleOrDefault() : null;
            return new Said(use, field, unknowns[byNumber[n].Id].Count());
        })];
    }
}
