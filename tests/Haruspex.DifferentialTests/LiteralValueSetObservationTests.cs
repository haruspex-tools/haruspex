using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A literal is its own value, and an expression that returns one of its operands' values carries their sets converted to its
/// type (decision 0229; Haruspex.SqlServer.Inference's README.md, "Closed value sets through expressions"). Each form is a
/// procedure, run on a database of a case-sensitive collation and on one of a case-insensitive collation, and every value the
/// server returns must be in the set haruspex claims for it. Forms where a conversion changes a literal (cut short, padded,
/// rounded, a code page that lacks a character, a number written as <c>*</c>) are here beside the ones that keep it. Observed
/// on SQL Server 2025 RTM-CU10.
/// </summary>
public class LiteralValueSetObservationTests(SqlServerFixture server)
{
    /// <summary>A table of one row with every value, one with the rest NULL, and one with every column NULL.</summary>
    private const string Table = """
        CREATE TABLE dbo.lit (
            id int NOT NULL PRIMARY KEY, n int NULL, c3 varchar(3) NULL, ch10 char(10) NULL, nch5 nchar(5) NULL, b bit NULL,
            d31 decimal(3,1) NULL, vc1 varchar(1) NULL, g varchar(5) COLLATE Greek_CI_AS NULL,
            u varchar(1) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL, dt date NULL,
            st varchar(6) NULL CONSTRAINT ck_lit_st CHECK (st IN ('Open', 'shut')));
        """;

    private const string Rows = """
        INSERT dbo.lit (id, n) VALUES (1, 0);
        INSERT dbo.lit (id, n, c3, ch10, nch5, b, d31, vc1, g, u, dt, st) VALUES (2, 1, 'xyz', 'pq', N'rs', 1, 1.5, 'k', 'm', 'w', '2001-02-03', 'Open');
        INSERT dbo.lit (id) VALUES (3);
        """;

    /// <summary>Each form as a procedure's body, by name: probes over the table, and forms whose operands carry sets.</summary>
    private static readonly (string Name, string Body)[] Forms =
    [
        ("bare", "SELECT 'order' AS v FROM dbo.lit"),
        ("bare_sp", "SELECT 'order  ' AS v FROM dbo.lit"),
        ("bare_n", "SELECT N'order' AS v FROM dbo.lit"),
        ("bare_numbers", "SELECT 1 AS a, 2.50 AS b, -5 AS c, -2.5 AS d, -(2.5) AS e, +7 AS f, 9999999999 AS g, '' AS h FROM dbo.lit"),
        ("cast_short", "SELECT CAST('order' AS varchar(3)) AS v FROM dbo.lit"),
        ("cast_char", "SELECT CAST('ab' AS char(5)) AS v FROM dbo.lit"),
        ("cast_nchar", "SELECT CAST(N'ab' AS nchar(5)) AS v FROM dbo.lit"),
        ("cast_sp_short", "SELECT CAST('ab   ' AS varchar(3)) AS v FROM dbo.lit"),
        ("isnull_short", "SELECT ISNULL(c3, 'order') AS v FROM dbo.lit"),
        ("isnull_char", "SELECT ISNULL(ch10, 'ab') AS v FROM dbo.lit"),
        ("isnull_nchar", "SELECT ISNULL(nch5, N'ab') AS v FROM dbo.lit"),
        ("isnull_vc_int", "SELECT ISNULL(vc1, 10) AS v FROM dbo.lit"),
        ("isnull_bit", "SELECT ISNULL(b, 2) AS v FROM dbo.lit"),
        ("isnull_dec", "SELECT ISNULL(d31, 2.25) AS v FROM dbo.lit"),
        ("isnull_int_dec", "SELECT ISNULL(n, 2.7) AS v FROM dbo.lit"),
        ("isnull_int_str", "SELECT ISNULL(n, '5') AS v FROM dbo.lit"),
        ("isnull_date", "SELECT ISNULL(dt, '2020-01-01') AS v FROM dbo.lit"),
        ("isnull_greek", "SELECT ISNULL(g, N'é') AS v FROM dbo.lit"),
        ("isnull_utf8", "SELECT ISNULL(u, N'é') AS v FROM dbo.lit"),
        ("isnull_sp", "SELECT ISNULL(c3, 'a    ') AS v FROM dbo.lit"),
        ("coalesce_short", "SELECT COALESCE(c3, 'order') AS v FROM dbo.lit"),
        ("coalesce_char", "SELECT COALESCE(ch10, 'ab') AS v FROM dbo.lit"),
        ("coalesce_nchar_lit", "SELECT COALESCE(nch5, N'ab') AS v FROM dbo.lit"),
        ("coalesce_case", "SELECT COALESCE(CASE WHEN n > 0 THEN 'a' END, 'order') AS v FROM dbo.lit"),
        ("coalesce_bit", "SELECT COALESCE(b, 2) AS v FROM dbo.lit"),
        ("case_char", "SELECT CASE WHEN n > 0 THEN ch10 ELSE 'ab' END AS v FROM dbo.lit"),
        ("case_nchar", "SELECT CASE WHEN n > 0 THEN nch5 ELSE N'ab' END AS v FROM dbo.lit"),
        ("case_nchar_varchar", "SELECT CASE WHEN n > 0 THEN nch5 ELSE 'ab' END AS v FROM dbo.lit"),
        ("case_short", "SELECT CASE WHEN n > 0 THEN c3 ELSE 'order' END AS v FROM dbo.lit"),
        ("case_check", "SELECT CASE WHEN n > 0 THEN st ELSE st END AS v FROM dbo.lit"),
        ("iif_dec", "SELECT IIF(n > 0, 1, 2.5) AS v FROM dbo.lit"),
        ("iif_greek", "SELECT IIF(n > 0, g, N'é') AS v FROM dbo.lit"),
        ("union_char", "SELECT ch10 AS v FROM dbo.lit UNION ALL SELECT 'ab' FROM dbo.lit"),
        ("union_nchar", "SELECT nch5 AS v FROM dbo.lit UNION ALL SELECT N'ab' FROM dbo.lit"),
        ("union_nchar_varchar", "SELECT nch5 AS v FROM dbo.lit UNION ALL SELECT 'ab' FROM dbo.lit"),
        ("union_short", "SELECT c3 AS v FROM dbo.lit UNION ALL SELECT 'order' FROM dbo.lit"),
        ("union_case", "SELECT 'Order' AS v UNION SELECT 'order'"),
        ("union_sp", "SELECT 'a' AS v UNION SELECT 'a  '"),
        ("union_cast_char", "SELECT CAST('x' AS char(5)) AS v UNION ALL SELECT N'ab'"),
        ("union_numbers", "SELECT 10 AS v UNION ALL SELECT 2.5"),
        ("values_mix", "SELECT v FROM (VALUES ('a'), ('bb'), ('c  ')) x (v)"),
        ("values_char", "SELECT v FROM (VALUES (CAST('a' AS char(3))), ('bb')) x (v)"),
        ("values_nchar", "SELECT v FROM (VALUES (CAST(N'a' AS nchar(3))), ('bb')) x (v)"),
        ("values_numbers", "SELECT v FROM (VALUES (10), (2.5), (3)) x (v)"),
        ("upper", "SELECT UPPER('order') AS v"),
        ("concat", "SELECT 'x' + c3 AS v FROM dbo.lit"),
        ("rtrim", "SELECT RTRIM('a  ') AS v"),
        ("neg", "SELECT -1 AS v"),
        ("plus", "SELECT +1 AS v"),
        ("derived", "SELECT d.v FROM (SELECT 'order' AS v) AS d"),
        ("json_obj", "SELECT JSON_OBJECT('type': 'order', 'v': 1, 's': 'a  ') AS v"),
        ("for_json", "SELECT 'order' AS kind, 'a  ' AS s, 1 AS v, id FROM dbo.lit FOR JSON PATH"),

        // Operands that carry sets, so that each conversion is checked against what the server returns.
        ("set_isnull_cut", "SELECT ISNULL(CASE WHEN n > 0 THEN 'xyz' END, 'order') AS v FROM dbo.lit"),
        ("set_isnull_dec", "SELECT ISNULL(CASE WHEN n > 0 THEN 1.5 END, 2.25) AS v FROM dbo.lit"),
        ("set_isnull_int", "SELECT ISNULL(CASE WHEN n > 0 THEN 7 END, 2.7) AS v FROM dbo.lit"),
        ("set_isnull_vc_int", "SELECT ISNULL(CASE WHEN n > 0 THEN 'k' END, 10) AS v FROM dbo.lit"),
        ("set_coalesce_num", "SELECT COALESCE(CASE WHEN n > 0 THEN 1 END, 2.5) AS v FROM dbo.lit"),
        ("set_coalesce_check", "SELECT COALESCE(CASE WHEN n > 0 THEN st END, st) AS v FROM dbo.lit"),
        ("set_iif_neg", "SELECT IIF(n > 0, -1, 2.5) AS v FROM dbo.lit"),
        ("set_round38", "SELECT CASE WHEN n > 0 THEN 12345678901234567890123456789012345678 ELSE 2.5 END AS v FROM dbo.lit"),
        ("set_cut4000", $"SELECT CASE WHEN n > 0 THEN '{new string('a', 4001)}' ELSE 'b' END AS v FROM dbo.lit UNION ALL SELECT N'x'"),
        ("long_bare", $"SELECT '{new string('a', 8001)}' AS v"),
        ("long_iif", $"SELECT IIF(n > 0, 'b', N'{new string('a', 4001)}') AS v FROM dbo.lit"),
        ("long_plus", $"SELECT c3 + N'{new string('a', 4001)}' AS v FROM dbo.lit"),
        ("long_union", $"SELECT '{new string('a', 8001)}' AS v UNION ALL SELECT N'x'"),
        ("long_values", $"SELECT v FROM (VALUES ('{new string('a', 8001)}'), ('b')) x (v)"),
        ("long_values_cut", $"SELECT v FROM (VALUES ('{new string('a', 5000)}'), (N'b')) x (v)"),
        ("long_insert_cut", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t VALUES ('{new string('a', 5000)}'), (N'b'); SELECT v FROM @t"),
        ("long_insert_cut_varchar", $"DECLARE @t TABLE (v varchar(max)); INSERT @t VALUES ('{new string('a', 5000)}'), (N'b'); SELECT v FROM @t"),
        ("long_insert_cut_temporary", $"CREATE TABLE #t (n int, v nvarchar(max)); INSERT #t (v, n) VALUES (N'b', 1), ('{new string('a', 5000)}', 2); SELECT v FROM #t"),
        ("long_insert_cut_output", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t OUTPUT inserted.v VALUES ('{new string('a', 5000)}'), (N'b')"),
        ("long_insert_cut_column", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t SELECT '{new string('a', 5000)}' UNION ALL SELECT N'b'; INSERT @t VALUES ('{new string('a', 5000)}'), ((SELECT MAX(nch5) FROM dbo.lit)); SELECT v FROM @t WHERE v IS NOT NULL"),
        ("long_insert_json_cut", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t VALUES ('{{\"k\":\"{new string('a', 5000)}\"}}'), (N'{{\"k\":\"b\"}}'); SELECT v FROM @t"),
        ("long_insert_max", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t VALUES ('{new string('a', 5000)}'), (N'b'), ('{new string('a', 8001)}'); SELECT v FROM @t"),
        ("long_insert_one_row", $"DECLARE @t TABLE (v nvarchar(max)); INSERT @t VALUES ('{new string('a', 5000)}'); INSERT @t VALUES (N'b'); SELECT v FROM @t"),
        ("long_union_step", $"SELECT '{new string('a', 5000)}' AS v UNION SELECT N'b' UNION ALL SELECT '{new string('a', 8001)}'"),
        ("long_union_nested_left", $"(SELECT '{new string('a', 5000)}' AS v UNION ALL SELECT N'b') UNION ALL SELECT '{new string('a', 8001)}'"),
        ("long_union_nested_right", $"SELECT '{new string('a', 8001)}' AS v UNION ALL (SELECT '{new string('a', 5000)}' UNION ALL SELECT N'b')"),
        ("long_union_nested_step", $"SELECT '{new string('a', 8001)}' AS v UNION ALL (SELECT '{new string('a', 5000)}' UNION SELECT N'b')"),
        ("long_except_step", $"SELECT '{new string('a', 5000)}' AS v EXCEPT SELECT N'b' EXCEPT SELECT '{new string('a', 8001)}'"),
        ("long_intersect_step", $"SELECT '{new string('a', 8001)}' AS v UNION ALL SELECT '{new string('a', 5000)}' INTERSECT SELECT N'{new string('a', 4000)}'"),
        ("long_union_step_exact", $"DECLARE @m TABLE (a varchar(max) NOT NULL); INSERT @m VALUES ('m'); (SELECT '{new string('a', 5000)}' AS v UNION ALL SELECT N'b') UNION ALL SELECT m.a FROM @m AS m"),
        ("long_union_derived", $"SELECT '{new string('a', 8001)}' AS v UNION ALL SELECT q.a FROM (SELECT '{new string('a', 5000)}' AS a UNION ALL SELECT N'b') AS q"),
        ("set_stored", """
            DECLARE @s TABLE (k int NOT NULL, c char(10) NULL, d decimal(3,1) NULL, i int NULL, v varchar(1) NULL,
                g varchar(5) COLLATE Greek_CI_AS NULL, u varchar(1) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NULL);
            INSERT @s (k, c, d, i, v, g, u) VALUES (1, 'pq', 1.5, 7, 'k', 'm', 'w'), (2, NULL, NULL, NULL, NULL, NULL, NULL);
            SELECT ISNULL(s.c, 'ab') AS c, ISNULL(s.d, 2.25) AS d, ISNULL(s.i, 2.7) AS i, ISNULL(s.v, 10) AS v,
                   ISNULL(s.g, N'é') AS g, ISNULL(s.u, N'é') AS u
            FROM @s AS s
            """),
        ("set_into", """
            SELECT 'a ' AS sp, 'b' AS plain, CASE WHEN n > 0 THEN 'debtor' WHEN n < 0 THEN 'credit' ELSE 'settled' END AS position,
                   CASE WHEN n > 0 THEN 'c  ' ELSE 'debtor' END AS cut
            INTO #t FROM dbo.lit;
            SELECT x.sp, x.plain, x.position, x.cut FROM #t AS x
            """),
        ("set_into_char", """
            DECLARE @s TABLE (c char(4) NULL, d char(4) NULL);
            INSERT @s (c, d) VALUES ('ab', 'xy'), (NULL, 'xy');
            SELECT COALESCE(s.c, s.d) AS c INTO #t FROM @s AS s;
            SELECT x.c FROM #t AS x
            """),
        ("set_temp_varchar", """
            CREATE TABLE #v (v varchar(4) NULL);
            INSERT #v (v) VALUES ('a '), ('b');
            SELECT x.v FROM #v AS x
            """),
        ("set_temp_spaces", """
            CREATE TABLE #s (v varchar(5) NULL, c char(3) NULL);
            INSERT #s (v, c) VALUES ('   ', ''), ('x', 'ab'), ('', '   ');
            SELECT x.v, x.c FROM #s AS x
            """),
        ("set_into_spaces", """
            SELECT CASE WHEN n = 1 THEN 'b' ELSE '   ' END AS v INTO #i FROM dbo.lit;
            SELECT x.v FROM #i AS x
            """),
        ("isnull_pair", "SELECT ISNULL(IIF(n = 1, N'x', NULL), IIF(id = 1, N'😀', N'b')) AS v FROM dbo.lit"),
        ("var_short", "DECLARE @a varchar(3) = 'order'; SELECT @a AS v"),
        ("var_char", "DECLARE @b char(5) = 'ab'; SELECT @b AS v"),
        ("var_sp", "DECLARE @c varchar(5); SET @c = 'ab   '; SELECT @c AS v"),
        ("var_vc_int", "DECLARE @f varchar(1) = 10; SELECT @f AS v"),
    ];

    private static string Procedure((string Name, string Body) form) => $"CREATE PROCEDURE dbo.lit_{form.Name} AS\n{form.Body};";

    private static IrDocument Infer(string name) =>
        InferProcedure.Infer($"dbo.lit_{name}", [("lit.sql", Table), .. Forms.Select(f => ($"lit_{f.Name}.sql", Procedure(f)))]);

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "ON")]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", "ON")]
    [InlineData("Latin1_General_100_CS_AS", "OFF")]
    public async Task Every_value_the_server_returns_is_in_the_set_haruspex_claims(string collation, string ansiPadding)
    {
        // Under the caller's ANSI_PADDING off, a temporary table may cut a varchar's trailing spaces: set_into's cut is (a CASE's
        // 'c  ' stored as c), its sp isn't ('a ' written alone is kept).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        foreach (var batch in (string[])[Table, Rows, .. Forms.Select(Procedure)])
            await scratch.ExecuteAsync(batch, token);

        await using var session = await scratch.SessionAsync(token);
        await using (var padding = session.Command($"SET ANSI_PADDING {ansiPadding};"))
            await padding.ExecuteNonQueryAsync(token);
        foreach (var (name, _) in Forms)
        {
            var procedure = $"dbo.lit_{name}";
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(procedure, "none", procedure, new Dictionary<string, RunArgument>()));
            var ir = Infer(name);

            Assert.Empty(ir.Unknowns);
            Assert.True(observed.Sum(r => r.Rows.Count) > 0, $"{procedure} returned no row, so checks nothing.");
            Assert.Empty(IrValidator.Validate(ir, procedure, observed).Violations);
        }
    }

    [Fact]
    public void What_is_checked_against_the_server_claims_each_set()
    {
        // The claims the run above checks, so that one quietly dropped would be seen; and none where a conversion changes the value.
        static IrField Field(IrDocument doc, string field) => Assert.Single(doc.Types.Values.SelectMany(t => t.Fields), f => f.Name == field);
        static string? Set(string name, string field = "v") =>
            Field(Infer(name), field).Type is IrScalar { Facets.Values: { } set } ? $"{IrWireNames.Of(set.Match)}: {string.Join("|", set.Items.Select(i => i.Text))}" : null;

        Assert.Equal("exact: order", Set("bare"));
        Assert.Equal("exact: order  ", Set("bare_sp"));
        Assert.Equal("exact: -2.5", Set("bare_numbers", "e"));
        Assert.Equal("exact: a|order", Set("coalesce_case"));
        Assert.Equal("exact: Order|order", Set("union_case"));
        Assert.Equal("exact: a|a  ", Set("union_sp"));
        Assert.Equal("exact: 2.5|10", Set("union_numbers"));
        Assert.Equal("exact: a|bb|c  ", Set("values_mix"));
        Assert.Equal("exact: 2.5|3|10", Set("values_numbers"));
        Assert.Equal("exact: order", Set("derived"));
        Assert.Equal("exact: order", Set("for_json", "kind"));
        Assert.Equal("exact: ord|xyz", Set("set_isnull_cut"));
        Assert.Equal("exact: 1.5|2.3", Set("set_isnull_dec"));
        Assert.Equal("exact: 2|7", Set("set_isnull_int"));
        Assert.Equal("exact: 1|2.5", Set("set_coalesce_num"));
        Assert.Equal("collation: Open|shut", Set("set_coalesce_check"));
        Assert.Equal("collation: Open|shut", Set("case_check"));
        Assert.Equal("exact: -1|2.5", Set("set_iif_neg"));
        Assert.Equal("exact: 3|12345678901234567890123456789012345678", Set("set_round38"));
        Assert.Equal($"exact: {new string('a', 4000)}|b|x", Set("set_cut4000"));
        Assert.Equal($"exact: {new string('a', 8001)}", Set("long_bare"));
        Assert.Equal($"exact: {new string('a', 4001)}|b", Set("long_iif"));
        Assert.Equal($"exact: {new string('a', 8001)}|x", Set("long_union"));
        Assert.Equal($"exact: {new string('a', 8001)}|b", Set("long_values"));
        Assert.Equal($"exact: {new string('a', 4000)}|b", Set("long_values_cut"));

        // An INSERT's rows are combined first, as a VALUES list's in FROM.
        foreach (var form in (string[])["long_insert_cut", "long_insert_cut_varchar", "long_insert_cut_output"])
            Assert.Equal($"exact: {new string('a', 4000)}|b", Set(form));
        Assert.Equal($"exact: b|{new string('a', 4000)}", Set("long_insert_cut_temporary"));
        Assert.Equal($"exact: {{\"k\":\"{new string('a', 3994)}|{{\"k\":\"b\"}}", Set("long_insert_json_cut"));
        Assert.Equal($"exact: {new string('a', 5000)}|b|{new string('a', 8001)}", Set("long_insert_max"));
        Assert.Equal($"exact: {new string('a', 5000)}|b", Set("long_insert_one_row"));

        // Which queries are combined first decides what is cut, so no set is claimed where that may matter.
        foreach (var form in (string[])["long_union_step", "long_union_nested_left", "long_union_nested_right", "long_union_nested_step", "long_except_step", "long_intersect_step", "long_union_step_exact"])
            Assert.Null(Set(form));
        Assert.Equal($"exact: {new string('a', 4000)}|{new string('a', 8001)}|b", Set("long_union_derived"));
        Assert.Equal("exact: ab        |pq        ", Set("set_stored", "c"));
        Assert.Equal("exact: 1.5|2.3", Set("set_stored", "d"));
        Assert.Equal("exact: 2|7", Set("set_stored", "i"));
        Assert.Equal("exact: a|a ", Set("set_into", "sp"));
        Assert.Equal("exact:  |   |x|", Set("set_temp_spaces"));
        Assert.Equal("exact:  |   |ab|ab ", Set("set_temp_spaces", "c"));
        Assert.Equal("exact:  |   |b", Set("set_into_spaces"));
        Assert.Equal("exact: b", Set("set_into", "plain"));
        Assert.Equal("exact: credit|debtor|settled", Set("set_into", "position"));
        Assert.Equal("exact: c|c  |debtor", Set("set_into", "cut"));
        Assert.Equal("exact: ab|ab  |xy|xy  ", Set("set_into_char", "c"));
        Assert.Equal("exact: a|a |b", Set("set_temp_varchar", "v"));

        foreach (var (name, field) in (ValueTuple<string, string>[])[
            ("cast_short", "v"), ("isnull_pair", "v"), ("cast_char", "v"), ("isnull_vc_int", "v"), ("isnull_bit", "v"), ("isnull_greek", "v"), ("isnull_utf8", "v"),
            ("set_isnull_vc_int", "v"), ("set_stored", "v"), ("set_stored", "g"), ("set_stored", "u"), ("upper", "v"), ("rtrim", "v"),
            ("var_short", "v"), ("var_char", "v"), ("var_sp", "v"), ("var_vc_int", "v")])
        {
            Assert.True(Set(name, field) is null, $"{name}.{field} claims {Set(name, field)}");
        }
    }
}
