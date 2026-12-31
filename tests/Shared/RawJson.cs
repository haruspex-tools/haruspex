using System.Globalization;
using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// Procedures that write into JSON a value that is JSON in some rows and other text in others, which SQL Server writes as it is: what
/// the unit tests say haruspex claims, and what the differential tests check against the server.
/// </summary>
internal static class RawJson
{
    /// <summary>
    /// <c>j</c> holds JSON or NULL, <c>s</c> text, <c>bad</c> text that isn't JSON. The table <c>mixed</c> computes a column of
    /// either: a table of its own, since the server reads an expression a table computes as the column, wherever it is written.
    /// <c>typed</c> holds <c>crate</c>'s JSON as the type <c>json</c>.
    /// </summary>
    public const string Table = """
        CREATE TABLE dbo.crate (
            i int NOT NULL PRIMARY KEY, s varchar(100) NOT NULL, j nvarchar(200) NULL, m nvarchar(max) NULL, bad nvarchar(100) NULL);
        CREATE TABLE dbo.mixed (
            i int NOT NULL PRIMARY KEY, n int NOT NULL IDENTITY, z int NULL, e AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END),
            kept AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END) PERSISTED,
            none AS (CAST(NULL AS nvarchar(max))));
        CREATE TABLE dbo.typed (i int NOT NULL PRIMARY KEY, j json NULL);
        """;

    /// <summary>A row of JSON, one of NULL where a fallback matters, and one whose <c>m</c> is over 4000 characters.</summary>
    public static readonly string Rows = RowsOf(withJson: true);

    /// <summary><see cref="Rows"/>, or those of the tables without the column of the type <c>json</c>, for a server that lacks it.</summary>
    /// <param name="withJson">Whether <c>typed</c> has it.</param>
    public static string RowsOf(bool withJson) => $$"""
        INSERT dbo.crate (i, s, j, m, bad) VALUES
            (1, 'abc', N'{"k":"q"}', N'[2]', N'[1]x'),
            (2, 'd e', NULL, N'["{{new string('y', 6000)}}"]', N'{"k":abc}'),
            (3, 'f', N'[1]', NULL, N'[1]');
        INSERT dbo.mixed (i) VALUES (1), (2);
        INSERT dbo.typed (i{{(withJson ? ", j" : "")}}) SELECT c.i{{(withJson ? ", c.j" : "")}} FROM dbo.crate AS c;
        """;

    private const string View = "CREATE VIEW dbo.mixes AS SELECT c.i, ISNULL(JSON_QUERY(c.j), 'abc') AS e FROM dbo.crate AS c;";

    private const string Function = "CREATE FUNCTION dbo.mixed_rows() RETURNS TABLE AS RETURN (SELECT c.i, ISNULL(JSON_QUERY(c.j), 'abc') AS e FROM dbo.crate AS c);";

    private const string Scalar = "CREATE FUNCTION dbo.mixed_text(@i int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT ISNULL(JSON_QUERY(c.j), 'abc') FROM dbo.crate AS c WHERE c.i = @i) END;";

    private const string TableType = "CREATE TYPE dbo.boxes AS TABLE (i int, e AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END));";

    /// <summary>The objects the forms read, each a batch.</summary>
    public static readonly IReadOnlyList<string> Objects = [View, Function, Scalar, TableType];

    /// <summary>Objects the forms read that are on the server and not in the project, which can't say what they hold.</summary>
    public static readonly IReadOnlyList<string> Unseen =
    [
        "CREATE VIEW dbo.unseen AS SELECT c.i, ISNULL(JSON_QUERY(c.j), 'abc') AS e FROM dbo.crate AS c;",
        "CREATE FUNCTION dbo.unseen_rows() RETURNS TABLE AS RETURN (SELECT c.i, ISNULL(JSON_QUERY(c.j), 'abc') AS e FROM dbo.crate AS c);",
    ];

    private const string From = "FROM dbo.crate AS c";

    private const string Mixed = "ISNULL(JSON_QUERY(c.j), 'abc')";

    /// <summary>
    /// Each form's body, by name; its one column is <c>v</c>, but for one whose name starts with <c>top_</c>, whose result is a document. One
    /// whose name ends in <c>_kept</c> is JSON in every row, and so is one that ends in <c>_cautious</c>, though haruspex doesn't claim it. One
    /// whose name ends in <c>_from_</c> and a compatibility level returns a document that isn't from that level, and any other at every level.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Forms = new Dictionary<string, string>
    {
        // Each writer.
        ["object"] = $"SELECT JSON_OBJECT('a': {Mixed}) AS v {From}",
        ["array"] = $"SELECT JSON_ARRAY(1, {Mixed}) AS v {From}",
        ["array_nulls"] = $"SELECT JSON_ARRAY({Mixed} NULL ON NULL) AS v {From}",
        ["array_aggregate"] = $"SELECT JSON_ARRAYAGG({Mixed}) AS v {From}",
        ["object_aggregate"] = $"SELECT JSON_OBJECTAGG(c.s: {Mixed}) AS v {From}",
        ["for_json"] = $"SELECT (SELECT {Mixed} AS a FOR JSON PATH) AS v {From}",
        ["for_json_unwrapped"] = $"SELECT (SELECT {Mixed} AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS v {From}",
        ["top_path"] = $"SELECT {Mixed} AS a {From} FOR JSON PATH",
        ["top_auto"] = $"SELECT {Mixed} AS a {From} FOR JSON AUTO",
        ["top_root"] = $"SELECT {Mixed} AS [a.b] {From} FOR JSON PATH, ROOT('r')",

        // A statement's own FOR JSON of columns that can't be listed.
        ["top_unseen"] = "SELECT * FROM dbo.unseen FOR JSON PATH",
        ["top_unseen_auto"] = "SELECT u.* FROM dbo.unseen AS u FOR JSON AUTO, ROOT('r')",
        ["top_unseen_unwrapped"] = "SELECT * FROM dbo.unseen AS u WHERE u.i = 2 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER",
        ["top_unseen_derived"] = "SELECT q.* FROM (SELECT * FROM dbo.unseen) AS q FOR JSON PATH",
        ["top_unseen_function"] = "SELECT * FROM dbo.unseen_rows() FOR JSON PATH",
        ["top_unseen_beside"] = $"SELECT c.s, u.* {From} JOIN dbo.unseen AS u ON u.i = c.i FOR JSON PATH",

        // Each expression that mixes them.
        ["case"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN 'abc' ELSE JSON_QUERY(c.j) END) AS v {From}",
        ["case_simple"] = $"SELECT JSON_OBJECT('a': CASE c.i WHEN 1 THEN c.s WHEN 3 THEN JSON_QUERY(c.j) END) AS v {From}",
        ["iif"] = $"SELECT JSON_OBJECT('a': IIF(c.i = 3, JSON_QUERY(c.j), c.s)) AS v {From}",
        ["choose"] = $"SELECT JSON_OBJECT('a': CHOOSE(c.i, 'abc', JSON_QUERY(c.j), JSON_QUERY(c.j))) AS v {From}",
        ["coalesce"] = $"SELECT JSON_OBJECT('a': COALESCE(JSON_QUERY(c.j), 'abc')) AS v {From}",
        ["least"] = $"SELECT JSON_OBJECT('a': LEAST(JSON_QUERY(c.j), 'abc')) AS v {From}",
        ["greatest"] = $"SELECT JSON_OBJECT('a': GREATEST(JSON_QUERY(c.j), 'zbc')) AS v {From}",
        ["greatest_text_first"] = $"SELECT JSON_OBJECT('a': GREATEST('zbc', JSON_QUERY(c.j))) AS v {From}",
        ["lag"] = $"SELECT JSON_OBJECT('a': LAG(JSON_QUERY(c.j), 1, 'abc') OVER (ORDER BY c.i)) AS v {From}",
        ["lead"] = $"SELECT JSON_OBJECT('a': LEAD(JSON_QUERY(c.j), 1, 'abc') OVER (ORDER BY c.i)) AS v {From}",
        ["cast"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(JSON_QUERY(c.m) AS nvarchar(max)), 'abc')) AS v {From}",
        ["collate"] = $"SELECT JSON_OBJECT('a': {Mixed} COLLATE Latin1_General_100_CI_AS) AS v {From}",
        ["nested"] = $"SELECT JSON_OBJECT('a': JSON_ARRAY({Mixed})) AS v {From}",
        ["nested_case"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i < 3 THEN IIF(c.i = 1, c.s, JSON_QUERY(c.j)) ELSE JSON_QUERY(c.j) END) AS v {From}",
        ["for_json_beside_text"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN 'abc' ELSE (SELECT 1 AS k FOR JSON PATH) END) AS v {From}",

        // A plus sign, which the server drops.
        ["plus"] = $"SELECT JSON_OBJECT('a': +{Mixed}) AS v {From}",
        ["plus_twice"] = $"SELECT JSON_ARRAY(+ +({Mixed})) AS v {From}",
        ["plus_case"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i < 9 THEN +{Mixed} END) AS v {From}",
        ["plus_isnull"] = $"SELECT JSON_OBJECT('a': ISNULL(+JSON_QUERY(c.j), 'abc')) AS v {From}",
        ["plus_for_json"] = $"SELECT (SELECT +{Mixed} AS a FOR JSON PATH) AS v {From}",
        ["plus_modify"] = $"SELECT JSON_MODIFY(N'{{}}', '$.a', +{Mixed}) AS v {From}",

        // An ISNULL whose first argument the server folds to NULL is its second, where both have one type.
        ["isnull_null"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(NULL AS nvarchar(4000)), {Mixed})) AS v {From}",
        ["isnull_null_convert"] = $"SELECT JSON_ARRAY(ISNULL(CONVERT(nvarchar(4000), NULL), {Mixed})) AS v {From}",
        ["isnull_null_max"] = $"SELECT JSON_MODIFY(N'{{}}', '$.a', ISNULL(CAST(NULL AS nvarchar(max)), ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From}",
        ["isnull_null_case"] = $"SELECT JSON_OBJECT('a': ISNULL(CASE WHEN 1 = 0 THEN c.m END, ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From}",
        ["isnull_null_subquery_from_140"] = $"SELECT JSON_OBJECT('a': ISNULL((SELECT d.m FROM dbo.crate AS d WHERE 1 = 0), ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From}",
        ["isnull_null_variable"] = $"DECLARE @v nvarchar(4000); SELECT JSON_OBJECT('a': ISNULL(@v, {Mixed})) AS v {From} OPTION (RECOMPILE)",
        ["isnull_null_choose_from_150"] = $"SELECT JSON_OBJECT('a': ISNULL(CHOOSE(5, c.m, c.m), ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From}",
        ["isnull_null_outer_join_from_140"] = $"SELECT JSON_OBJECT('a': ISNULL(d.m, ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From} LEFT JOIN dbo.crate AS d ON 1 = 0",
        ["isnull_null_unmatched_from_170"] = $"SELECT JSON_OBJECT('a': ISNULL(d.m, ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From} LEFT JOIN dbo.crate AS d ON d.i = c.i + 9 WHERE d.i IS NULL",
        ["isnull_null_nested"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 3 THEN ISNULL(CAST(NULL AS nvarchar(4000)), CAST(c.s AS nvarchar(4000))) ELSE ISNULL(CAST(NULL AS nvarchar(4000)), {Mixed}) END) AS v {From}",

        // A fallback cut to the type of JSON_QUERY's, nvarchar(4000).
        ["isnull_cut"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), JSON_QUERY(c.m))) AS v {From}",

        ["isnull_literal_cut"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), N'[\"{new string('y', 5000)}\"]')) AS v {From}",

        // JSON cut by a conversion, which is text until a CASE takes it for JSON.
        ["cast_cut"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 2 THEN CAST(JSON_QUERY(c.m) AS nvarchar(4000)) ELSE JSON_QUERY(c.j) END) AS v {From}",

        // Each place the value passes through.
        ["parenthesis"] = $"SELECT JSON_OBJECT('a': (({Mixed}))) AS v {From}",
        ["subquery"] = $"SELECT JSON_OBJECT('a': (SELECT {Mixed})) AS v {From}",
        ["derived"] = $"SELECT JSON_OBJECT('a': q.e) AS v FROM (SELECT {Mixed} AS e {From}) AS q",
        ["derived_least"] = $"SELECT JSON_OBJECT('a': LEAST(q.e, 'zbc')) AS v FROM (SELECT {Mixed} AS e {From}) AS q",
        ["subquery_least"] = $"WITH q AS (SELECT {Mixed} AS s {From} WHERE c.i = 2) SELECT JSON_OBJECT('a': LEAST((SELECT c.s FROM q AS c), 'zbc')) AS v {From}",
        ["cte"] = $"WITH q AS (SELECT {Mixed} AS e {From}) SELECT JSON_OBJECT('a': q.e) AS v FROM q",
        ["view"] = "SELECT JSON_OBJECT('a': q.e) AS v FROM dbo.mixes AS q",
        ["function"] = "SELECT JSON_OBJECT('a': q.e) AS v FROM dbo.mixed_rows() AS q",
        ["apply"] = $"SELECT JSON_OBJECT('a': q.e) AS v {From} CROSS APPLY (SELECT {Mixed} AS e) AS q",
        ["computed"] = "SELECT (SELECT t.e AS a FOR JSON PATH) AS v FROM dbo.mixed AS t",
        ["computed_persisted"] = "SELECT (SELECT t.kept AS a FOR JSON PATH) AS v FROM dbo.mixed AS t",
        ["computed_temporary"] = "CREATE TABLE #b (i int, e AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END)); INSERT #b (i) VALUES (1), (2); SELECT (SELECT b.e AS a FOR JSON PATH) AS v FROM #b AS b",
        ["computed_temporary_persisted"] = "CREATE TABLE #b (i int NOT NULL, e AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END) PERSISTED); INSERT #b (i) VALUES (1), (2); SELECT (SELECT b.e AS a FOR JSON PATH) AS v FROM #b AS b",
        ["computed_variable"] = "DECLARE @b TABLE (i int, e AS (CASE WHEN i = 1 THEN 'abc' ELSE JSON_QUERY('[1]') END)); INSERT @b (i) VALUES (1), (2); SELECT (SELECT b.e AS a FOR JSON PATH) AS v FROM @b AS b",
        ["computed_table_type"] = "DECLARE @b dbo.boxes; INSERT @b (i) VALUES (1), (2); SELECT (SELECT b.e AS a FOR JSON PATH) AS v FROM @b AS b",
        ["computed_output"] = "UPDATE t SET z = 1 OUTPUT JSON_OBJECT('a': CASE WHEN inserted.i > 0 THEN inserted.kept END) AS v FROM dbo.mixed AS t",
        ["openjson"] = $"SELECT JSON_OBJECT('a': ISNULL(o.k, 'abc')) AS v {From} CROSS APPLY OPENJSON(c.j) WITH (k nvarchar(max) '$.z' AS JSON) AS o",
        ["output"] = $"UPDATE c SET s = c.s OUTPUT JSON_OBJECT('a': ISNULL(JSON_QUERY(inserted.j), 'abc')) AS v {From}",
        ["output_derived"] = $"UPDATE c SET s = c.s OUTPUT JSON_OBJECT('a': q.e) AS v {From} JOIN (SELECT c.i, {Mixed} AS e {From}) AS q ON q.i = c.i",
        ["merge_output"] = $"DECLARE @t TABLE (i int); MERGE @t AS t USING (SELECT c.i, {Mixed} AS e {From}) AS q ON t.i = q.i WHEN NOT MATCHED THEN INSERT (i) VALUES (q.i) OUTPUT JSON_OBJECT('a': q.e) AS v;",

        // Values that meet, some of them JSON.
        ["values"] = $"SELECT JSON_OBJECT('a': q.e) AS v {From} CROSS APPLY (VALUES (c.s), (JSON_QUERY(c.j))) AS q (e)",
        ["values_json_first"] = $"SELECT JSON_OBJECT('a': q.e) AS v {From} CROSS APPLY (VALUES (JSON_QUERY(c.j)), (c.s)) AS q (e)",
        ["values_mixed"] = $"SELECT JSON_OBJECT('a': q.e) AS v {From} CROSS APPLY (VALUES ({Mixed}), (JSON_QUERY(c.j))) AS q (e)",
        ["union"] = $"SELECT JSON_OBJECT('a': q.e) AS v FROM (SELECT c.s AS e {From} UNION ALL SELECT JSON_QUERY(c.j) {From}) AS q",
        ["union_json_first"] = $"SELECT JSON_OBJECT('a': q.e) AS v FROM (SELECT JSON_QUERY(c.j) AS e {From} UNION ALL SELECT c.s {From}) AS q",
        ["recursive"] = $"WITH q AS (SELECT c.i, {Mixed} AS e {From} UNION ALL SELECT q.i + 10, q.e FROM q WHERE q.i < 10) SELECT JSON_OBJECT('a': q.e) AS v FROM q",
        ["branches"] = $"DECLARE @t TABLE (e nvarchar(max)); IF (SELECT COUNT(*) FROM dbo.crate) = 3 INSERT @t SELECT JSON_OBJECT('a': {Mixed}) {From}; ELSE INSERT @t VALUES (JSON_OBJECT('a': 1)); SELECT t.e AS v FROM @t AS t",

        // JSON_MODIFY changes what its path finds and gives the rest of its text back unread.
        ["modify_text"] = $"SELECT JSON_MODIFY(c.bad, '$.z', 1) AS v {From} WHERE c.i = 1",
        ["modify_text_in_array"] = $"SELECT JSON_MODIFY(c.bad, '$[0].k', 1) AS v {From} WHERE c.i = 2",
        ["modify_text_in_object"] = $"SELECT JSON_OBJECT('a': JSON_MODIFY(c.bad, '$.z', 1)) AS v {From} WHERE c.i = 1",
        ["modify_text_isnull"] = $"SELECT JSON_MODIFY(ISNULL(c.bad, N'{{}}'), '$.z', 1) AS v {From} WHERE c.i = 1",
        ["modify_text_twice"] = $"SELECT JSON_MODIFY(JSON_MODIFY(c.bad, '$.z', 1), '$.y', 1) AS v {From} WHERE c.i = 1",
        ["modify_value"] = $"SELECT JSON_MODIFY(N'{{}}', '$.a', {Mixed}) AS v {From}",
        ["top_modify_text"] = $"SELECT JSON_MODIFY(c.bad, '$.z', 1) AS a {From} WHERE c.i = 1 FOR JSON PATH",

        // What is surely JSON, or surely isn't, though its shape isn't known, leaves the document JSON.
        ["query_kept"] = $"SELECT JSON_OBJECT('a': JSON_QUERY(c.j)) AS v {From}",
        ["query_isnull_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), '[]')) AS v {From}",
        ["query_coalesce_kept"] = $"SELECT JSON_OBJECT('a': COALESCE(JSON_QUERY(c.j), JSON_QUERY(c.m), N'[]')) AS v {From}",
        ["query_case_kept"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN JSON_QUERY(c.j) WHEN c.i = 2 THEN '[]' END) AS v {From}",
        ["query_union_kept"] = $"SELECT JSON_OBJECT('a': q.e) AS v FROM (SELECT JSON_QUERY(c.j) AS e {From} UNION ALL SELECT JSON_QUERY(c.m) {From}) AS q",
        ["query_values_kept"] = $"SELECT JSON_OBJECT('a': q.e) AS v {From} CROSS APPLY (VALUES (JSON_QUERY(c.j)), (JSON_QUERY(c.m)), (NULL)) AS q (e)",
        ["query_text_kept"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN 'abc' ELSE JSON_QUERY(c.j) + '' END) AS v {From}",
        ["query_text_isnull_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j) + '', 'abc')) AS v {From}",
        ["query_text_plus_kept"] = $"SELECT JSON_OBJECT('a': +(JSON_QUERY(c.j) + ''), 'b': +JSON_QUERY(c.j), 'c': + +5) AS v {From}",
        ["isnull_column_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(c.m, ISNULL(JSON_QUERY(c.m), 'abc')), 'b': ISNULL(c.m, JSON_OBJECT('k': 1))) AS v {From}",
        ["isnull_never_null_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(c.s AS nvarchar(4000)), {Mixed})) AS v {From}",
        ["isnull_short_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(NULL AS nvarchar(3999)), {Mixed}), 'b': ISNULL(CAST(NULL AS varchar(max)), ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From}",
        ["isnull_null_text_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(NULL AS nvarchar(4000)), {Mixed} + '')) AS v {From}",
        ["nullif_kept"] = $"SELECT JSON_OBJECT('a': NULLIF(JSON_QUERY(c.j), '[1]')) AS v {From}",
        ["nullif_built_kept"] = $"SELECT (SELECT NULLIF((SELECT c.i AS k FOR JSON PATH), '[]') AS a FOR JSON PATH) AS v {From}",
        ["cast_query_kept"] = $"SELECT JSON_OBJECT('a': CAST(JSON_QUERY(c.m) AS nvarchar(max))) AS v {From}",
        ["cast_case_kept"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 2 THEN CONVERT(nvarchar(max), JSON_QUERY(c.m), 0) ELSE JSON_QUERY(c.j) END) AS v {From}",
        ["value_kept"] = $"SELECT JSON_OBJECT('a': JSON_VALUE(JSON_QUERY(c.j), '$.k'), 'b': LEN(JSON_QUERY(c.j))) AS v {From}",
        ["identity_kept"] = "SELECT (SELECT t.$IDENTITY AS a FOR JSON PATH) AS v FROM dbo.mixed AS t",
        ["modify_query_kept"] = $"SELECT JSON_MODIFY(JSON_QUERY(c.j), '$.z', 1) AS v {From}",
        ["modify_query_isnull_kept"] = $"SELECT JSON_MODIFY(ISNULL(JSON_QUERY(c.j), '{{}}'), '$.z', c.s) AS v {From}",
        ["modify_query_twice_kept"] = $"SELECT JSON_OBJECT('a': JSON_MODIFY(JSON_MODIFY(JSON_QUERY(c.j), '$.z', 1), '$.y', JSON_QUERY(c.m))) AS v {From}",
        ["modify_literal_kept"] = $"SELECT JSON_MODIFY(N'{{}}', '$.a', JSON_QUERY(c.j)) AS v {From}",
        ["modify_built_kept"] = $"SELECT JSON_MODIFY(JSON_OBJECT('a': c.s), '$.b', {Mixed} + '') AS v {From}",
        ["modify_text_as_value_kept"] = $"SELECT JSON_MODIFY(N'{{}}', '$.a', c.bad) AS v {From}",
        ["object_keys_kept"] = $"SELECT JSON_OBJECT('a': JSON_OBJECT(c.s: JSON_QUERY(c.j))) AS v {From}",
        ["variable_kept"] = $"DECLARE @v nvarchar(max) = (SELECT {Mixed} {From} WHERE c.i = 2); SELECT JSON_OBJECT('a': @v) AS v",
        ["temporary_kept"] = $"SELECT {Mixed} AS e INTO #t {From}; SELECT JSON_OBJECT('a': t.e) AS v FROM #t AS t",
        ["scalar_function_kept"] = $"SELECT JSON_OBJECT('a': dbo.mixed_text(c.i)) AS v {From}",
        ["cursor_kept"] = $"DECLARE @v nvarchar(max); DECLARE q CURSOR LOCAL FOR SELECT {Mixed} {From} WHERE c.i = 2; OPEN q; FETCH NEXT FROM q INTO @v; CLOSE q; DEALLOCATE q; SELECT JSON_OBJECT('a': @v) AS v",

        // JSON to the server, and unknown here: a literal that is a JSON string isn't read as JSON.
        ["query_scalar_cautious"] = $"""SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), '"abc"')) AS v {From}""",

        // JSON to the server, and unknown here: whether the ISNULL is a string or its second argument is for the plan to say.
        ["isnull_null_built_cautious"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(NULL AS nvarchar(max)), JSON_OBJECT('k': 1))) AS v {From}",

        // JSON to the server, and unknown here: it writes a string, though the computed column is always NULL, which was seen of this expression only.
        ["isnull_null_computed_cautious"] = $"SELECT JSON_OBJECT('a': ISNULL(t.none, ISNULL(JSON_QUERY(c.m), 'abc'))) AS v {From} CROSS JOIN dbo.mixed AS t",

        // JSON to the server, and unknown here: the column holds JSON, which nothing says.
        ["modify_column_cautious"] = $"SELECT JSON_MODIFY(c.j, '$.z', 1) AS v {From}",

        // JSON to the server, and unknown here: it writes a sql_variant as a scalar, which no rule says.
        ["variant_cautious"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN CAST(c.s AS sql_variant) ELSE JSON_QUERY(c.j) END) AS v {From}",
        ["variant_isnull_cautious"] = $"SELECT JSON_OBJECT('a': ISNULL(CAST(JSON_QUERY(c.j) AS sql_variant), CAST(c.s AS sql_variant))) AS v {From}",
    };

    /// <summary>The CLR functions <see cref="ClrForms"/> read, each giving back the text it is given.</summary>
    public static readonly IReadOnlyList<string> ClrObjects =
    [
        "CREATE FUNCTION dbo.clr_text(@t nvarchar(4000)) RETURNS nvarchar(max) AS EXTERNAL NAME Shelf.[Values].S_SqlString;",
        "CREATE FUNCTION dbo.clr_rows(@t nvarchar(4000)) RETURNS TABLE (v nvarchar(max)) AS EXTERNAL NAME Shelf.[Values].T_SqlString;",
    ];

    /// <summary>Forms over a CLR function's text, which is a string to SQL Server until <c>json_query</c> reads it; named as <see cref="Forms"/> are.</summary>
    public static readonly IReadOnlyDictionary<string, string> ClrForms = new Dictionary<string, string>
    {
        ["clr_scalar"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(dbo.clr_text(c.j)), 'abc')) AS v {From}",
        ["clr_column"] = $"SELECT JSON_OBJECT('a': ISNULL(JSON_QUERY(r.v), 'abc')) AS v {From} CROSS APPLY dbo.clr_rows(c.j) AS r",
        ["clr_scalar_kept"] = $"SELECT JSON_OBJECT('a': CASE WHEN c.i = 1 THEN dbo.clr_text(c.j) ELSE 'abc' END) AS v {From}",
        ["clr_column_kept"] = $"SELECT JSON_OBJECT('a': ISNULL(r.v, 'abc')) AS v {From} CROSS APPLY dbo.clr_rows(c.j) AS r",
    };

    /// <summary>JSON as SQL Server holds it: as text, as a value of the type <c>json</c>, and such a value already cast to
    /// text.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["text"] = "JSON_QUERY(CAST(c.j AS nvarchar(max)))",
        ["column"] = "t.j",
        ["given"] = "JSON_OBJECT('k': t.j)",
        ["returning"] = "JSON_OBJECT('k': c.i RETURNING json)",
        ["cast"] = "CAST(JSON_OBJECT('k': t.j) AS nvarchar(max))",
    };

    /// <summary>What gives JSON, <c>{0}</c>, in some rows and other text, <c>{1}</c>, in the second.</summary>
    public static readonly IReadOnlyDictionary<string, string> Choices = new Dictionary<string, string>
    {
        ["case"] = "CASE WHEN c.i = 2 THEN {1} ELSE {0} END",
        ["iif"] = "IIF(c.i = 2, {1}, {0})",
        ["choose"] = "CHOOSE(c.i, {0}, {1}, {0})",
        ["coalesce"] = "COALESCE({0}, {1})",
        ["isnull"] = "ISNULL({0}, {1})",
    };

    /// <summary>What may be written of JSON, <c>{0}</c>, to have it as a string: nothing, each half of the advice, and
    /// both.</summary>
    public static readonly IReadOnlyDictionary<string, string> Remedies = new Dictionary<string, string>
    {
        ["none"] = "{0}",
        ["plus"] = "{0} + ''",
        ["cast"] = "CAST({0} AS nvarchar(max))",
        ["both"] = "CAST({0} AS nvarchar(max)) + ''",
    };

    /// <summary>Each choice of each kind of JSON whose second row takes the other text: a constructor is never NULL, so its
    /// fallback is never read.</summary>
    public static IEnumerable<(string Kind, string Choice)> MixedKinds =>
        Kinds.Keys.SelectMany(k => Choices.Keys.Where(c => k is "text" or "column" || c is "case" or "iif" or "choose").Select(c => (k, c)));

    /// <summary>The value a choice gives of a kind of JSON, remedied, beside other text.</summary>
    public static string Beside(string kind, string choice, string remedy, string other = "'abc'") =>
        Choices[choice].Replace("{0}", Remedies[remedy].Replace("{0}", Kinds[kind], StringComparison.Ordinal), StringComparison.Ordinal).Replace("{1}", other, StringComparison.Ordinal);

    /// <summary>The tables <see cref="Kinds"/> read, a row of the first with the same row of the second.</summary>
    public const string Typed = $"{From} JOIN dbo.typed AS t ON t.i = c.i";

    /// <summary>A query that writes a value into a document, a row for each of the table's.</summary>
    public static string Written(string value) => $"SELECT JSON_OBJECT('a': {value}) AS v {Typed} ORDER BY c.i";

    /// <summary>The form as a procedure.</summary>
    public static string Procedure(string form) => $"CREATE PROCEDURE dbo.[{form}] AS\n{(Forms.GetValueOrDefault(form) ?? ClrForms[form]).TrimEnd(';')};";

    /// <summary>Whether every document the form gives is JSON, and haruspex says so.</summary>
    public static bool IsKept(string form) => form.EndsWith("_kept", StringComparison.Ordinal);

    /// <summary>Whether every document the form gives is JSON, though haruspex says it isn't known.</summary>
    public static bool IsCautious(string form) => form.EndsWith("_cautious", StringComparison.Ordinal);

    /// <summary>Whether every document the form gives is JSON at <paramref name="level"/>, whatever haruspex says.</summary>
    public static bool IsJsonAt(string form, int level) =>
        IsKept(form) || IsCautious(form) || (form.LastIndexOf("_from_", StringComparison.Ordinal) is > 0 and var at && level < int.Parse(form.AsSpan(at + "_from_".Length), CultureInfo.InvariantCulture));

    /// <summary>Whether the form's result is a document, not rows.</summary>
    public static bool IsDocument(string form) => form.StartsWith("top_", StringComparison.Ordinal);

    /// <summary>What haruspex infers of a form.</summary>
    public static IrDocument Infer(string form) => InferProcedure(form, Procedure(form));

    /// <summary>What haruspex claims of a procedure that may be no form, since the server can't run it.</summary>
    public static IrDocument InferProcedure(string form, string procedure)
    {
        using var dir = new TempDirectory();
        dir.File("db/crate.sql", Table);
        dir.File("db/objects.sql", string.Join("\nGO\n", ClrForms.ContainsKey(form) ? [.. Objects, .. ClrObjects] : Objects));
        dir.File("db/form.sql", procedure);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"), "Latin1_General_100_CI_AS");
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("{}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        return project.Infer(project.Procedures, config.Expected()).Expected();
    }
}
