using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// Procedures over JSON that may be longer than the type an expression gives it, on a table whose columns are declared to hold JSON:
/// what the unit tests say haruspex claims, and what the differential tests check against the server.
/// </summary>
internal static class LongJson
{
    /// <summary>
    /// <c>long</c> holds up to 8000 characters, <c>wide</c> 4000 national ones, <c>brief</c> 100, <c>whole</c> any number; <c>brief_utf8</c> is
    /// <c>brief</c> in UTF-8, and <c>plain</c> holds any text.
    /// </summary>
    public const string Table = """
        CREATE TABLE dbo.doc (
            i int NOT NULL PRIMARY KEY, long varchar(8000) NOT NULL, wide nvarchar(4000) NULL, brief varchar(100) NULL, other varchar(100) NULL,
            brief_wide nvarchar(100) NULL, brief_utf8 varchar(100) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL, whole varchar(max) NULL, plain varchar(8000) NULL,
            brief_dos varchar(100) COLLATE SQL_Latin1_General_CP850_CI_AS NULL, other_dos varchar(100) COLLATE SQL_Latin1_General_CP850_CI_AS NULL,
            same_dos AS brief_dos);
        CREATE TABLE dbo.slip (v varchar(100) NOT NULL);
        CREATE TABLE dbo.note (brief varchar(100) COLLATE SQL_Latin1_General_CP850_CI_AS NOT NULL);
        """;

    /// <summary>One row whose long column is over 4000 characters and whose others are NULL where a fallback matters, and one of short JSON.</summary>
    public static readonly string Rows = $$"""
        INSERT dbo.doc VALUES
            (1, '{"k":"{{new string('y', 6000)}}"}', NULL, NULL, '{"k":"{{new string('é', 80)}}"}', N'{"k":"a＂b"}', NULL, '{"k":"m"}', 'p', NULL, '{"k":"d"}'),
            (2, '{"k":"s"}', N'{"k":"n"}', '{"k":"n"}', NULL, NULL, '{"k":"q"}', NULL, NULL, '{"k":"d"}', NULL);
        INSERT dbo.slip VALUES ('{"k":"v"}');
        INSERT dbo.note VALUES ('{"k":"t"}');
        """;

    private static readonly string Long = $$"""'{"k":"{{new string('x', 4992)}}"}'""";

    private static readonly string Max = $$"""'{"k":"{{new string('x', 7993)}}"}'""";

    /// <summary>Each form's body, by name; its one column is <c>v</c>. Those whose name ends in <c>_kept</c> are JSON in every row.</summary>
    public static readonly IReadOnlyDictionary<string, string> Forms = new Dictionary<string, string>
    {
        // Beside a national string, none of them of max, a varchar of over 4000 characters is cut.
        ["case_literal"] = $$"""SELECT CASE d.i WHEN 1 THEN {{Long}} ELSE N'{"k":"b"}' END AS v FROM dbo.doc AS d""",
        ["case_column"] = """SELECT CASE WHEN d.i = 1 THEN d.long ELSE N'{"k":"b"}' END AS v FROM dbo.doc AS d""",
        ["iif_column"] = """SELECT IIF(d.i = 1, d.long, N'{"k":"b"}') AS v FROM dbo.doc AS d""",
        ["choose_column"] = """SELECT CHOOSE(d.i, d.long, N'{"k":"b"}') AS v FROM dbo.doc AS d""",
        ["coalesce_literal"] = $"SELECT COALESCE(d.wide, {Long}) AS v FROM dbo.doc AS d",
        ["coalesce_column"] = "SELECT COALESCE(d.wide, d.long) AS v FROM dbo.doc AS d",
        ["values_literal"] = $"SELECT q.a AS v FROM dbo.doc AS d CROSS APPLY (VALUES ({Long}), (d.wide)) AS q (a)",
        ["values_column"] = """SELECT q.a AS v FROM dbo.doc AS d CROSS APPLY (VALUES (d.long), (N'{"k":"b"}')) AS q (a)""",
        ["union_literal"] = $"SELECT {Long} AS v FROM dbo.doc AS d UNION ALL SELECT d.wide FROM dbo.doc AS d",
        ["union_column"] = """SELECT d.long AS v FROM dbo.doc AS d UNION ALL SELECT N'{"k":"b"}'""",
        ["union_step"] = """SELECT d.long AS v FROM dbo.doc AS d UNION SELECT d.wide FROM dbo.doc AS d UNION ALL SELECT d.whole FROM dbo.doc AS d""",
        ["insert_column"] = """DECLARE @t TABLE (a nvarchar(max)); INSERT @t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)), (N'{"k":"b"}'); SELECT t.a AS v FROM @t AS t""",
        ["insert_temporary"] = """CREATE TABLE #t (a nvarchar(max)); INSERT #t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)), (N'{"k":"b"}'); SELECT t.a AS v FROM #t AS t""",
        ["nested"] = """SELECT IIF(d.i = 1, IIF(d.i = 1, d.long, '{"k":"b"}'), N'{"k":"c"}') AS v FROM dbo.doc AS d""",
        ["nested_isnull"] = """SELECT IIF(d.i = 1, ISNULL(NULLIF(d.long, ''), '{"k":"b"}'), N'{"k":"c"}') AS v FROM dbo.doc AS d""",
        ["derived"] = """SELECT IIF(q.i = 1, q.a, N'{"k":"c"}') AS v FROM (SELECT d.i, IIF(d.i = 1, d.long, '{"k":"b"}') AS a FROM dbo.doc AS d) AS q""",
        ["folded"] = $"SELECT CASE WHEN 1 = 1 THEN {Long} ELSE d.wide END AS v FROM dbo.doc AS d",
        ["stored"] = """SELECT IIF(d.i = 1, d.long, N'{"k":"b"}') AS a INTO #t FROM dbo.doc AS d; SELECT t.a AS v FROM #t AS t""",

        // ISNULL converts its second argument to the first's type: its length and its code page.
        ["isnull_literal"] = $"SELECT ISNULL(d.wide, {Long}) AS v FROM dbo.doc AS d",
        ["isnull_national_literal"] = $"SELECT ISNULL(d.wide, N{Long}) AS v FROM dbo.doc AS d",
        ["isnull_column"] = "SELECT ISNULL(d.brief, d.long) AS v FROM dbo.doc AS d",
        // The bare NULL is an argument left too, so the COALESCE isn't folded to the column's 100 characters: it has the 200 of them all.
        ["isnull_coalesce_ends_bare"] = "SELECT ISNULL(COALESCE(CAST(NULL AS varchar(200)), d.brief, NULL), d.long) AS v FROM dbo.doc AS d",
        ["isnull_quote_literal"] = """SELECT ISNULL(d.brief, N'{"k":"a＂b"}') AS v FROM dbo.doc AS d""",
        ["isnull_quote_column"] = "SELECT ISNULL(d.brief, d.brief_wide) AS v FROM dbo.doc AS d",
        ["isnull_utf8"] = "SELECT ISNULL(d.brief_utf8, d.other) AS v FROM dbo.doc AS d",

        // json_query over a string not of max gives nvarchar(4000), which cuts as any national string does.
        ["query_iif"] = "SELECT IIF(d.i = 1, d.long, JSON_QUERY(d.wide)) AS v FROM dbo.doc AS d",
        ["query_literal"] = """SELECT IIF(d.i = 1, d.long, JSON_QUERY('{"k":"b"}')) AS v FROM dbo.doc AS d""",
        ["query_isnull"] = "SELECT ISNULL(JSON_QUERY(d.brief), d.long) AS v FROM dbo.doc AS d",
        ["query_derived"] = "SELECT IIF(q.i = 1, q.long, q.a) AS v FROM (SELECT d.i, d.long, JSON_QUERY(d.wide) AS a FROM dbo.doc AS d) AS q",
        ["query_nested"] = "SELECT IIF(d.i = 1, d.long, IIF(d.i = 2, JSON_QUERY(d.wide), JSON_QUERY(d.brief))) AS v FROM dbo.doc AS d",
        ["query_insert"] = """DECLARE @t TABLE (a nvarchar(max)); INSERT @t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)), (JSON_QUERY(N'{"k":"b"}')); SELECT t.a AS v FROM @t AS t""",
        ["query_step"] = "SELECT JSON_QUERY(d.wide) AS v FROM dbo.doc AS d UNION SELECT d.long FROM dbo.doc AS d UNION ALL SELECT (SELECT 'b' AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) FROM dbo.doc AS d",

        ["query_isnull_iif"] = """SELECT IIF(d.i = 1, d.long, ISNULL(JSON_QUERY(d.wide), '{"k":"b"}')) AS v FROM dbo.doc AS d""",
        ["query_isnull_values"] = """SELECT q.a AS v FROM dbo.doc AS d CROSS APPLY (VALUES (IIF(d.i = 1, d.long, ISNULL(JSON_QUERY(d.wide), '{"k":"b"}')))) AS q(a)""",
        ["query_path"] = "SELECT IIF(d.i = 1, d.long, JSON_QUERY(d.wide, '$')) AS v FROM dbo.doc AS d",
        // Folded to 'p', it is a varchar(100) all the same, since the query's column is of another collation than the column outside it named as it is.
        ["query_folded_inner"] = "SELECT IIF(1 = 1, 'p', (SELECT TOP (1) brief FROM dbo.note)) AS v FROM dbo.doc AS d",
        ["query_folded_star"] = "SELECT IIF(1 = 1, 'p', (SELECT * FROM dbo.note)) AS v FROM dbo.doc AS d",
        ["query_parameter_written"] = "SELECT JSON_OBJECT('a': CASE WHEN d.i = 1 THEN IIF(d.i = 1, @p, d.brief_dos) ELSE JSON_QUERY(d.wide) END) AS v FROM dbo.doc AS d",
        ["query_union"] = "SELECT JSON_QUERY(d.wide) AS v FROM dbo.doc AS d UNION SELECT d.long FROM dbo.doc AS d UNION ALL SELECT JSON_OBJECT('k': 'b') FROM dbo.doc AS d",

        // A json value takes any text whole, and what it holds is data.
        ["json_iif"] = """DECLARE @j json = N'{"k":"b"}'; SELECT IIF(d.i = 1, d.long, @j) AS v FROM dbo.doc AS d""",
        ["json_isnull"] = "DECLARE @j json; SELECT ISNULL(@j, d.long) AS v FROM dbo.doc AS d",
        ["json_query"] = """DECLARE @j json = N'{"k":"b"}'; SELECT IIF(d.i = 1, d.long, JSON_QUERY(@j)) AS v FROM dbo.doc AS d""",
        ["json_cast"] = "SELECT IIF(d.i = 1, d.long, CAST(JSON_QUERY(d.wide) AS json)) AS v FROM dbo.doc AS d",

        // A parameter takes the collation of a column beside it, whose code page lacks the curly quotation mark it holds.
        ["parameter_iif"] = "SELECT IIF(d.i = 1, @p, d.brief_dos) AS v FROM dbo.doc AS d",
        ["parameter_coalesce"] = "SELECT COALESCE(@p, d.brief_dos) AS v FROM dbo.doc AS d",
        ["parameter_choose"] = "SELECT CHOOSE(d.i, @p, d.brief_dos) AS v FROM dbo.doc AS d",
        ["parameter_union"] = "SELECT @p AS v UNION ALL SELECT d.brief_dos FROM dbo.doc AS d",
        ["parameter_union_star"] = "SELECT @p AS v UNION ALL SELECT * FROM dbo.note",
        ["parameter_values"] = "SELECT q.a AS v FROM dbo.doc AS d CROSS APPLY (VALUES (@p), (d.brief_dos)) AS q(a)",
        ["parameter_subquery"] = "SELECT IIF(d.i = 1, (SELECT @p), d.brief_dos) AS v FROM dbo.doc AS d",
        ["parameter_derived"] = "SELECT IIF(q.i = 1, q.a, q.brief_dos) AS v FROM (SELECT d.i, d.brief_dos, @p AS a FROM dbo.doc AS d) AS q",
        // The subquery's column has the name of one in the query around it, which is of the database's collation.
        ["parameter_inner_name"] = "SELECT IIF(d.i = 1, @p, (SELECT TOP (1) brief FROM dbo.note)) AS v FROM dbo.doc AS d",
        ["parameter_inner_alias"] = "SELECT IIF(d.i = 1, @p, (SELECT TOP (1) d.brief FROM dbo.note AS d)) AS v FROM dbo.doc AS d",
        ["parameter_inner_star"] = "SELECT COALESCE(NULLIF((SELECT * FROM dbo.note), (SELECT * FROM dbo.note)), @p) AS v FROM dbo.doc AS d",
        ["parameter_inner_star_iif"] = "SELECT IIF(d.i = 1, @p, (SELECT * FROM dbo.note)) AS v FROM dbo.doc AS d",
        ["parameter_inner_union"] = "SELECT @p AS v UNION ALL SELECT (SELECT n.* FROM dbo.note AS n) FROM dbo.doc AS d",
        ["parameter_inner_isnull"] = "SELECT ISNULL(NULLIF((SELECT * FROM dbo.note), (SELECT * FROM dbo.note)), @p) AS v FROM dbo.doc AS d",
        ["parameter_inner_values"] = "SELECT q.a AS v FROM (VALUES (@p), ((SELECT n.brief FROM dbo.note AS n UNION SELECT n.brief FROM dbo.note AS n))) AS q(a)",
        ["parameter_computed"] = "SELECT IIF(d.i = 1, @p, d.same_dos) AS v FROM dbo.doc AS d",
        ["parameter_isnull"] = "SELECT ISNULL(d.brief_dos, @p) AS v FROM dbo.doc AS d",
        ["parameter_column_kept"] = "SELECT IIF(d.i = 1, @p, d.other) AS v FROM dbo.doc AS d",
        ["parameter_star_kept"] = "SELECT @p AS v UNION ALL SELECT * FROM dbo.slip",
        ["parameter_literal_kept"] = """SELECT IIF(d.i = 1, @p, '{"k":"b"}') AS v FROM dbo.doc AS d""",
        ["dos_columns_kept"] = "SELECT COALESCE(d.brief_dos, d.other_dos) AS v FROM dbo.doc AS d",
        ["dos_union_kept"] = "SELECT d.brief_dos AS v FROM dbo.doc AS d UNION ALL SELECT d.other_dos FROM dbo.doc AS d",
        ["dos_literal_kept"] = """SELECT COALESCE(q.brief_dos, '{"k":"b"}') AS v FROM (SELECT d.brief_dos FROM dbo.doc AS d) AS q""",

        // Nothing is cut or changed.
        ["insert_object_kept"] = "DECLARE @t TABLE (a nvarchar(max)); INSERT @t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)), ((SELECT JSON_OBJECT('k': 'b'))); SELECT t.a AS v FROM @t AS t",
        ["insert_query_kept"] = "DECLARE @t TABLE (a nvarchar(max)); INSERT @t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)), ((SELECT JSON_QUERY(d.whole) FROM dbo.doc AS d WHERE d.i = 1)); SELECT t.a AS v FROM @t AS t",
        ["query_path_whole_kept"] = "SELECT IIF(d.i = 1, d.long, JSON_QUERY(d.whole, '$')) AS v FROM dbo.doc AS d",
        ["query_isnull_whole_kept"] = """SELECT IIF(d.i = 1, d.long, ISNULL(JSON_QUERY(d.whole), '{"k":"b"}')) AS v FROM dbo.doc AS d""",
        ["union_step_long_kept"] = "SELECT JSON_OBJECT('k': 'b') AS v FROM dbo.doc AS d UNION SELECT d.long FROM dbo.doc AS d UNION ALL SELECT d.whole FROM dbo.doc AS d",
        ["case_varchar_kept"] = """SELECT IIF(d.i = 1, d.long, '{"k":"b"}') AS v FROM dbo.doc AS d""",
        ["case_short_kept"] = """SELECT IIF(d.i = 1, d.brief, N'{"k":"b"}') AS v FROM dbo.doc AS d""",
        ["case_max_kept"] = $"SELECT COALESCE(d.wide, {Max}) AS v FROM dbo.doc AS d",
        ["case_national_kept"] = $"SELECT COALESCE(d.wide, N{Long}) AS v FROM dbo.doc AS d",
        ["union_max_kept"] = "SELECT d.long AS v FROM dbo.doc AS d UNION ALL SELECT d.wide FROM dbo.doc AS d UNION ALL SELECT d.whole FROM dbo.doc AS d",
        ["insert_alone_kept"] = """DECLARE @t TABLE (a nvarchar(max)); INSERT @t VALUES ((SELECT d.long FROM dbo.doc AS d WHERE d.i = 1)); INSERT @t VALUES (N'{"k":"b"}'); SELECT t.a AS v FROM @t AS t""",
        ["isnull_long_kept"] = $"SELECT ISNULL(d.long, {Max}) AS v FROM dbo.doc AS d",
        ["isnull_same_kept"] = "SELECT ISNULL(d.brief, d.other) AS v FROM dbo.doc AS d",
        ["isnull_wide_kept"] = "SELECT ISNULL(d.wide, d.brief) AS v FROM dbo.doc AS d",
        ["isnull_whole_kept"] = "SELECT ISNULL(d.whole, d.long) AS v FROM dbo.doc AS d",
        ["query_whole_kept"] = "SELECT IIF(d.i = 1, d.long, JSON_QUERY(d.whole)) AS v FROM dbo.doc AS d",
        ["query_whole_isnull_kept"] = "SELECT ISNULL(JSON_QUERY(d.whole), d.long) AS v FROM dbo.doc AS d",
        ["query_whole_derived_kept"] = "SELECT IIF(q.i = 1, q.long, q.a) AS v FROM (SELECT d.i, d.long, JSON_QUERY(d.whole) AS a FROM dbo.doc AS d) AS q",
        ["modify_kept"] = "SELECT IIF(d.i = 1, d.long, JSON_MODIFY(d.wide, '$.k', 'z')) AS v FROM dbo.doc AS d",
        ["for_json_kept"] = "SELECT IIF(d.i = 1, d.long, (SELECT 'b' AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)) AS v FROM dbo.doc AS d",
        ["object_kept"] = "SELECT IIF(d.i = 1, d.long, JSON_OBJECT('k': 'b')) AS v FROM dbo.doc AS d",
        ["isnull_ascii_kept"] = """SELECT ISNULL(d.brief, N'{"k":"b"}') AS v FROM dbo.doc AS d""",

        // Beside text that isn't declared, no JSON is claimed; the type is still the expression's.
        ["coalesce_plain"] = "SELECT COALESCE(d.wide, d.plain) AS v FROM dbo.doc AS d",
        ["isnull_plain"] = "SELECT ISNULL(d.brief, d.plain) AS v FROM dbo.doc AS d",
    };

    /// <summary>The form as a procedure.</summary>
    public static string Procedure(string form) => $"CREATE PROCEDURE dbo.{form}{(TakesParameter(form) ? " @p varchar(100)" : "")} AS\n{Forms[form]};";

    /// <summary>What a caller sends for <c>@p</c>: JSON whose string holds a curly quotation mark, which code page 1252 has and 850 does not.</summary>
    public const string Argument = """{"k":"a“b"}""";

    /// <summary>Whether a form has the parameter <c>@p varchar(100)</c>, declared to hold <c>{"k": string}</c>.</summary>
    public static bool TakesParameter(string form) => form.Contains("parameter_", StringComparison.Ordinal);

    /// <summary>What haruspex infers of a form, every column but <c>i</c> and <c>plain</c> declared to hold <c>{"k": string}</c>.</summary>
    public static IrDocument Infer(string form)
    {
        using var dir = new TempDirectory();
        dir.File("db/doc.sql", Table);
        dir.File("db/form.sql", Procedure(form));
        dir.File("doc.schema.json", """{ "type": "object", "properties": { "k": { "type": "string" } }, "required": ["k"], "additionalProperties": false }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"), "Latin1_General_100_CI_AS");
        Assert.Empty(project.Diagnostics);
        var columns = string.Join(", ", ((string[])["long", "wide", "brief", "other", "brief_wide", "brief_utf8", "whole", "brief_dos", "other_dos"]).Select(c => $"doc.{c}").Append("slip.v").Append("note.brief").Select(c => $$"""
            "dbo.{{c}}": { "jsonSchema": "doc.schema.json" }
            """));
        var parameters = TakesParameter(form) ? $$""", "parameters": { "dbo.{{form}}.@p": { "jsonSchema": "doc.schema.json" } }""" : "";
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ "columns": { {{columns}} }{{parameters}} }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.Empty(config.Diagnostics);
        return project.Infer(project.Procedures, config.Expected()).Expected();
    }
}
