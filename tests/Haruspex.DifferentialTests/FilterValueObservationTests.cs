using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which values an equality or <c>IN</c> filter keeps, and how a <c>CASE</c> over the column compares in the rows kept, observed
/// and kept as tests: what haruspex's value sets from a filter, and its <c>CASE</c> decided by one, rest on (Haruspex.SqlServer.Inference's
/// README.md, "Refinement"; decision 0153). No collation keeps only the text the filter names: trailing spaces are ignored under
/// every one, binary included, and the rest by collation. Each runs in a write session, alone in the test database and rolled
/// back. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class FilterValueObservationTests(SqlServerFixture server)
{
    /// <summary>
    /// One table of a column for each collation and type, and a row of each value that compares equal to <c>'a'</c> under some
    /// collation and not under another, named by <c>label</c>. A varchar column can't hold a full-width letter, so its row there
    /// holds <c>b</c>.
    /// </summary>
    private const string Tags = """
        CREATE TABLE dbo.obs_tag (
            id int NOT NULL PRIMARY KEY,
            label varchar(20) COLLATE Latin1_General_BIN2 NOT NULL,
            v_bin2 varchar(10) COLLATE Latin1_General_BIN2 NULL,
            v_ci varchar(10) COLLATE Latin1_General_CI_AS NULL,
            v_ai varchar(10) COLLATE Latin1_General_CS_AI NULL,
            v_sql varchar(10) COLLATE SQL_Latin1_General_CP1_CS_AS NULL,
            n_cs nvarchar(10) COLLATE Latin1_General_CS_AS NULL,
            n_ci nvarchar(10) COLLATE Latin1_General_CI_AS NULL,
            n_bin2 nvarchar(10) COLLATE Latin1_General_BIN2 NULL,
            c_bin2 char(4) COLLATE Latin1_General_BIN2 NULL,
            qty int NULL,
            price decimal(5,2) NULL,
            ratio real NULL,
            placed datetime NULL);
        """;

    private const string Rows = """
        INSERT INTO dbo.obs_tag (id, label, v_bin2, v_ci, v_ai, v_sql, n_cs, n_ci, n_bin2, c_bin2, qty, price, ratio, placed)
        SELECT r.id, r.label, r.x, r.x, r.x, r.x, r.n, r.n, r.n, r.x, r.qty, r.price, r.ratio, r.placed
        FROM (VALUES
            (1, 'a', 'a', N'a', 1, 1.00, 1.0000001e0, '2026-01-02T00:00:00'),
            (2, 'A', 'A', N'A', 2, 1.01, 0.1e0, '2026-01-01T00:00:00'),
            (3, 'a-space', 'a ', N'a ', 3, 5.00, 2e0, '2026-01-01T23:59:59.997'),
            (4, 'a-2spaces', 'a  ', N'a  ', 5, NULL, NULL, NULL),
            (5, 'full-width', 'b', NCHAR(0xFF41), NULL, NULL, NULL, NULL),
            (6, 'a-nul', 'a' + CHAR(0), N'a' + NCHAR(0), NULL, NULL, NULL, NULL),
            (7, 'a-acute', 'á', N'á', NULL, NULL, NULL, NULL),
            (8, 'a-tab', 'a' + CHAR(9), N'a' + NCHAR(9), NULL, NULL, NULL, NULL),
            (9, 'b', 'b', N'b', NULL, NULL, NULL, NULL)) AS r (id, label, x, n, qty, price, ratio, placed);
        """;

    /// <summary>The first column of the first row <paramref name="query"/> returns over the table; rolled back.</summary>
    private async Task<object?> Query(string query)
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        await using (var setup = session.Command(Tags + Rows))
            await setup.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await using var select = session.Command(query);
        var value = await select.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is DBNull ? null : value;
    }

    /// <summary>The labels of the rows a filter keeps, in order, or null when it keeps none.</summary>
    private Task<object?> Kept(string filter) =>
        Query($"SELECT STRING_AGG(t.label, ',') WITHIN GROUP (ORDER BY t.id) FROM dbo.obs_tag AS t WHERE {filter};");

    [Theory]
    // Binary: only trailing spaces, under varchar, nvarchar and char alike; a tab or a NUL is not a space.
    [InlineData("t.v_bin2 = 'a'", "a,a-space,a-2spaces")]
    [InlineData("t.n_bin2 = N'a'", "a,a-space,a-2spaces")]
    [InlineData("t.c_bin2 = 'a'", "a,a-space,a-2spaces")]
    [InlineData("t.v_bin2 = 'a   '", "a,a-space,a-2spaces")]
    // Case- and accent-insensitive collations keep 'A' and 'á'; a Windows collation ignores NUL, even in varchar.
    [InlineData("t.v_ci = 'a'", "a,A,a-space,a-2spaces,a-nul")]
    [InlineData("t.v_ai = 'a'", "a,a-space,a-2spaces,a-nul,a-acute")]
    // A SQL collation compares varchar by its code page's rules, but by Unicode's against an N'' literal, which ignore NUL.
    [InlineData("t.v_sql = 'a'", "a,a-space,a-2spaces")]
    [InlineData("t.v_sql = N'a'", "a,a-space,a-2spaces,a-nul")]
    // A case-sensitive collation without _WS ignores width: full-width 'ａ' equals 'a'.
    [InlineData("t.n_cs = N'a'", "a,a-space,a-2spaces,full-width,a-nul")]
    // A COLLATE on either side decides the comparison.
    [InlineData("t.v_bin2 = 'a' COLLATE Latin1_General_CI_AS", "a,A,a-space,a-2spaces,a-nul")]
    [InlineData("t.v_ci = 'a' COLLATE Latin1_General_BIN2", "a,a-space,a-2spaces")]
    // IN is an OR of equalities, and a NULL in its list keeps no row; NOT IN keeps none of them, and no NULL.
    [InlineData("t.v_bin2 IN ('a', NULL)", "a,a-space,a-2spaces")]
    [InlineData("t.v_bin2 NOT IN ('a', 'b')", "A,a-nul,a-acute,a-tab")]
    public async Task An_equality_keeps_every_value_its_collation_compares_equal_trailing_spaces_always(string filter, string kept) =>
        Assert.Equal(kept, await Kept(filter));

    [Theory]
    // Exact numbers compare by value; a literal past the column's scale is compared after both are converted, and keeps nothing.
    [InlineData("t.qty = 5.0", "a-2spaces")]
    [InlineData("t.price = 1", "a")]
    [InlineData("t.price = 1.010", "A")]
    [InlineData("t.price = 1.001", null)]
    // real rounds the literal to its type, so a row of another value is kept; datetime rounds a string to its 1/300 s.
    [InlineData("t.ratio = 1.0000001", "a")]
    [InlineData("t.placed = '2026-01-01T23:59:59.999'", "a")]
    // A string column compared with a number is converted to it: '01' would equal 1, and 'a' fails.
    [InlineData("t.qty = '03'", "a-space")]
    public async Task A_number_or_date_compared_with_a_literal_keeps_what_converts_equal_not_the_literal(string filter, string? kept) =>
        Assert.Equal(kept, await Kept(filter));

    [Theory]
    // A CASE over the column, read in the rows the filter kept, compares as the filter did: every row takes the branch.
    [InlineData("t.v_ci = 'a'", "CASE t.v_ci WHEN 'a' THEN 1 END", 0)]
    [InlineData("t.v_ci = 'a'", "CASE t.v_ci WHEN 'A' THEN 1 END", 0)]
    [InlineData("t.v_bin2 IN ('a', 'b')", "CASE t.v_bin2 WHEN 'a' THEN 1 WHEN 'b' THEN 2 END", 0)]
    // But not under another comparison: a COLLATE, or an N'' literal against a varchar column under a SQL collation.
    [InlineData("t.v_ci = 'a'", "CASE t.v_ci WHEN 'a' COLLATE Latin1_General_BIN2 THEN 1 END", 2)]
    [InlineData("t.v_sql = N'a'", "CASE t.v_sql WHEN 'a' THEN 1 END", 1)]
    // Another text under a case-insensitive nvarchar column: every row kept takes it, so FALSE would be a wrong decision.
    [InlineData("t.n_ci = N'a'", "CASE t.n_ci WHEN N'A' THEN 1 END", 0)]
    public async Task A_case_compares_as_the_filter_did_only_under_the_same_comparison(string filter, string expression, int nulls) =>
        Assert.Equal(nulls, await Query($"SELECT COUNT(*) - COUNT({expression}) FROM dbo.obs_tag AS t WHERE {filter};"));

    [Fact]
    public async Task A_character_beyond_the_basic_plane_may_equal_the_empty_string()
    {
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);

        // N'𝄞' has a weight from the version 100 collations on, and none before them.
        var rows = (await ProcedureRunner.RunBatchAsync(session, """
            SELECT IIF(N'𝄞' COLLATE Latin1_General_CI_AS = N'', 1, 0) AS old,
                IIF(N'a𝄞' COLLATE SQL_Latin1_General_CP1_CI_AS = N'a', 1, 0) AS sql_old,
                IIF(N'𝄞' COLLATE Latin1_General_100_CI_AS = N'', 1, 0) AS newer;
            """))[0].Rows;

        Assert.Equal("1, 1, 0", string.Join(", ", rows[0]));
    }

    [Fact]
    public async Task A_case_decided_by_a_filter_keeps_the_type_of_every_result()
    {
        // Only the first branch is taken, and its 1 comes back as numeric(2,1): the CASE's type is over every result.
        Assert.Equal("numeric(2,1)", await Query("""
            SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(
                N'SELECT CASE t.qty WHEN 1 THEN 1 WHEN 2 THEN 2.5 END AS c FROM dbo.obs_tag AS t WHERE t.qty = 1', NULL, 0);
            """));
        Assert.Equal(1.0m, await Query("SELECT CASE t.qty WHEN 1 THEN 1 WHEN 2 THEN 2.5 END FROM dbo.obs_tag AS t WHERE t.qty = 1;"));
    }

    [Fact]
    public async Task A_filter_of_a_literal_without_n_keeps_what_the_code_page_makes_of_it()
    {
        // The database's code page, 1252, lacks Ω and makes it O, in the filter and in the CASE; with N it stays Ω. So a row kept by
        // 'Ω' takes no branch of N'Ω', and one kept by N'Ω' none of 'Ω'.
        const string rows = "(VALUES (N'O'), (N'Ω'), (N'ok')) AS t (n)";

        Assert.Equal("O,ok", await Query($"SELECT STRING_AGG(t.n, ',') WITHIN GROUP (ORDER BY t.n) FROM {rows} WHERE t.n IN ('Ω', N'ok');"));
        Assert.Equal(1, await Query($"SELECT COUNT(*) - COUNT(CASE t.n WHEN N'Ω' THEN 1 WHEN N'ok' THEN 2 END) FROM {rows} WHERE t.n IN ('Ω', N'ok');"));
        Assert.Equal(1, await Query($"SELECT COUNT(*) - COUNT(CASE t.n WHEN 'Ω' THEN 1 WHEN N'ok' THEN 2 END) FROM {rows} WHERE t.n IN (N'Ω', N'ok');"));
        Assert.Equal(0, await Query("SELECT COUNT(*) - COUNT(CASE t.n WHEN N'é' THEN 1 END) FROM (VALUES (N'é')) AS t (n) WHERE t.n = 'é';"));
    }

    [Fact]
    public async Task A_filter_on_a_variable_keeps_no_row_when_it_is_null() =>
        Assert.Null(await Query("DECLARE @n varchar(10) = NULL; SELECT TOP (1) @n FROM dbo.obs_tag AS t WHERE @n IS NOT NULL;"));

    /// <summary>The procedures whose claims are checked against what they return: each filter and CASE above, through each path.</summary>
    private static readonly string[] Procedures =
    [
        "CREATE PROCEDURE dbo.obs_bin2 AS SELECT t.v_bin2, t.c_bin2, t.n_bin2 FROM dbo.obs_tag AS t WHERE t.v_bin2 IN ('a', NULL) AND t.c_bin2 = 'a' AND t.n_bin2 = N'a';",
        "CREATE PROCEDURE dbo.obs_ci AS SELECT t.v_ci, CASE t.v_ci WHEN 'a' THEN t.id END AS hit FROM dbo.obs_tag AS t WHERE t.v_ci = 'a';",
        "CREATE PROCEDURE dbo.obs_ai AS SELECT t.v_ai FROM dbo.obs_tag AS t WHERE t.v_ai = 'a';",
        "CREATE PROCEDURE dbo.obs_wide AS SELECT t.n_cs FROM dbo.obs_tag AS t WHERE t.n_cs = N'a';",
        "CREATE PROCEDURE dbo.obs_sql AS SELECT t.v_sql, CASE t.v_sql WHEN 'a' THEN 1 END AS hit FROM dbo.obs_tag AS t WHERE t.v_sql = N'a';",
        "CREATE PROCEDURE dbo.obs_collated AS SELECT t.v_bin2, CASE t.v_bin2 WHEN 'a' THEN 1 END AS hit FROM dbo.obs_tag AS t WHERE t.v_bin2 = 'a' COLLATE Latin1_General_CI_AS;",
        "CREATE PROCEDURE dbo.obs_numbers AS SELECT t.qty, t.price FROM dbo.obs_tag AS t WHERE t.qty IN (1, 2, 3) AND t.price IN (1, 1.010, 5);",
        "CREATE PROCEDURE dbo.obs_rounding AS SELECT t.ratio, t.placed FROM dbo.obs_tag AS t WHERE t.ratio = 1.0000001 AND t.placed = '2026-01-01T23:59:59.999';",
        "CREATE PROCEDURE dbo.obs_ci_other AS SELECT t.n_ci, CASE t.n_ci WHEN N'A' THEN 1 ELSE 2 END AS k FROM dbo.obs_tag AS t WHERE t.n_ci = N'a';",
        "CREATE PROCEDURE dbo.obs_not_case AS SELECT CASE WHEN NOT (t.qty = 1) THEN 1 ELSE 2 END AS n, CASE WHEN t.qty <> 1 THEN 1 ELSE 2 END AS d, CASE WHEN NOT (t.qty = 2) THEN 1 ELSE 2 END AS m FROM dbo.obs_tag AS t WHERE t.qty = 1;",
        "CREATE PROCEDURE dbo.obs_case AS SELECT CASE t.qty WHEN 1 THEN 1 WHEN 2 THEN 2.5 END AS c, CASE WHEN t.qty = 3 THEN 'x' WHEN t.qty IN (1, 2) THEN 'y' END AS w FROM dbo.obs_tag AS t WHERE t.qty IN (1, 2);",
        "CREATE PROCEDURE dbo.obs_outer AS SELECT t.v_bin2, u.v_bin2 AS other, CASE u.v_bin2 WHEN 'a' THEN 1 END AS hit FROM dbo.obs_tag AS t LEFT JOIN dbo.obs_tag AS u ON u.id = t.id AND u.v_bin2 = 'a' AND t.v_bin2 = 'a';",
        "CREATE PROCEDURE dbo.obs_inner AS SELECT t.v_bin2, u.qty FROM dbo.obs_tag AS t JOIN dbo.obs_tag AS u ON u.id = t.id AND u.qty IN (1, 2) AND t.v_bin2 = 'a';",
        "CREATE PROCEDURE dbo.obs_having AS SELECT t.qty, COUNT_BIG(*) AS n FROM dbo.obs_tag AS t GROUP BY t.qty HAVING t.qty IN (3, 5);",
        "CREATE PROCEDURE dbo.obs_aggregate AS SELECT (SELECT t.v_bin2 FROM dbo.obs_tag AS u WHERE t.v_bin2 = 'b' HAVING COUNT(*) >= 0) AS v, MAX(t.qty) AS m FROM dbo.obs_tag AS t GROUP BY t.v_bin2;",
        "CREATE PROCEDURE dbo.obs_derived AS SELECT d.v_bin2, d.q FROM (SELECT t.v_bin2, t.qty AS q FROM dbo.obs_tag AS t WHERE t.v_bin2 = 'a') AS d WHERE d.q IN (1, 3);",
        "CREATE PROCEDURE dbo.obs_cte AS WITH c AS (SELECT t.v_ci FROM dbo.obs_tag AS t WHERE t.v_ci IN ('a', 'b')) SELECT c.v_ci, CASE c.v_ci WHEN 'a' THEN 1 WHEN 'b' THEN 2 END AS k FROM c;",
        "CREATE PROCEDURE dbo.obs_view AS SELECT v.v_bin2 FROM dbo.obs_tag_a AS v;",
        "CREATE PROCEDURE dbo.obs_into AS SELECT t.v_bin2 INTO #kept FROM dbo.obs_tag AS t WHERE t.v_bin2 = 'a'; SELECT k.v_bin2 FROM #kept AS k;",
        "CREATE PROCEDURE dbo.obs_param @p varchar(10) = 'a' AS SELECT t.v_bin2, @p AS p FROM dbo.obs_tag AS t WHERE t.v_bin2 = @p;",
        "CREATE PROCEDURE dbo.obs_not AS SELECT t.v_bin2 FROM dbo.obs_tag AS t WHERE t.v_bin2 NOT IN ('a', 'b') AND t.v_bin2 <> 'c';",
    ];

    private const string View = "CREATE VIEW dbo.obs_tag_a AS SELECT t.v_bin2 FROM dbo.obs_tag AS t WHERE t.v_bin2 = 'a';";

    [Fact]
    public async Task What_haruspex_infers_from_a_filter_holds_for_what_it_returns()
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        foreach (var batch in (string[])[Tags + Rows, View, .. Procedures])
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        foreach (var (procedure, i) in Procedures.Select((p, i) => (p, i)))
        {
            var name = procedure.Split(' ')[2];
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, "none", name, new Dictionary<string, RunArgument>()));
            var ir = InferProcedure.Infer(name, ("t.sql", Tags), ("v.sql", View), ($"p{i}.sql", procedure));

            Assert.Empty(ir.Unknowns);
            Assert.True(observed.Sum(r => r.Rows.Count) > 0, $"{name} returned no row, so checks nothing.");
            Assert.Empty(IrValidator.Validate(ir, name, observed).Violations);
        }
    }

    [Fact]
    public void What_is_checked_against_the_server_claims_the_sets_and_decisions_the_filters_prove()
    {
        // The claims the run above checks, so that one quietly dropped would be seen: each is a set or a decided CASE.
        static IrDocument Infer(string name) =>
            InferProcedure.Infer(name, ("t.sql", Tags), ("v.sql", View), ("p.sql", Procedures.Single(p => p.Split(' ')[2] == name)));
        static IrScalar Scalar(IrDocument doc, string field) => Assert.IsType<IrScalar>(Assert.Single(Assert.Single(doc.Types.Values).Fields, f => f.Name == field).Type);
        static IrField Field(IrDocument doc, string field) => Assert.Single(Assert.Single(doc.Types.Values).Fields, f => f.Name == field);

        var bin2 = Infer("dbo.obs_bin2");
        Assert.All(["v_bin2", "c_bin2", "n_bin2"], f => Assert.Equal(IrValueMatch.Padded, Scalar(bin2, f).Facets?.Values?.Match));
        Assert.IsType<IrCanonicalMatch>(Scalar(Infer("dbo.obs_ci"), "v_ci").Facets?.Values?.Match);
        Assert.Empty(Field(Infer("dbo.obs_ci"), "hit").NullableBecause);
        Assert.Equal(IrValueMatch.Collation, Scalar(Infer("dbo.obs_wide"), "n_cs").Facets?.Values?.Match);
        Assert.Equal(["1", "2"], Scalar(Infer("dbo.obs_ci_other"), "k").Facets?.Values?.Items.Select(i => i.Text));
        Assert.Equal(["2"], Scalar(Infer("dbo.obs_not_case"), "n").Facets?.Values?.Items.Select(i => i.Text));
        Assert.Equal(["2"], Scalar(Infer("dbo.obs_not_case"), "d").Facets?.Values?.Items.Select(i => i.Text));
        Assert.Equal(["1"], Scalar(Infer("dbo.obs_not_case"), "m").Facets?.Values?.Items.Select(i => i.Text));
        Assert.NotEmpty(Field(Infer("dbo.obs_sql"), "hit").NullableBecause);
        Assert.Equal(IrValueMatch.Collation, Scalar(Infer("dbo.obs_collated"), "v_bin2").Facets?.Values?.Match);
        Assert.Equal(IrValueMatch.Exact, Scalar(Infer("dbo.obs_having"), "qty").Facets?.Values?.Match);
        Assert.Empty(Field(Infer("dbo.obs_case"), "c").NullableBecause);
        Assert.Null(Scalar(Infer("dbo.obs_outer"), "v_bin2").Facets?.Values);
        Assert.Equal(IrValueMatch.Padded, Scalar(Infer("dbo.obs_outer"), "other").Facets?.Values?.Match);
        Assert.Null(Scalar(Infer("dbo.obs_aggregate"), "v").Facets?.Values);
        Assert.IsType<IrCanonicalMatch>(Scalar(Infer("dbo.obs_cte"), "v_ci").Facets?.Values?.Match);
        Assert.All(["dbo.obs_view", "dbo.obs_into", "dbo.obs_derived"], p => Assert.Equal(IrValueMatch.Padded, Scalar(Infer(p), "v_bin2").Facets?.Values?.Match));
        Assert.Null(Scalar(Infer("dbo.obs_param"), "v_bin2").Facets?.Values);
        Assert.Null(Scalar(Infer("dbo.obs_not"), "v_bin2").Facets?.Values);
        Assert.Equal(["1", "1.01", "5"], Scalar(Infer("dbo.obs_numbers"), "price").Facets?.Values?.Items.Select(i => i.Text));
        Assert.Null(Scalar(Infer("dbo.obs_rounding"), "ratio").Facets?.Values);
        Assert.Null(Scalar(Infer("dbo.obs_rounding"), "placed").Facets?.Values);
    }
}
