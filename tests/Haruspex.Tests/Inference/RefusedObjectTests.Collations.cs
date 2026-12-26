using Haruspex.Cli;

namespace Haruspex.Tests.Inference;

// Two strings compared or combined whose collations conflict: CollationRefusals (observed: RefusedCollationObservationTests).
public partial class RefusedObjectTests
{
    private const string Collated = """
        CREATE TABLE dbo.w (
            id int NOT NULL,
            a varchar(20) COLLATE Latin1_General_CI_AI NOT NULL,
            k varchar(20) COLLATE Latin1_General_CS_AS NULL,
            n nvarchar(20) COLLATE Latin1_General_CS_AS NULL,
            d varchar(20) NULL,
            x text COLLATE Latin1_General_CS_AS NULL,
            on_day date NULL,
            u varchar(20) COLLATE Latin1_General_100_CI_AI_SC_UTF8 NULL,
            u0 varchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            un nvarchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            ca AS UPPER(a),
            ci AS CAST(id AS varchar(9)));
        GO
        CREATE VIEW dbo.wv AS SELECT a, 'x' AS l, k COLLATE Latin1_General_CI_AI AS e, k + 'x' AS kx FROM dbo.w;
        GO
        CREATE FUNCTION dbo.wf (@x varchar(9)) RETURNS TABLE AS RETURN (SELECT @x AS p, k FROM dbo.w);
        GO
        CREATE FUNCTION dbo.ws (@x varchar(9)) RETURNS varchar(9) AS BEGIN RETURN @x END;
        """;

    private const string Two = "strings of two collations, Latin1_General_CI_AI and Latin1_General_CS_AS";

    [Theory]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = w.k", $"w.a = w.k compares {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = w.n", $"w.a = w.n compares {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT w.a + w.k AS z FROM dbo.w AS w", $"w.a + w.k combines {Two}, which SQL Server refuses (error 457), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT REPLACE(w.a, w.k, 'y') AS z FROM dbo.w AS w", $"REPLACE(w.a, w.k, 'y') is given {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT w.id, w.a FROM dbo.w AS w UNION SELECT w.id, w.k FROM dbo.w AS w", $"UNION compares {Two} in column 2, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT w.a FROM dbo.w AS w UNION ALL SELECT 'x' UNION ALL SELECT w.k FROM dbo.w AS w", $"UNION ALL combines {Two} in column 1, which SQL Server refuses (error 457), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT q.c FROM dbo.w AS w CROSS APPLY (VALUES (w.a), (w.k)) AS q (c)", $"VALUES combines {Two} in column 1, which SQL Server refuses (error 457), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a COLLATE Latin1_General_CI_AI = w.a COLLATE Latin1_General_CS_AS", $"w.a COLLATE Latin1_General_CI_AI = w.a COLLATE Latin1_General_CS_AS compares {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give them one collation.")]
    // Two COLLATEs are refused with 468 where the strings are combined too, though one is national.
    [InlineData("SELECT w.a COLLATE Latin1_General_CI_AI + w.n COLLATE Latin1_General_CS_AS AS z FROM dbo.w AS w", $"w.a COLLATE Latin1_General_CI_AI + w.n COLLATE Latin1_General_CS_AS combines {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give them one collation.")]
    public void Two_strings_whose_collations_conflict_refuse_the_module(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
    }

    [Theory]
    [InlineData("w.a LIKE w.k", "468")]
    [InlineData("w.a IN ('x', w.k)", "468")]
    [InlineData("w.a IN (SELECT i.k FROM dbo.w AS i)", "468")]
    [InlineData("w.a = ANY (SELECT i.k FROM dbo.w AS i)", "468")]
    [InlineData("w.a BETWEEN 'a' AND w.k", "468")]
    [InlineData("w.a IS DISTINCT FROM w.k", "468")]
    [InlineData("w.a LIKE 'x' ESCAPE w.k", "468")]
    [InlineData("NULLIF(w.a, w.k) IS NULL", "468")]
    [InlineData("CASE w.a WHEN w.k THEN 1 END = 1", "468")]
    [InlineData("CHARINDEX(w.a, w.k) > 0", "468")]
    [InlineData("STUFF(w.a, 1, 1, w.k) = 'x'", "468")]
    [InlineData("TRIM(w.a FROM w.k) = 'x'", "468")]
    [InlineData("REGEXP_LIKE(w.a, w.k)", "468")]
    [InlineData("COALESCE(w.a, w.k) = 'x'", "457")]
    [InlineData("IIF(w.id = 1, w.a, w.k) = 'x'", "457")]
    [InlineData("CASE WHEN w.id = 1 THEN w.a ELSE w.k END = 'x'", "457")]
    [InlineData("CHOOSE(w.id, w.a, w.k) = 'x'", "457")]
    [InlineData("JSON_VALUE(w.a, w.n) = 'x'", "457")]
    // The collation of each as haruspex follows it.
    [InlineData("w.ca = w.k", "468")]
    [InlineData("w.a = w.ci", "468")]
    [InlineData("w.a = w.d", "468")]
    [InlineData("UPPER(w.a) = LEFT(w.k, 2)", "468")]
    [InlineData("CAST(w.a AS nvarchar(9)) = w.k", "468")]
    [InlineData("w.a + 'x' = w.k", "468")]
    [InlineData("ISNULL(w.a, w.k) = w.k", "468")]
    [InlineData("w.a = (SELECT TOP (1) i.k FROM dbo.w AS i)", "468")]
    [InlineData("w.a = (SELECT TOP (1) q.c FROM (SELECT i.k AS c FROM dbo.w AS i) AS q)", "468")]
    [InlineData("w.a = ANY (SELECT v.kx FROM dbo.wv AS v)", "468")]
    [InlineData("w.a = ANY (SELECT v.l FROM dbo.wv AS v)", "468")]
    [InlineData("w.k = ANY (SELECT v.e FROM dbo.wv AS v)", "468")]
    [InlineData("w.a = ANY (SELECT f.p FROM dbo.wf('x') AS f)", "468")]
    // A difference in _UTF8 alone counts between two strings neither of which is national.
    [InlineData("w.u = w.u0", "468")]
    [InlineData("w.u + w.u0 = 'x'", "457")]
    [InlineData("w.u + w.u0 + N'x' = 'x'", "457")]
    [InlineData("w.u IN (w.u0, N'x')", "468")]
    public void Each_place_two_strings_meet_in_refuses_the_module(string condition, string error)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT 1 AS z FROM dbo.w AS w WHERE {condition}", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("w.a = 'x'")]
    [InlineData("w.a = w.k COLLATE Latin1_General_CI_AI")]
    [InlineData("w.a = w.k COLLATE DATABASE_DEFAULT")]
    [InlineData("w.a + w.k COLLATE Latin1_General_CI_AI = 'x'")]
    [InlineData("w.k = w.n")]
    [InlineData("w.a = CAST(w.id AS varchar(9))")]
    [InlineData("w.a = w.id")]
    [InlineData("w.a = dbo.ws(w.k)")]
    [InlineData("w.a = DB_NAME()")]
    [InlineData("w.a = FORMAT(w.id, w.k)")]
    [InlineData("w.a = ISNULL('x', w.k)")]
    [InlineData("w.a = COALESCE('x', 'y')")]
    [InlineData("w.a IN (SELECT v.e FROM dbo.wv AS v)")]
    [InlineData("STUFF(w.a, 1, 1, 'x') = w.a")]
    [InlineData("QUOTENAME(w.a) = w.a")]
    [InlineData("w.un = w.u")]
    [InlineData("w.un = w.u0")]
    [InlineData("REPLACE(w.u, w.u0, N'x') = 'x'")]
    [InlineData("N'x' + w.u + w.u0 = 'x'")]
    [InlineData("w.u IN (w.u, N'x')")]
    [InlineData("CAST(w.un COLLATE Latin1_General_100_CI_AI_SC AS varchar(9)) = w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8")]
    // A COLLATE decides for the strings it stands beside, whatever their columns' are.
    [InlineData("w.a COLLATE Latin1_General_BIN2 + w.k = 'x'")]
    // The string it reads is national or of a max type, so one without a collation is made (451).
    [InlineData("JSON_VALUE(w.n, w.a) = 'x'")]
    [InlineData("w.a + STRING_ESCAPE(w.k, 'json') = 'x'")]
    [InlineData("w.u LIKE w.u0 ESCAPE N'x'")]
    public void A_string_that_gives_way_to_the_other_refuses_nothing(string condition)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT 1 AS z FROM dbo.w AS w WHERE {condition}", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("SELECT w.a AS z FROM dbo.w AS w UNION ALL SELECT w.k COLLATE Latin1_General_CI_AI FROM dbo.w AS w")]
    [InlineData("SELECT w.a AS z FROM dbo.w AS w UNION ALL SELECT w.n FROM dbo.w AS w")]
    [InlineData("SELECT w.a AS z FROM dbo.w AS w UNION ALL SELECT w.k FROM dbo.w AS w UNION ALL SELECT 1")]
    // An EXCEPT or an INTERSECT gives its first query's string, as firm as it was where the operation settled on its collation.
    [InlineData("SELECT 'x' AS z EXCEPT SELECT w.d FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w")]
    [InlineData("(SELECT 'x' AS z INTERSECT SELECT w.d FROM dbo.w AS w) UNION SELECT w.a FROM dbo.w AS w")]
    [InlineData("SELECT w.d AS z FROM dbo.w AS w EXCEPT SELECT w.a COLLATE DATABASE_DEFAULT FROM dbo.w AS w UNION SELECT w.a COLLATE Latin1_General_BIN FROM dbo.w AS w")]
    [InlineData("SELECT w.k AS z FROM dbo.w AS w EXCEPT SELECT CAST(w.a AS varchar(max)) COLLATE Latin1_General_CS_AS FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w")]
    // Made national, or a max as above, a column's string is as firm as the COLLATE beside it, though it had that collation before.
    [InlineData("SELECT w.k AS z FROM dbo.w AS w EXCEPT SELECT N'x' COLLATE Latin1_General_CS_AS UNION SELECT w.a FROM dbo.w AS w")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a IN (SELECT 'x' EXCEPT SELECT v.d FROM dbo.w AS v)")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = (SELECT 'x' INTERSECT SELECT w.d)")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w JOIN (SELECT 'x' AS c EXCEPT SELECT v.d FROM dbo.w AS v) AS q ON q.c = w.a")]
    [InlineData("WITH q (c) AS (SELECT 'x' EXCEPT SELECT v.d FROM dbo.w AS v) SELECT 1 AS z FROM q JOIN dbo.w AS w ON q.c = w.a")]
    public void A_set_operation_that_the_server_takes_refuses_nothing(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("SELECT w.on_day AS z, w.a FROM dbo.w AS w UNION ALL SELECT w.id, w.k FROM dbo.w AS w", "457")]
    [InlineData("SELECT w.x AS z, w.a FROM dbo.w AS w UNION SELECT w.x, w.k FROM dbo.w AS w", "5335")]
    [InlineData("SELECT w.a AS z, w.x FROM dbo.w AS w UNION SELECT w.k, w.x FROM dbo.w AS w", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.k IN (w.a + w.k, w.a)", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.k IN (w.a, w.a + w.k)", "457")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.k BETWEEN w.a AND w.a + w.k", "468")]
    [InlineData("SELECT CASE w.a WHEN 'x' THEN w.a + w.k WHEN w.k THEN 'y' END AS z FROM dbo.w AS w", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.x = w.a", "402")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a IN ('y', w.x)", "402")]
    [InlineData("DECLARE @t TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, k varchar(9) COLLATE Latin1_General_CS_AS, CHECK (a = k)); SELECT 1 AS z", "468")]
    // LIKE and its ESCAPE combine their strings at once.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE 'x' LIKE w.k ESCAPE w.a", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE 'x' COLLATE Latin1_General_BIN2 ESCAPE 'y' COLLATE Latin1_General_CS_AS", "468")]
    // The first query's string stays a column where the other's COLLATE names its own collation, and is else converted to it. A UNION combines the two.
    [InlineData("SELECT w.a AS z FROM dbo.w AS w EXCEPT SELECT w.d COLLATE Latin1_General_CI_AI FROM dbo.w AS w UNION SELECT w.d FROM dbo.w AS w", "468")]
    [InlineData("SELECT w.k AS z FROM dbo.w AS w EXCEPT SELECT CAST(w.a AS varchar(90)) COLLATE Latin1_General_CS_AS FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w", "468")]
    [InlineData("SELECT 'x' AS z EXCEPT SELECT w.k FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a IN (SELECT 'x' UNION SELECT v.d FROM dbo.w AS v)", "468")]
    public void The_error_named_is_the_one_the_server_gives_first(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    // One COLLATE decides for all three strings of a LIKE, and a function that makes its strings national takes two that differ in _UTF8 alone for one.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE w.k ESCAPE 'x' COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT JSON_QUERY(w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8, w.d COLLATE Latin1_General_100_CI_AI_SC) AS z FROM dbo.w AS w")]
    [InlineData("SELECT JSON_MODIFY(w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8, '$.x', w.d COLLATE Latin1_General_100_CI_AI_SC) AS z FROM dbo.w AS w")]
    [InlineData("SELECT QUOTENAME(w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8, w.d COLLATE Latin1_General_100_CI_AI_SC) AS z FROM dbo.w AS w")]
    // Refused for a window function (4108), unless what conflicts stands before it.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w JOIN dbo.w AS v ON w.a = v.k AND ROW_NUMBER() OVER (ORDER BY w.id) = 1")]
    [InlineData("DELETE w FROM dbo.w AS w WHERE w.a = w.k AND ROW_NUMBER() OVER (ORDER BY w.id) = 1")]
    [InlineData("UPDATE w SET id = ROW_NUMBER() OVER (ORDER BY NULLIF(w.a, w.k)) FROM dbo.w AS w")]
    [InlineData("UPDATE w SET id = 1 FROM dbo.w AS w WHERE ROW_NUMBER() OVER (ORDER BY w.id) = 1 AND w.a = w.k")]
    [InlineData("MERGE dbo.w AS w USING dbo.w AS s ON w.id = s.id WHEN MATCHED AND ROW_NUMBER() OVER (ORDER BY s.id) = 1 AND w.a = s.k THEN DELETE")]
    [InlineData("INSERT INTO dbo.w (id, a) VALUES (ROW_NUMBER() OVER (ORDER BY (SELECT 1)), NULLIF('x' COLLATE Latin1_General_CI_AI, 'y' COLLATE Latin1_General_CS_AS))")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE ROW_NUMBER() OVER (ORDER BY w.id) = 1 AND w.a = w.k")]
    public void Nothing_is_refused_for_what_the_server_takes_or_may_refuse_first_for_something_else(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("JSON_VALUE")]
    [InlineData("JSON_QUERY")]
    [InlineData("JSON_MODIFY")]
    [InlineData("QUOTENAME")]
    [InlineData("STRING_ESCAPE")]
    [InlineData("CONCAT")]
    [InlineData("CONCAT_WS")]
    [InlineData("REPLACE")]
    [InlineData("STUFF")]
    [InlineData("UPPER")]
    [InlineData("LEFT")]
    [InlineData("ISNULL")]
    [InlineData("CHOOSE")]
    [InlineData("MAX")]
    [InlineData("STRING_AGG")]
    [InlineData("CHECKSUM")]
    [InlineData("FORMAT")]
    [InlineData("ASCII")]
    [InlineData("REGEXP_REPLACE")]
    [InlineData("dbo.ws")]
    public void A_call_without_the_arguments_it_needs_is_read_all_the_same(string function)
    {
        // A JSON_VALUE of one argument doesn't parse.
        foreach (var arguments in function == "JSON_VALUE" ? [""] : new[] { "", "w.a", "CONCAT(w.a, w.k)" })
        {
            var (outcome, reader) = InKind("procedure", "", $"SELECT 1 AS z FROM dbo.w AS w WHERE {function}({arguments}) + w.a = 'x'", "Latin1_General_100_CI_AS", 170, Collated);

            Assert.Contains(outcome.Expected().Objects, o => o.Id == reader);
        }
    }

    [Fact]
    public void A_cte_that_reads_itself_has_the_collation_of_its_first_query()
    {
        var (outcome, _) = InKind("procedure", "WITH c (a) AS (SELECT w.a FROM dbo.w AS w UNION ALL SELECT c.a FROM c)", "SELECT 1 AS z FROM c JOIN dbo.w AS v ON c.a = v.k", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains("(error 468)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CHECK (a = 'x')", 1)]
    // The table isn't created, so the procedure is, and fails when it runs.
    [InlineData("CHECK (a = k)", 0)]
    [InlineData("c AS a + k", 0)]
    public void Nothing_is_refused_over_a_table_whose_own_collations_conflict(string part, int warnings)
    {
        var table = $"CREATE TABLE dbo.w2 (a varchar(9) COLLATE Latin1_General_CI_AI NOT NULL, k varchar(9) COLLATE Latin1_General_CS_AS NOT NULL, {part});";
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS z FROM dbo.w2 AS w WHERE w.a = w.k", "Latin1_General_100_CI_AS", 170, table);

        Assert.Equal(warnings, Refusals(outcome).Count);
    }

    [Theory]
    [InlineData("varchar(9) COLLATE Latin1_General_CS_AS")]
    [InlineData("varchar(9)")]
    public void A_temporary_table_s_column_is_compared_only_when_the_statement_runs(string type)
    {
        var (outcome, _) = InKind("procedure", $"CREATE TABLE #t (z {type});", "SELECT t.z FROM #t AS t JOIN dbo.w AS w ON w.a = t.z", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
        Assert.Empty(outcome.Expected().Unknowns);
    }

    [Fact]
    public void A_list_is_compared_from_its_last_value()
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS z FROM dbo.w AS w WHERE w.a IN (w.k, w.d)", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains("Latin1_General_CI_AI and Latin1_General_100_CI_AS (", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_values_list_with_a_window_function_is_not_said_to_conflict()
    {
        // It is refused for the window function (4108).
        var (outcome, _) = InKind("procedure", "", "SELECT q.c AS z FROM dbo.w AS w CROSS APPLY (VALUES (MAX(w.a) OVER ()), (w.k)) AS q (c)", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("view")]
    [InlineData("inline")]
    [InlineData("multi")]
    [InlineData("scalar")]
    [InlineData("trigger")]
    public void Each_kind_of_module_is_refused_for_the_collations_it_compares(string kind)
    {
        var (outcome, _) = InKind(kind, "", "SELECT w.id AS z FROM dbo.w AS w WHERE w.a = w.k", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains("(error 468)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_two_collations_that_are_named_conflict_where_the_database_s_is_not_known()
    {
        Assert.Empty(Refused("w.a = w.d"));
        Assert.Contains("(error 468)", Assert.Single(Refused("w.a = w.k")), StringComparison.Ordinal);

        static List<string> Refused(string condition) => [.. Refusals(InKind("procedure", "", $"SELECT 1 AS z FROM dbo.w AS w WHERE {condition}", null, 170, Collated).Outcome).Select(d => d.Message)];
    }

    [Fact]
    public void A_message_says_where_the_database_s_collation_comes_from()
    {
        const string Body = "SELECT 1 AS z FROM dbo.w AS w WHERE w.a = w.d;";
        using var dir = new TempDirectory();
        dir.File("tables.sql", Collated);
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p1 AS {Body}");
        var project = dir.File("db.sqlproj", """
            <Project ToolsVersion="4.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <Name>db</Name>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
                <DefaultCollation>Latin1_General_CS_AS</DefaultCollation>
              </PropertyGroup>
              <ItemGroup><Build Include="tables.sql" /><Build Include="p.sql" /></ItemGroup>
            </Project>
            """);

        Assert.Contains("Latin1_General_CI_AI and Latin1_General_100_CI_AS (the database's, by the config file's collation), which", Message(SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS", compatibilityLevel: 170)), StringComparison.Ordinal);
        Assert.Contains("Latin1_General_CI_AI and Latin1_General_CS_AS (the database's, by the project's settings), which", Message(SqlProject.LoadProject(project, [])), StringComparison.Ordinal);

        static string Message(SqlProject read) => Assert.Single(Refusals(read.Infer(read.Select([ObjectPattern.Parse("dbo.p1")]).Procedures))).Message;
    }
}
