using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server folds to a constant where the answer changes a type: the integer digits an int counts beside a decimal, and
/// whether a value nests as JSON or as escaped text. Each expression is run at every compatibility level from 130 to 170 (from 100 where
/// the answer changes below 130), as it is and with <c>OPTION (RECOMPILE)</c>, with parameters <c>@d</c> (21), <c>@r</c> (7) and <c>@v</c> (<c>N'[9]'</c>); an answer that is the same
/// everywhere is given alone, and one that is not names where each answer came from, so a rule that changes with the level or
/// the plan shows as such. Types are read as the server describes them (<c>sys.dm_exec_describe_first_result_set</c>) and as
/// the value carries them (<c>SQL_VARIANT_PROPERTY</c>), which must agree. The rules rest on these
/// (Haruspex.SqlServer.Inference's README.md, "What the server folds"; decision 0088). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class FoldingObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [130, 140, 150, 160, 170];

    /// <summary>Each plan: as the query is, and with <c>OPTION (RECOMPILE)</c>, which folds a parameter's value.</summary>
    private static readonly (string Name, string Option)[] Plans = [("", ""), (" recompile", " OPTION (RECOMPILE)")];

    /// <summary>
    /// Invented tables: two products, the first with two tags and a reference, the second with none, no credits and no JSON;
    /// two months of working days; a one-row table whose CHECK pins its value; two labels whose nullable code a CHECK keeps
    /// from NULL; a kind of product with columns of many types, one of a collation other than the database's, and a view
    /// of it whose column folds; views of a constant and of a table; and inline functions with a CASE over JSON.
    /// </summary>
    private static readonly string[] Schema =
    [
        "CREATE SCHEMA k2;",
        """
        CREATE TABLE k2.product (id int NOT NULL PRIMARY KEY, name nvarchar(50) NOT NULL, budget decimal(19,4) NOT NULL,
                                 credits int NOT NULL CHECK (credits >= 0), ref int NULL, doc nvarchar(max) NULL);
        CREATE TABLE k2.tag (id int NOT NULL PRIMARY KEY, product_id int NOT NULL, name nvarchar(50) NOT NULL);
        CREATE TABLE k2.workday (month_start date NOT NULL PRIMARY KEY, days int NOT NULL);
        CREATE TABLE k2.one_row (id int NOT NULL PRIMARY KEY CHECK (id = 1), n int NOT NULL CHECK (n = 5));
        CREATE TABLE k2.label (id int NOT NULL PRIMARY KEY, code int NULL CHECK (code IS NOT NULL));
        INSERT k2.product VALUES (1, N'kettle', 1234.5678, 7, 42, N'[1,2]'), (2, N'mug', 10, 0, NULL, NULL);
        INSERT k2.tag VALUES (1, 1, N'steel'), (2, 1, N'blue');
        INSERT k2.workday VALUES ('20260101', 21), ('20260201', 20);
        INSERT k2.one_row VALUES (1, 5);
        INSERT k2.label VALUES (1, 10), (2, 20);
        """,
        """
        CREATE TABLE k2.kind (id int NOT NULL PRIMARY KEY, kind_name varchar(11) NOT NULL, serial varchar(20) NULL, note nvarchar(40) NULL,
                              price decimal(19,4) NOT NULL, qty int NULL, big bigint NULL, tag varbinary(16) NULL, fixed char(4) NULL,
                              wide nchar(4) NULL, amount money NULL, at datetime2(3) NULL, code varchar(11) COLLATE Latin1_General_BIN2 NULL);
        INSERT k2.kind VALUES (1, 'kettle', 'S-1', N'blue', 12.5, 3, 9, 0x01, 'ab', N'cd', 1.5, '20260101', 'X');
        """,
        "CREATE VIEW k2.folded_kind AS SELECT k.id, CASE WHEN 0 > 0 THEN k.serial ELSE k.kind_name END AS folded FROM k2.kind AS k;",
        "CREATE VIEW k2.days21 AS SELECT 21 AS days;",
        "CREATE VIEW k2.constant_json AS SELECT JSON_QUERY(N'[1]') AS j;",
        "CREATE VIEW k2.tag_view AS SELECT t.product_id, t.name FROM k2.tag AS t;",
        "CREATE FUNCTION k2.product_list(@on bit) RETURNS TABLE AS RETURN SELECT (SELECT p.id, CASE WHEN @on = 1 THEN JSON_OBJECT('id': p.id) END AS x FROM k2.product AS p ORDER BY p.id FOR JSON PATH) AS j;",
        "CREATE FUNCTION k2.product_card(@on bit) RETURNS TABLE AS RETURN SELECT p.id, CASE WHEN @on = 1 THEN JSON_OBJECT('id': p.id) END AS x FROM k2.product AS p;",
        """
        CREATE FUNCTION k2.tag_choice() RETURNS TABLE AS RETURN
        SELECT g.id, CASE WHEN g.name <> N'mug' THEN JSON_MODIFY(g.tags, 'append $', N'more') ELSE g.tags END AS x
        FROM (SELECT p.id, p.name, (SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH) AS tags FROM k2.product AS p) AS g;
        """,
    ];

    /// <summary>
    /// Runs <paramref name="queries"/> everywhere: each is SQL text with <c>{0}</c> where the plan's option goes (replaced, not formatted, so JSON's braces stay), and returns one
    /// string. Gives each query's answer, alone when every level and plan agree, or as <c>answer @ 130, 140 recompile | …</c>.
    /// </summary>
    private async Task<string[]> Everywhere(Func<DbConnection, string, Task<string>> answer, string[] queries, IReadOnlyList<int>? levels = null)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in Schema)
            await scratch.ExecuteAsync(batch, token);

        var seen = queries.Select(_ => new List<(string Where, string Answer)>()).ToArray();
        foreach (var level in server.Levels([.. levels ?? Levels]))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            Assert.Equal($"{level} {(level < 170 ? "195" : "ok")}", await LevelInForce(connection));
            for (var i = 0; i < queries.Length; i++)
            {
                foreach (var (plan, option) in server.HasAllIn(queries[i]) ? Plans : [])
                    seen[i].Add(($"{level}{plan}", await answer(connection, queries[i].Replace("{0}", option, StringComparison.Ordinal))));
            }
        }

        return [.. seen.Select((s, i) => !server.HasAllIn(queries[i]) ? Lacking : s.Select(x => x.Answer).Distinct(StringComparer.Ordinal).Count() == 1
            ? s[0].Answer
            : string.Join(" | ", s.GroupBy(x => x.Answer, StringComparer.Ordinal).Select(g => $"{g.Key} @ {string.Join(", ", g.Select(x => x.Where))}")))];
    }

    /// <summary>What <see cref="Everywhere"/> gives for a query with something in it that SQL Server 2022 lacks, which it doesn't run there.</summary>
    private const string Lacking = "2022 lacks it";

    /// <summary><paramref name="expected"/>, with each of <paramref name="given"/> that wasn't run left as it is: none on SQL Server 2025.</summary>
    private static string[] OfThoseRun(string[] expected, string[] given) =>
        [.. expected.Select((e, i) => given.ElementAtOrDefault(i) is { } answer && answer.EndsWith(Lacking, StringComparison.Ordinal) ? answer : e)];

    /// <summary>
    /// <paramref name="answers"/> as <see cref="Everywhere"/> gives them on this server: without what each says of a level the server lacks, which on SQL Server 2025
    /// is nothing.
    /// </summary>
    private string[] Here(params string[] answers) =>
        server.Has(ServerFeature.Level170) ? answers : [.. answers.Select(WithoutLevel170)];

    private static string WithoutLevel170(string answer) => OfLevel170().Replace(answer, "");

    [Theory]
    [InlineData("text @ 130, 160, 160 recompile, 170, 170 recompile | json @ 130 recompile", "text @ 130, 160, 160 recompile | json @ 130 recompile")]
    [InlineData("text @ 130, 160, 170 | json @ 130 recompile, 160 recompile, 170 recompile", "text @ 130, 160 | json @ 130 recompile, 160 recompile")]
    [InlineData("20 @ 130, 140; 2 @ 150, 160, 170", "20 @ 130, 140; 2 @ 150, 160")]
    [InlineData("""[{"id":160, "x":170}]""", """[{"id":160, "x":170}]""")]
    [InlineData("text", "text")]
    public void What_an_answer_says_of_level_170_is_left_out_and_nothing_else_is(string answer, string without) => Assert.Equal(without, WithoutLevel170(answer));

    [GeneratedRegex("(?<=\\d(?: recompile)?), 170(?: recompile)?(?=,| \\||$)")]
    private static partial Regex OfLevel170();

    /// <summary>
    /// The level the connection's statements are compiled at, as the database gives it and as the server shows it in compiling:
    /// <c>REGEXP_LIKE</c> is there only from 170, and raises 195 below it (docs/built-in-functions.md, "Regular
    /// expressions"). Both are read on the connection that describes, so each level is known to be in force. SQL Server 2022 raises 195 at every level it has.
    /// </summary>
    private static async Task<string> LevelInForce(DbConnection connection)
    {
        await using var level = Command(connection, "SELECT CONCAT(compatibility_level, ' ', ISNULL(CAST((SELECT TOP (1) error_number FROM sys.dm_exec_describe_first_result_set(@q, NULL, 0)) AS varchar(9)), 'ok')) FROM sys.databases WHERE database_id = DB_ID();",
            "SELECT 1 AS v WHERE REGEXP_LIKE('abc', 'b');");
        return (string)(await level.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Runs a query through <c>sp_executesql</c> with the parameters, and gives its first value as text.</summary>
    private static async Task<string> Scalar(DbConnection connection, string query)
    {
        await using var command = Command(connection, "EXEC sp_executesql @q, N'@d int, @r int, @v nvarchar(max)', @d = 21, @r = 7, @v = N'[9]';", query);
        try
        {
            return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is { } value and not DBNull
                ? Convert.ToString(value, CultureInfo.InvariantCulture)!
                : "NULL";
        }
        catch (SqlException e)
        {
            return $"error {e.Number.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>
    /// The type of <c>SELECT {expression} AS v {from}</c>, as the server describes it and as the first row's value carries it,
    /// which must agree where the value is not NULL. The FROM gives the first product first.
    /// </summary>
    private async Task<string[]> Types(string from, params string[] expressions) =>
        await Everywhere(async (connection, query) =>
        {
            var parts = query.Split('\u0001');
            var described = await Described(connection, parts[0]);
            var carried = await Scalar(connection, parts[1]);
            // A NULL value carries no type (NULLIF of two equal literals), so only the description is read.
            return described == carried || carried == "decimal(,)" ? described : $"described {described}, carried {carried}";
        }, [.. expressions.Select(e => $"SELECT {e} AS v {from}{{0}}\u0001SELECT TOP (1) CONCAT('decimal(', CAST(SQL_VARIANT_PROPERTY(CAST({e} AS sql_variant), 'Precision') AS varchar(3)), ',', CAST(SQL_VARIANT_PROPERTY(CAST({e} AS sql_variant), 'Scale') AS varchar(3)), ')') {from} ORDER BY p.id{{0}}")]);

    /// <summary>
    /// How each of <paramref name="expressions"/> nests, over every product in turn: in FOR JSON, and as a value of <c>json_object</c>,
    /// as <c>for json | json_object</c>.
    /// </summary>
    private async Task<string[]> Nesting(string from, params string[] expressions) =>
        await Everywhere(Scalar, [.. expressions.Select(e =>
            $"SELECT CONCAT((SELECT p.id, {e} AS x {from} ORDER BY p.id FOR JSON PATH), ' | ', (SELECT JSON_OBJECT('x': {e}) AS o {from} ORDER BY p.id FOR JSON PATH)){{0}}")]);

    // ---- when the server derives a type --------------------------------------------------------------------------------

    /// <summary>A product beside a derived table, a CTE's and a view's literal, and the months' total days.</summary>
    private const string Budget = """
        FROM k2.product AS p
        CROSS JOIN (SELECT 21 AS days, 30 AS month_days) AS w
        CROSS JOIN (SELECT COUNT(*) AS calls FROM k2.tag) AS q
        CROSS JOIN (SELECT SUM(days) AS days FROM k2.workday) AS s
        CROSS JOIN k2.days21 AS v
        CROSS JOIN (VALUES (21)) AS r(days)
        """;

    [Fact]
    public async Task Only_expressions_over_literals_are_folded_when_a_type_is_derived()
    {
        // decimal(19,4) divided by an int of n digits is decimal(15 + max(6, 4 + n + 1), max(6, 4 + n + 1)): 10 digits give
        // decimal(30,15), 2 give decimal(22,7), 1 decimal(21,6). A literal, and NULLIF, IIF or COALESCE over literals only, are
        // folded and count their own; a column (a derived table's, a CTE's, a view's or a VALUES list's literal too), a
        // parameter, a subquery, ISNULL, and NULLIF, CASE, IIF or COALESCE reading one of those first, never are. The same at
        // every level, and with OPTION (RECOMPILE), even for a parameter.
        var types = await Types(Budget,
            "p.budget / 21", "p.budget / NULLIF(21, 0)", "p.budget / IIF(1 = 1, 5, 70)", "p.budget / COALESCE(NULL, 21)", "p.budget / COALESCE(5, p.ref)",
            "p.budget / w.days", "p.budget / (w.days)", "p.budget / v.days", "p.budget / r.days", "p.budget / NULLIF(w.days, 0)", "p.budget / NULLIF(v.days, 0)",
            "p.budget / NULLIF(p.credits + 1, 0)", "p.budget / NULLIF(@d, 0)", "p.budget / (SELECT 21)", "p.budget / ISNULL(5, 70)", "p.budget / ISNULL(w.days, 1)",
            "p.budget / COALESCE(p.ref, 5)", "p.budget / COALESCE(NULL, p.ref, 5)", "p.budget / COALESCE(w.days, 1)",
            "p.budget / CASE WHEN p.id > 0 THEN 5 ELSE 70 END", "p.budget / CASE WHEN @d > 0 THEN 5 ELSE 70 END", "p.budget / CASE p.id WHEN 1 THEN 5 ELSE 70 END",
            "p.budget / CASE WHEN q.calls > 0 THEN q.calls ELSE 1 END", "p.budget / IIF(w.days = 21, 5, 70)", "p.budget / CASE WHEN p.id > 0 THEN w.days ELSE 1 END",
            "p.budget / CASE WHEN p.id > 0 THEN 7 WHEN 1 = 1 THEN 5 ELSE 70 END", "p.budget / CASE WHEN 1 = 1 THEN 5 WHEN p.id > 0 THEN 7 ELSE 70 END",
            "CONVERT(decimal(19,6), p.credits + 1) / q.calls", "p.budget * w.month_days / NULLIF(s.days, 0)");
        Assert.Equal(
            [
                "decimal(22,7)", "decimal(22,7)", "decimal(21,6)", "decimal(22,7)", "decimal(21,6)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)", "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(21,6)",

                // decimal(19,6) by 10 digits; decimal(30,4) times by 10 digits is past 38, so its scale is cut to 12.
                "decimal(30,17)", "decimal(38,12)",
            ],
            types);
    }

    [Fact]
    public async Task A_condition_on_a_column_is_never_folded_but_one_with_a_constant_or_null_may_be()
    {
        // A comparison, IS NULL, IN, LIKE or BETWEEN over a column is never folded: not when it can't be true (a NOT NULL column
        // IS NULL, a CHECK broken, a contradiction), nor when it can't be false (a tautology, a column equal to itself, a
        // one-row table's CHECK), nor NOT, AND and OR of such conditions. With a constant, OR 1 = 1 and AND 1 = 0 are folded,
        // and so is a comparison with NULL, even of a column; NOT of a constant is too. EXISTS is never folded.
        var types = await Types(Budget + " CROSS JOIN k2.one_row AS o",
            "p.budget / IIF(p.id IS NULL, 5, 70)", "p.budget / IIF(p.credits < 0, 5, 70)", "p.budget / IIF(p.id > 0 AND p.id < 0, 5, 70)",
            "p.budget / IIF(p.id > 0 OR p.id <= 0, 5, 70)", "p.budget / IIF(p.id = p.id, 5, 70)", "p.budget / IIF(o.n = 5, 5, 70)",
            "p.budget / IIF(NOT (p.id > 0), 5, 70)", "p.budget / IIF(p.id > 0 AND p.ref > 0, 5, 70)", "p.budget / IIF(p.ref IS NULL AND p.ref IS NOT NULL, 5, 70)",
            "p.budget / IIF(p.id IN (1, 2), 5, 70)", "p.budget / IIF(p.name LIKE 'k%', 5, 70)", "p.budget / IIF(p.id BETWEEN 1 AND 2, 5, 70)",
            "p.budget / IIF(EXISTS (SELECT 1), 5, 70)", "p.budget / IIF((SELECT 1) = 1, 5, 70)",
            "p.budget / IIF(p.id > 0 OR 1 = 1, 5, 70)", "p.budget / IIF(p.id > 0 AND 1 = 0, 5, 70)", "p.budget / IIF(p.id = NULL, 5, 70)",
            "p.budget / IIF(NOT (1 = 1), 5, 70)", "p.budget / IIF(LEN('ab') = 2, 5, 70)");
        Assert.Equal(
            [
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)", "decimal(30,15)",
                "decimal(30,15)", "decimal(30,15)",
                "decimal(21,6)", "decimal(22,7)", "decimal(22,7)",
                "decimal(22,7)", "decimal(21,6)",
            ],
            types);
    }

    [Fact]
    public async Task A_derived_tables_literal_counts_its_own_digits_only_as_a_set_operations_query()
    {
        // Beside decimal(38,38) in a UNION, an int of n digits gives decimal(38, 38 - n). A derived table's, a view's or a nested
        // derived table's literal column counts its own digits as a query as it stands, in parentheses, or as what a constant
        // IIF folds to; inside any expression it counts 10, as it does in arithmetic (above).
        var types = await Everywhere(Described, [.. ((string[])[
            "w.one", "(w.one)", "IIF(1 = 1, w.one, 2)", "x.one", "v.days", "-w.one", "w.one + 0", "CAST(w.one AS int)", "COALESCE(w.one, 2)", "ISNULL(w.one, 2)",
            "NULLIF(w.one, 0)"]).Select(e =>
                $"SELECT CAST(0.5 AS decimal(38,38)) AS v FROM k2.product UNION ALL SELECT {e} FROM (SELECT 1 AS one) AS w CROSS JOIN (SELECT y.one FROM (SELECT 1 AS one) AS y) AS x CROSS JOIN k2.days21 AS v{{0}}")]);
        Assert.Equal(
            ["decimal(38,37)", "decimal(38,37)", "decimal(38,37)", "decimal(38,37)", "decimal(38,36)", "decimal(38,28)", "decimal(38,28)", "decimal(38,28)", "decimal(38,28)", "decimal(38,28)", "decimal(38,28)"],
            types);
    }

    /// <summary>
    /// What gives one of its rows' values, each over a literal, an expression the server folds to one or a derived table's
    /// literal.
    /// </summary>
    private static readonly string[] Picked =
    [
        "MAX(3)", "MIN(3)", "MAX(DISTINCT 3)", "MAX(-70000)", "(MAX(3))", "-MAX(3)", "MAX(NULLIF(70000, 4))", "MAX(IIF(1 = 1, 3, 4))", "MAX(IIF(1 = 1, 3, p.id))", "MIN(COALESCE(NULL, 3))",
        "MAX(3) OVER ()", "MIN(3) OVER (PARTITION BY p.id)", "MAX(NULLIF(70000, 4)) OVER ()", "FIRST_VALUE(3) OVER (ORDER BY p.id)", "LAST_VALUE(3) OVER (ORDER BY p.id)",
        "LAST_VALUE(IIF(1 = 1, 3, p.id)) OVER (ORDER BY p.id)", "LAG(3, 0) OVER (ORDER BY p.id)", "LEAD(3, 0) OVER (ORDER BY p.id)", "LAG(3, 1, 4) OVER (ORDER BY p.id)", "LEAD(3, 1, 4) OVER (ORDER BY p.id)",
        "MAX(l.three)", "MAX(l.three) OVER ()", "LAG(l.three, 0) OVER (ORDER BY p.id)", "PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY l.three) OVER ()",
    ];

    [Fact]
    public async Task What_an_aggregate_or_a_window_picks_counts_its_types_digits_though_every_row_has_one_literal()
    {
        // It is no constant any more: decimal(19,4) divided by it is decimal(30,15), as by a column. The same beside
        // decimal(38,38) in a UNION, as a query, inside a COALESCE and as a derived table's column, where a literal would
        // count its own. A percentile ordered by what is folded is refused (5308).
        const string From = "FROM k2.product AS p CROSS JOIN (SELECT 3 AS three) AS l";
        static bool IsWindow(string e) => e.Contains("OVER", StringComparison.Ordinal);
        const string Approximate = "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY l.three)";
        string[] windows = [.. Picked.Where(IsWindow).Select(e => $"p.budget / {e}")];
        string[] aggregates = [.. Picked.Where(e => !IsWindow(e)).Select(e => $"MAX(p.budget) / {e}")];
        static string United(string query) => $"SELECT CAST(0.5 AS decimal(38,38)) AS v FROM k2.product UNION ALL SELECT {query}{{0}}";
        static string[] Queries(string e) => [United($"{e} {From}"), United($"COALESCE({e}, 1) {From}"), United($"w.v FROM (SELECT {e} AS v {From}) AS w")];
        string[] united = [.. Picked.SelectMany(Queries)];
        string[] approximate = [$"SELECT MAX(p.budget) / {Approximate} AS v {From}{{0}}", .. Queries(Approximate)];
        var answers = windows.Zip(await Types(From, windows))
            .Concat(aggregates.Zip(await Everywhere(Described, [.. aggregates.Select(e => $"SELECT {e} AS v {From}{{0}}")])))
            .Concat(united.Zip(await Everywhere(Described, united)))
            .Concat(approximate.Zip(await Everywhere(Described, approximate, [160, 170])));
        var others = answers.Where(a => a.Second != (a.First.Contains("UNION", StringComparison.Ordinal) ? "decimal(38,28)" : "decimal(30,15)")).Select(a => $"{a.First}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
        Assert.Equal(["error 5308"], await Everywhere(Described, [$"SELECT PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY NULLIF(70000, 4)) OVER () AS v {From}{{0}}"]));
    }

    [Fact]
    public async Task The_value_of_an_unpivot_counts_its_types_digits_but_a_literal_it_keeps_its_own()
    {
        // Beside decimal(38,38) in a UNION, an int of n digits gives decimal(38, 38 - n).
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (SELECT 3 AS a) AS s UNPIVOT (n FOR c IN (a)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (SELECT -70000 AS a, -70000 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (SELECT x.a, x.b FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS x) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("WITH s AS (SELECT 3 AS a, 4 AS b) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (VALUES (3, 4)) AS s(a, b) UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3, 4)) AS s(a, b) UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM (SELECT u.n FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u) AS w{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT IIF(1 = 1, u.n, 2) FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(u.n, 2) FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT u.k FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.k FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (MAX(v) FOR y IN ([1], [2])) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (MAX(v) FOR y IN ([1], [2])) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (SUM(v) FOR y IN ([1], [2])) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (COUNT(v) FOR y IN ([1], [2])) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT t.n FROM (VALUES (3)) AS t(n){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT t.n FROM (VALUES (3), (4)) AS t(n){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT t.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3)) AS t(n){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT t.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3), (4)) AS t(n){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT t.n FROM (SELECT 1 AS one) AS o OUTER APPLY (VALUES (3)) AS t(n){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM (SELECT t.n FROM (VALUES (3)) AS t(n)) AS w{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM (SELECT 3 AS n UNION ALL SELECT 4) AS w{0}", "decimal(38,28)"),
            ("WITH w AS (SELECT 3 AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM w{0}", "decimal(38,37)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types()
    {
        // Beside decimal(38,38) in a UNION, an int of n digits gives decimal(38, 38 - n). A run of one operation is one step, through its parentheses, and any other is a step of its own.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 3) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 70000) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 70000 AS n INTERSECT SELECT 3) AS q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT -70000 AS n INTERSECT SELECT 3) AS q{0}", "decimal(38,32)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT x.a AS n FROM (SELECT 3 AS a) AS x INTERSECT SELECT y.a FROM (SELECT 70000 AS a) AS y) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n INTERSECT SELECT 70000) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT MAX(3)) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT MAX(3) AS n INTERSECT SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(3 AS smallint) AS n INTERSECT SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT CAST(3 AS bigint)) AS q{0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT (SELECT 70000 UNION SELECT 800)) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM ((SELECT 3 AS n UNION ALL SELECT 70000) INTERSECT SELECT 800) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 70000 UNION SELECT 800) AS q{0}", "decimal(38,28)"),
            ("WITH c AS (SELECT 3 AS n), w AS (SELECT c.n FROM c INTERSECT SELECT 70000) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM w{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 INTERSECT SELECT 70000){0}", "decimal(38,37)"),
            ("SELECT 3 AS v INTERSECT SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38)){0}", "decimal(38,37)"),
            ("SELECT q.n + CAST(0.5 AS decimal(38,38)) AS v FROM (SELECT 3 AS n INTERSECT SELECT 70000) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 3) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 70000) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 70000 AS n EXCEPT SELECT 3) AS q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT -70000 AS n EXCEPT SELECT 3) AS q{0}", "decimal(38,32)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT x.a AS n FROM (SELECT 3 AS a) AS x EXCEPT SELECT y.a FROM (SELECT 70000 AS a) AS y) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n EXCEPT SELECT 70000) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT MAX(3)) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT MAX(3) AS n EXCEPT SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(3 AS smallint) AS n EXCEPT SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT CAST(3 AS bigint)) AS q{0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT (SELECT 70000 UNION SELECT 800)) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM ((SELECT 3 AS n UNION ALL SELECT 70000) EXCEPT SELECT 800) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 70000 UNION SELECT 800) AS q{0}", "decimal(38,28)"),
            ("WITH c AS (SELECT 3 AS n), w AS (SELECT c.n FROM c EXCEPT SELECT 70000) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM w{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 EXCEPT SELECT 70000){0}", "decimal(38,37)"),
            ("SELECT 3 AS v EXCEPT SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38)){0}", "decimal(38,37)"),
            ("SELECT q.n + CAST(0.5 AS decimal(38,38)) AS v FROM (SELECT 3 AS n EXCEPT SELECT 70000) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT 3 INTERSECT SELECT 70000{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT 3 EXCEPT SELECT 70000{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT 3 INTERSECT SELECT 70000){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v EXCEPT (SELECT 3 EXCEPT SELECT 70000){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION SELECT 70000) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION SELECT 70000){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION (SELECT 70000 UNION SELECT 800)){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION SELECT 70000){0}", "decimal(38,28)"),
            ("SELECT 3 AS v UNION SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION ALL SELECT 3) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION ALL SELECT 70000) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION ALL SELECT 70000){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION ALL (SELECT 70000 UNION ALL SELECT 800)){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION ALL SELECT 70000){0}", "decimal(38,28)"),
            ("SELECT 3 AS v UNION ALL SELECT 70000 UNION SELECT CAST(0.5 AS decimal(38,38)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS smallint) UNION ALL SELECT NULL){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS tinyint) UNION ALL SELECT NULL){0}", "decimal(38,35)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS bigint) UNION ALL SELECT 3){0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT 3 INTERSECT SELECT CAST(3 AS bigint)){0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT CAST(3 AS smallint) UNION (SELECT NULL UNION SELECT CAST(3 AS tinyint))){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT IIF(1 = 1, 4, p.id) FROM k2.product AS p UNION ALL SELECT COALESCE(NULL, 5)){0}", "decimal(38,37)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task What_folds_to_an_int_literal_or_to_a_constant_column_counts_its_digits_as_a_query()
    {
        // Beside decimal(38,38) n digits give decimal(38, 38 - n). A NULLIF of an int literal is that literal, or NULL, of one digit; one of a literal a tinyint or a smallint
        // holds counts that type's 3 or 5. COALESCE(NULL, a) and +a are a, so a column that is a literal is still one as a query, and never inside an expression.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 4){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(-70000, 4){0}", "decimal(38,32)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(2147483647, 4){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 70000){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3, 4){0}", "decimal(38,35)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(300, 4){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3, 3){0}", "decimal(38,35)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3000000000, 4){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(70000, 4), 5){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF((70000), 4){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (NULLIF(70000, 4)){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT +NULLIF(70000, 4){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -NULLIF(70000, 4){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, NULL){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, '4'){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 4.0){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, $4){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, @d){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT @d{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (SELECT 3){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, (SELECT 4)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, (NULLIF(70000, 4))){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT ISNULL(NULL, 3){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT ISNULL(NULL, 70000){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(3 AS int){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(70000 AS int){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -(3){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -(70000){0}", "decimal(38,32)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (70000){0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CAST(NULL AS int) AS int){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(70000 AS int), 4){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(NULLIF(3, 3) AS int){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(COUNT(*), 0){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 4) AS n) AS q{0}", "decimal(38,33)"),
            ("WITH q AS (SELECT NULLIF(70000, 4) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 4) AS n EXCEPT SELECT 9) AS q{0}", "decimal(38,33)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(70000, 4)) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 70000) AS n) AS q{0}", "decimal(38,37)"),
            ("WITH q AS (SELECT NULLIF(70000, 70000) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 70000) AS n EXCEPT SELECT 9) AS q{0}", "decimal(38,37)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(70000, 70000)) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(-70000, 4) AS n) AS q{0}", "decimal(38,32)"),
            ("WITH q AS (SELECT NULLIF(-70000, 4) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q{0}", "decimal(38,32)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(-70000, 4) AS n EXCEPT SELECT 9) AS q{0}", "decimal(38,32)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(-70000, 4)) AS v{0}", "decimal(38,32)"),
            ("SELECT IIF(p.credits > 0, CAST(0.5 AS decimal(38,38)), NULLIF(70000, 4)) AS v FROM k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT 3 AS n) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT 70000 AS n) AS q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT NULLIF(70000, 4) AS n) AS q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT CAST(NULL AS int) AS n) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n, NULL) FROM (SELECT 3 AS n) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, +q.n) FROM (SELECT 3 AS n) AS q{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(q.n AS int) FROM (SELECT 3 AS n) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + +NULLIF(3, 4) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + +NULLIF(70000, 4) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + COALESCE(NULL, (NULLIF(3, 4))) AS v{0}", "decimal(38,37)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), +q.n) AS v FROM (SELECT 3 AS n) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + +q.n AS v FROM (SELECT 3 AS n) AS q{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(3 AS int), 1 + 2){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(LEN('abc'), 3){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(IIF(1 = 1, NULL, 3) AS int){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(NULLIF(CAST(3 AS int), 3) AS int){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CAST(q.n AS int) AS int) FROM (SELECT CAST(NULL AS int) AS n) AS q{0}", "decimal(38,37)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_null_and_a_nullif_of_constants_count_one_digit_in_arithmetic_whatever_integer_they_are()
    {
        // A smallint counts 5 digits and a tinyint 3, but NULL in arithmetic one, where nothing cast it from another type; a bigint its 19.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS smallint) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS tinyint) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS bigint) AS v{0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CAST(NULL AS smallint) AS smallint) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + TRY_CAST(NULL AS smallint) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + COALESCE(NULL, CAST(NULL AS smallint)) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(NULL AS smallint), 4) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + +CAST(NULL AS smallint) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + -CAST(NULL AS smallint) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(3 AS smallint) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) * CAST(NULL AS smallint) AS v{0}", "decimal(38,36)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), CAST(NULL AS smallint)) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + q.n AS v FROM (SELECT CAST(NULL AS smallint) AS n) AS q{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(3 AS smallint), 3) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CAST(NULL AS int) AS smallint) AS v{0}", "decimal(38,33)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_nullif_with_a_null_constant_is_its_first_argument_and_a_null_one_counts_one_digit()
    {
        // NULLIF(a, NULL cast to anything) is a, so a column that is a literal counts its own digits as a query and an int's 10 inside an expression; but a NULL that a
        // column or a subquery gives doesn't drop the NULLIF. A NULL constant compared with anything, even a column, counts one digit.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULL) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, CAST(NULL AS int)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, NULL) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(q.m, CAST(NULL AS int))) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(q.m, NULL)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(q.m, CAST(NULL AS int)) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p) AS w{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(q.m, NULL) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p) AS w{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.k, TRY_CAST(NULL AS smallint)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.z, CONVERT(int, NULL)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, CAST(NULL AS varchar(9))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULLIF(CAST(NULL AS int), 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, IIF(1 = 1, NULL, 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(COALESCE(NULL, q.m), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(q.m, CAST(NULL AS int)), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, q.z) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, 4) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, (SELECT CAST(NULL AS int))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, q.z) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, @@ROWCOUNT) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(@d, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF((SELECT 4), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(p.credits, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(NULL AS int), q.m) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(NULL AS int), q.m) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(CAST(NULL AS int), q.m)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(CAST(NULL AS int), q.m) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p) AS w{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(NULL AS int), (SELECT 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL), p.credits) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(CAST(NULL AS int), q.m), @d) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, ABS(CAST(NULL AS int))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULLIF(CAST(NULL AS int), q.m)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_null_converted_with_a_style_counts_its_types_digits()
    {
        // Without a style it is the NULL constant, which counts one digit; with one, even NULL, the server doesn't fold it.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL){0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, 1){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(int, NULL, 1) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, 0){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, NULL){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, @d){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT TRY_CONVERT(int, NULL, 1){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + TRY_CONVERT(int, NULL, NULL) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, CONVERT(int, NULL, 1)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CONVERT(int, NULL, 1) AS int){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), NULL){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), CAST(NULL AS int)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CONVERT(int, NULL, 1), CAST(NULL AS int)) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), NULLIF(CAST(NULL AS int), @d)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, CONVERT(int, NULL, 1)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(CAST(NULL AS int), CONVERT(int, NULL, 1)){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT +CONVERT(int, NULL, 1){0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL) AS v{0}", "decimal(38,37)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL, 1) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(TRY_CONVERT(smallint, NULL, 1), NULL) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CONVERT(smallint, NULL, 1) AS smallint) AS v{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, q.z, 1) FROM (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, q.m, 1), NULL) FROM (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_nullif_with_a_column_that_is_only_null_is_its_first_argument()
    {
        // A column that is only NULL has no type, and is the NULL literal here too, whatever it is read through.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(1, d.n) AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,37)"),
            ("SELECT NULLIF(1, d.n) / 3.0 AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "numeric(8,6)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, (d.n)) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, d.n) AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(@d, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(70000, d.n), d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (VALUES (NULL), (NULL)) AS d (n) CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT NULL AS n UNION ALL SELECT NULL) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT e.n FROM (SELECT NULL AS n) AS e) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("WITH d AS (SELECT NULL AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, CAST(d.n AS int)) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n + 1) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN k2.product AS p{0}", "decimal(38,33)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_nullif_over_the_time_or_a_value_of_the_session_is_never_folded()
    {
        // Every one is an int of 10 digits.
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ROWCOUNT, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ERROR, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@TRANCOUNT, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@FETCH_STATUS, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@NESTLEVEL, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@CURSOR_ROWS, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@MAX_CONNECTIONS, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(@@ROWCOUNT AS int), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ROWCOUNT + 1, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(month, GETDATE()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSDATETIME()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, GETUTCDATE()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, CURRENT_TIMESTAMP), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSUTCDATETIME()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSDATETIMEOFFSET()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(YEAR(GETDATE()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEDIFF(day, '20200101', GETDATE()), 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@OPTIONS, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@TEXTSIZE, 0) AS v{0}", "decimal(38,28)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@LOCK_TIMEOUT, 0) AS v{0}", "decimal(38,28)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task A_run_in_parentheses_gives_every_operand_to_the_step_around_it_and_a_folded_int_widens_no_decimal()
    {
        // bigint counts 19 digits and money 15, whichever the column is; and decimal(10,2) beside a folded 4 or 5 is decimal(10,2), not decimal(12,2).
        (string Query, string Type)[] expected =
        [
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money) INTERSECT SELECT 0){0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT CAST(3 AS money) INTERSECT SELECT CAST(3 AS bigint)){0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money)){0}", "decimal(38,23)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money){0}", "decimal(38,23)"),
            ("SELECT DISTINCT x.n AS v FROM (SELECT CAST(3 AS bigint) AS n UNION SELECT CAST(3 AS bigint)) AS x UNION ALL SELECT 2147483647 UNION ALL SELECT CAST(3 AS money) INTERSECT SELECT CAST(0.5 AS decimal(38,38)){0}", "decimal(38,19)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT IIF(1 = 1, 4, 70000) AS n EXCEPT SELECT CAST(1.5 AS decimal(10,2))){0}", "decimal(38,30)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT COALESCE(NULL, 5) AS n EXCEPT SELECT CAST(1.5 AS decimal(10,2))) AS q{0}", "decimal(38,30)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(1.5 AS decimal(10,2)) AS n INTERSECT SELECT IIF(1 = 0, 70000, 4)) AS q{0}", "decimal(38,30)"),
            ("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n UNION ALL SELECT 1.5 UNION ALL SELECT COALESCE(NULL, 5)) AS q{0}", "decimal(38,37)"),
        ];
        var others = expected.Zip(await Everywhere(Described, [.. expected.Select(e => e.Query)])).Where(a => a.First.Type != a.Second).Select(a => $"{a.First.Query}: {a.Second}").ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
    }

    [Fact]
    public async Task Nullif_of_two_literals_is_folded_and_outside_arithmetic_a_tinyint_counts_its_types_digits()
    {
        // NULLIF(1, 0) is tinyint, and as a UNION's query, or beside a COALESCE's or a CASE's other values, counts tinyint's 3
        // digits. In arithmetic it is folded, however deeply nested in NULLIFs of literals, to its first
        // literal, or to NULL (one digit) when the two are equal, the second a number or a string holding one; NULLIF of a literal and a column is not, and
        // counts tinyint's.
        var types = await Types(Budget,
            "CAST(0.5 AS decimal(38,38)) + NULLIF(1, 0)", "p.budget / NULLIF(5, 5)", "p.budget / NULLIF(70000, 0)", "p.budget / NULLIF(21, 0.0)", "p.budget / NULLIF(-21, 0)",
            "p.budget / NULLIF(21, p.id)", "CAST(0.5 AS decimal(38,38)) + NULLIF(70000, 0)", "CAST(0.5 AS decimal(38,38)) + NULLIF(5, 5.0)",
            "CAST(0.5 AS decimal(38,38)) + NULLIF(1, p.id)", "p.budget / NULLIF(21, '0')", "CAST(0.5 AS decimal(38,38)) + NULLIF(1, '1')",
            "COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(1, 0))", "IIF(p.id > 0, CAST(0.5 AS decimal(38,38)), NULLIF(1, 0))",
            "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(1, 0), 0)", "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(70000, 0), 0)",
            "CAST(0.5 AS decimal(38,38)) + NULLIF(1, NULLIF(0, 1))", "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(1, 1), 0)",
            "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(21, 0), 21)", "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(NULLIF(123, 0), 0), 0)");
        Assert.Equal(["decimal(38,37)", "decimal(21,6)", "decimal(25,10)", "decimal(22,7)", "decimal(22,7)", "decimal(23,8)", "decimal(38,33)", "decimal(38,37)", "decimal(38,35)", "decimal(22,7)", "decimal(38,37)", "decimal(38,35)", "decimal(38,35)",
            "decimal(38,37)", "decimal(38,33)", "decimal(38,37)", "decimal(38,37)", "decimal(38,37)", "decimal(38,35)"], types);
        Assert.Equal(
            ["decimal(38,35)"],
            await Everywhere(Described, ["SELECT CAST(0.5 AS decimal(38,38)) AS v FROM k2.product UNION ALL SELECT NULLIF(1, 0){0}"]));
    }

    [Fact]
    public async Task A_negative_five_digit_literal_counts_six_digits_at_every_level_alone_or_folded_from_nullif()
    {
        // A_negative_int_literal_counts_its_own_digits_but_six_when_it_has_five, at every level and plan, and through the NULLIFs
        // arithmetic folds: -70000 counts six digits, so beside decimal(38,38) the scale is 32, and decimal(19,4) divided by it
        // has the scale 4 + 6 + 1. -9999 counts four and -100000 six, as their own.
        var types = await Types(Budget,
            "CAST(0.5 AS decimal(38,38)) + -70000", "CAST(0.5 AS decimal(38,38)) - -70000", "CAST(0.5 AS decimal(38,38)) + (-70000)",
            "CAST(0.5 AS decimal(38,38)) + NULLIF(-70000, 0)", "CAST(0.5 AS decimal(38,38)) + NULLIF(NULLIF(-70000, 0), 0)",
            "p.budget / NULLIF(-70000, 0)", "CAST(0.5 AS decimal(38,38)) + -9999", "CAST(0.5 AS decimal(38,38)) + -100000");
        Assert.Equal(["decimal(38,32)", "decimal(38,32)", "decimal(38,32)", "decimal(38,32)", "decimal(38,32)", "decimal(26,11)", "decimal(38,34)", "decimal(38,32)"], types);
    }

    [Fact]
    public async Task Division_by_nullif_of_zero_is_null_and_by_zero_an_error_unless_ansi_warnings_and_arithabort_are_both_off()
    {
        // The second product has no credits. NULLIF makes the division NULL under any options; dividing by the zero itself is
        // error 8134 unless the session has both ANSI_WARNINGS and ARITHABORT off, and then NULL.
        static string Divide(string options) => $"{options} SELECT CONCAT(ISNULL(CAST(p.budget / NULLIF(p.credits, 0) AS varchar(40)), 'NULL'), ' ', ISNULL(CAST(p.budget / p.credits AS varchar(40)), 'NULL')) FROM k2.product AS p WHERE p.id = 2{{0}};";
        Assert.Equal(
            ["error 8134", "error 8134", "error 8134", "NULL NULL"],
            await Everywhere(Scalar, [Divide("SET ANSI_WARNINGS ON; SET ARITHABORT ON;"), Divide("SET ANSI_WARNINGS OFF; SET ARITHABORT ON;"),
                Divide("SET ANSI_WARNINGS ON; SET ARITHABORT OFF;"), Divide("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;")]));
    }

    /// <summary>The server's description of the first column of <paramref name="query"/>'s first result set.</summary>
    private static async Task<string> Described(DbConnection connection, string query)
    {
        await using var describe = Command(connection, "SELECT ISNULL(system_type_name, CONCAT('error ', error_number)) FROM sys.dm_exec_describe_first_result_set(@q, N'@d int, @r int, @v nvarchar(max)', 0);", query);
        return (string)(await describe.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>A command in the scratch database's session, given <paramref name="query"/> as its parameter <c>@q</c>.</summary>
    private static DbCommand Command(DbConnection connection, string text, string query)
    {
        var command = connection.CreateCommand();
#pragma warning disable CA2100 // Observation tests' own batches; the query observed goes in as a parameter.
        command.CommandText = text;
#pragma warning restore CA2100
        command.Parameters.Add(new SqlParameter("@q", System.Data.SqlDbType.NVarChar, -1) { Value = query });
        return command;
    }

    // ---- when the server decides whether a value nests as JSON ----------------------------------------------------------

    private const string Products = "FROM k2.product AS p CROSS JOIN (SELECT JSON_QUERY(N'[1]') AS j, N'[3]' AS t) AS w CROSS JOIN k2.constant_json AS v CROSS JOIN k2.one_row AS o";

    [Fact]
    public async Task Coalesce_over_json_built_from_rows_is_text_wherever_it_nests_at_every_level()
    {
        // COALESCE is folded only to its first argument. JSON built from rows never is: an aggregate's (even of a literal, even
        // without FROM, through a view of a table), a FOR JSON subquery's, cast or converted to nvarchar(max), json_query of one
        // or of a table's column, and json_object of a column (never NULL, so its fallback is never taken); so COALESCE over it is text in FOR JSON and in json_object alike,
        // the fallback too. json_query of a constant is folded, through a subquery, a derived table or a view, and nests as JSON. json_query of a
        // parameter is text here, even under OPTION (RECOMPILE), but a CASE on one is not (below), so neither is relied on. As for
        // a CASE, in json_object a COALESCE whose last argument is JSON built here (json_array, a FOR JSON subquery, json_object)
        // nests as JSON, though it is text in FOR JSON.
        var nesting = await Nesting(Products,
            "COALESCE((SELECT CONVERT(nvarchar(max), JSON_ARRAYAGG(t.name ORDER BY t.name)) FROM k2.tag AS t WHERE t.product_id = p.id), N'[]')",
            "COALESCE((SELECT CAST(JSON_ARRAYAGG(t.name ORDER BY t.name) AS nvarchar(max)) FROM k2.tag AS t WHERE t.product_id = p.id), N'[]')",
            "COALESCE((SELECT JSON_ARRAYAGG(t.name ORDER BY t.name) FROM k2.tag_view AS t WHERE t.product_id = p.id), JSON_QUERY(N'[]'))",
            "COALESCE((SELECT JSON_OBJECTAGG(t.name: t.id) FROM k2.tag AS t WHERE t.product_id = p.id), N'{}')",
            "COALESCE((SELECT JSON_ARRAYAGG(1)), N'[]')",
            "COALESCE(JSON_QUERY((SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH)), N'[]')",
            "COALESCE(JSON_QUERY(p.doc), N'[]')",
            "COALESCE(JSON_OBJECT('a': p.ref), N'{}')",
            "COALESCE((SELECT TOP (1) JSON_QUERY(N'[1]') FROM k2.tag), N'[]')",
            "COALESCE(w.j, N'[]')",
            "COALESCE(v.j, N'[]')",
            "COALESCE(JSON_QUERY(@v), N'[]')",
            "COALESCE((SELECT JSON_ARRAYAGG(t.name ORDER BY t.id) FROM k2.tag AS t WHERE t.product_id = p.id), JSON_ARRAY())",
            "COALESCE((SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH), (SELECT 1 AS n FOR JSON PATH))",
            "COALESCE((SELECT JSON_ARRAYAGG(t.name ORDER BY t.id) FROM k2.tag AS t WHERE t.product_id = p.id), JSON_OBJECT('k': p.id))");
        Assert.Equal(
            OfThoseRun(
                [
                    """[{"id":1,"x":"[\"blue\",\"steel\"]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[\"blue\",\"steel\"]"}},{"o":{"x":"[]"}}]""",
                    """[{"id":1,"x":"[\"blue\",\"steel\"]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[\"blue\",\"steel\"]"}},{"o":{"x":"[]"}}]""",
                    """[{"id":1,"x":"[\"blue\",\"steel\"]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[\"blue\",\"steel\"]"}},{"o":{"x":"[]"}}]""",
                    """[{"id":1,"x":"{\"steel\":1,\"blue\":2}"},{"id":2,"x":"{}"}] | [{"o":{"x":"{\"steel\":1,\"blue\":2}"}},{"o":{"x":"{}"}}]""",
                    """[{"id":1,"x":"[1]"},{"id":2,"x":"[1]"}] | [{"o":{"x":"[1]"}},{"o":{"x":"[1]"}}]""",
                    """[{"id":1,"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"}},{"o":{"x":"[]"}}]""",
                    """[{"id":1,"x":"[1,2]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[1,2]"}},{"o":{"x":"[]"}}]""",
                    """[{"id":1,"x":"{\"a\":42}"},{"id":2,"x":"{\"a\":null}"}] | [{"o":{"x":"{\"a\":42}"}},{"o":{"x":"{\"a\":null}"}}]""",
                    """[{"id":1,"x":[1]},{"id":2,"x":[1]}] | [{"o":{"x":[1]}},{"o":{"x":[1]}}]""",
                    """[{"id":1,"x":[1]},{"id":2,"x":[1]}] | [{"o":{"x":[1]}},{"o":{"x":[1]}}]""",
                    """[{"id":1,"x":[1]},{"id":2,"x":[1]}] | [{"o":{"x":[1]}},{"o":{"x":[1]}}]""",
                    """[{"id":1,"x":"[9]"},{"id":2,"x":"[9]"}] | [{"o":{"x":"[9]"}},{"o":{"x":"[9]"}}]""",
                    """[{"id":1,"x":"[\"steel\",\"blue\"]"},{"id":2,"x":"[]"}] | [{"o":{"x":["steel","blue"]}},{"o":{"x":[]}}]""",
                    """[{"id":1,"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"},{"id":2,"x":"[{\"n\":1}]"}] | [{"o":{"x":[{"name":"steel"},{"name":"blue"}]}},{"o":{"x":[{"n":1}]}}]""",
                    """[{"id":1,"x":"[\"steel\",\"blue\"]"},{"id":2,"x":"{\"k\":2}"}] | [{"o":{"x":["steel","blue"]}},{"o":{"x":{"k":2}}}]""",
                ],
                nesting),
            nesting);
    }

    [Fact]
    public async Task A_case_over_json_on_a_tables_column_is_text_where_its_last_result_is_null_or_a_literal()
    {
        // A CASE or IIF whose condition reads a table's column is never folded to one result, and in FOR JSON it is text. In
        // json_object it is text too where its last result is absent, NULL, a string literal or json_query of one, but JSON
        // where its last result is JSON built here. A condition on a parameter is folded under OPTION (RECOMPILE), and the CASE
        // is then JSON in json_object.
        var nesting = await Nesting(Products,
            "CASE WHEN p.ref IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('system': 'x', 'id': p.ref)) END",
            "CASE WHEN p.ref IS NOT NULL THEN JSON_OBJECT('id': p.ref) END",
            "IIF(p.ref IS NOT NULL, JSON_OBJECT('id': p.ref), NULL)",
            "CASE WHEN p.ref IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('id': p.ref)) ELSE N'[]' END",
            "CASE WHEN p.ref = 42 THEN JSON_OBJECT('id': p.ref) ELSE JSON_QUERY(N'[]') END",
            "CASE WHEN o.n = 5 THEN JSON_OBJECT('id': p.id) END",
            "CASE WHEN p.ref IS NULL THEN NULL ELSE JSON_OBJECT('id': p.ref) END",
            "CASE WHEN p.ref IS NOT NULL THEN JSON_OBJECT('id': p.ref) ELSE JSON_ARRAY(1, 2) END",
            "CASE WHEN @r IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('id': @r)) END",
            "CASE WHEN p.ref IS NOT NULL OR 1 = 1 THEN JSON_OBJECT('id': p.id) END",
            "CASE WHEN p.ref = 42 THEN (SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH) ELSE N'[]' END");
        Assert.Equal(
            Here(
            [
                """[{"id":1,"x":"{\"system\":\"x\",\"id\":42}"},{"id":2}] | [{"o":{"x":"{\"system\":\"x\",\"id\":42}"}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2}] | [{"o":{"x":"{\"id\":42}"}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2}] | [{"o":{"x":"{\"id\":42}"}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2,"x":"[]"}] | [{"o":{"x":"{\"id\":42}"}},{"o":{"x":"[]"}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2,"x":"[]"}] | [{"o":{"x":"{\"id\":42}"}},{"o":{"x":"[]"}}]""",
                """[{"id":1,"x":"{\"id\":1}"},{"id":2,"x":"{\"id\":2}"}] | [{"o":{"x":"{\"id\":1}"}},{"o":{"x":"{\"id\":2}"}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2}] | [{"o":{"x":{"id":42}}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"{\"id\":42}"},{"id":2,"x":"[1,2]"}] | [{"o":{"x":{"id":42}}},{"o":{"x":[1,2]}}]""",
                """[{"id":1,"x":"{\"id\":7}"},{"id":2,"x":"{\"id\":7}"}] | [{"o":{"x":"{\"id\":7}"}},{"o":{"x":"{\"id\":7}"}}] @ 130, 140, 150, 160, 170"""
                    + """ | [{"id":1,"x":"{\"id\":7}"},{"id":2,"x":"{\"id\":7}"}] | [{"o":{"x":{"id":7}}},{"o":{"x":{"id":7}}}] @ 130 recompile, 140 recompile, 150 recompile, 160 recompile, 170 recompile""",
                """[{"id":1,"x":{"id":1}},{"id":2,"x":{"id":2}}] | [{"o":{"x":{"id":1}}},{"o":{"x":{"id":2}}}]""",
                """[{"id":1,"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"},{"id":2,"x":"[]"}] | [{"o":{"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"}},{"o":{"x":"[]"}}]""",
            ]),
            nesting);
    }

    [Fact]
    public async Task Json_of_a_type_shorter_than_max_stays_json_through_case_and_coalesce()
    {
        // JSON that is not nvarchar(max) (json_query of a literal is nvarchar(4000), of a cast to nvarchar(200) that type) nests
        // as JSON through a CASE on a table's column, a COALESCE and a NULLIF, where the same over nvarchar(max) JSON is text.
        var nesting = await Nesting(Products,
            "CASE WHEN p.ref IS NOT NULL THEN JSON_QUERY(N'{\"a\":1}') END",
            "CASE WHEN p.ref IS NOT NULL THEN JSON_QUERY(CAST(JSON_OBJECT('id': p.ref) AS nvarchar(200))) END",
            "COALESCE(JSON_QUERY(CAST(JSON_OBJECT('id': p.ref) AS nvarchar(200))), N'[]')",
            "NULLIF(JSON_QUERY(CAST(JSON_OBJECT('id': p.ref) AS nvarchar(200))), N'')");
        Assert.Equal(
            [
                """[{"id":1,"x":{"a":1}},{"id":2}] | [{"o":{"x":{"a":1}}},{"o":{"x":null}}]""",
                """[{"id":1,"x":{"id":42}},{"id":2}] | [{"o":{"x":{"id":42}}},{"o":{"x":null}}]""",
                """[{"id":1,"x":{"id":42}},{"id":2,"x":{"id":null}}] | [{"o":{"x":{"id":42}}},{"o":{"x":{"id":null}}}]""",
                """[{"id":1,"x":{"id":42}},{"id":2,"x":{"id":null}}] | [{"o":{"x":{"id":42}}},{"o":{"x":{"id":null}}}]""",
            ],
            nesting);
    }

    [Fact]
    public async Task Nullif_over_json_text_is_text_or_null_in_every_context()
    {
        // NULLIF over JSON text (FOR JSON WITHOUT_ARRAY_WRAPPER) is that text, or NULL when it equals the other argument, and
        // text wherever it nests. Over live JSON it is text in FOR JSON but JSON in json_object.
        var nesting = await Nesting(Products,
            "NULLIF((SELECT TOP (1) t.name AS n FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), N'')",
            """NULLIF((SELECT TOP (1) t.name AS n FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), N'{"n":"steel"}')""",
            "NULLIF((SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH), N'')",
            "NULLIF(JSON_QUERY(p.doc), N'[]')");
        Assert.Equal(
            [
                """[{"id":1,"x":"{\"n\":\"steel\"}"},{"id":2}] | [{"o":{"x":"{\"n\":\"steel\"}"}},{"o":{"x":null}}]""",
                """[{"id":1},{"id":2}] | [{"o":{"x":null}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"},{"id":2}] | [{"o":{"x":[{"name":"steel"},{"name":"blue"}]}},{"o":{"x":null}}]""",
                """[{"id":1,"x":"[1,2]"},{"id":2}] | [{"o":{"x":[1,2]}},{"o":{"x":null}}]""",
            ],
            nesting);
    }

    [Fact]
    public async Task A_union_over_json_built_from_rows_is_text_in_every_row()
    {
        // A set operation's column has one form for every row. A UNION's is text, whatever the order, when one query's JSON is
        // built from rows (json_query of a column, a FOR JSON or aggregate subquery, json_object) or is json_object of
        // constants, and JSON only when every query's JSON is json_query of a constant, a text query then written into the JSON
        // as it is. EXCEPT keeps the first query's form, JSON for json_query of a column.
        static string Union(string sql) => $"SELECT CONCAT((SELECT u.k, u.x FROM ({sql}) AS u ORDER BY u.k FOR JSON PATH), ' | ', (SELECT JSON_OBJECT('x': u.x) AS o FROM ({sql}) AS u ORDER BY u.k FOR JSON PATH)){{0}}";
        var nesting = await Everywhere(Scalar, [
            Union("SELECT p.id AS k, JSON_QUERY(JSON_OBJECT('a': p.id)) AS x FROM k2.product AS p UNION ALL SELECT 9, JSON_QUERY(JSON_OBJECT('b': 2))"),
            Union("SELECT 0 AS k, JSON_QUERY(N'[]') AS x UNION ALL SELECT p.id, JSON_QUERY(p.doc) FROM k2.product AS p WHERE p.doc IS NOT NULL"),
            Union("SELECT 9 AS k, (SELECT 1 AS a FOR JSON PATH) AS x UNION ALL SELECT 0, JSON_QUERY(N'[]')"),
            Union("SELECT p.id AS k, JSON_QUERY((SELECT t.name FROM k2.tag AS t WHERE t.product_id = p.id ORDER BY t.id FOR JSON PATH)) AS x FROM k2.product AS p UNION ALL SELECT 9, JSON_QUERY((SELECT 1 AS a FOR JSON PATH))"),
            Union("SELECT 9 AS k, (SELECT JSON_ARRAYAGG(t.name ORDER BY t.id) FROM k2.tag AS t) AS x UNION ALL SELECT 0, JSON_QUERY(N'[]')"),
            Union("SELECT 9 AS k, JSON_OBJECT('b': 2) AS x UNION ALL SELECT 0, JSON_QUERY(N'[]')"),
            Union("SELECT 1 AS k, JSON_QUERY(N'[1]') AS x UNION ALL SELECT 9, N'plain'"),
            Union("SELECT p.id AS k, JSON_QUERY(p.doc) AS x FROM k2.product AS p WHERE p.doc IS NOT NULL EXCEPT SELECT 0, JSON_QUERY(N'[]')"),
        ]);
        Assert.Equal(
            OfThoseRun(
                [
                    """[{"k":1,"x":"{\"a\":1}"},{"k":2,"x":"{\"a\":2}"},{"k":9,"x":"{\"b\":2}"}] | [{"o":{"x":"{\"a\":1}"}},{"o":{"x":"{\"a\":2}"}},{"o":{"x":"{\"b\":2}"}}]""",
                    """[{"k":0,"x":"[]"},{"k":1,"x":"[1,2]"}] | [{"o":{"x":"[]"}},{"o":{"x":"[1,2]"}}]""",
                    """[{"k":0,"x":"[]"},{"k":9,"x":"[{\"a\":1}]"}] | [{"o":{"x":"[]"}},{"o":{"x":"[{\"a\":1}]"}}]""",
                    """[{"k":1,"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"},{"k":2},{"k":9,"x":"[{\"a\":1}]"}] | [{"o":{"x":"[{\"name\":\"steel\"},{\"name\":\"blue\"}]"}},{"o":{"x":null}},{"o":{"x":"[{\"a\":1}]"}}]""",
                    """[{"k":0,"x":"[]"},{"k":9,"x":"[\"steel\",\"blue\"]"}] | [{"o":{"x":"[]"}},{"o":{"x":"[\"steel\",\"blue\"]"}}]""",
                    """[{"k":0,"x":"[]"},{"k":9,"x":"{\"b\":2}"}] | [{"o":{"x":"[]"}},{"o":{"x":"{\"b\":2}"}}]""",
                    """[{"k":1,"x":[1]},{"k":9,"x":plain}] | [{"o":{"x":[1]}},{"o":{"x":plain}}]""",
                    """[{"k":1,"x":[1,2]}] | [{"o":{"x":[1,2]}}]""",
                ],
                nesting),
            nesting);
    }
}
