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
            nx ntext COLLATE Latin1_General_100_CI_AS NULL,
            on_day date NULL,
            u varchar(20) COLLATE Latin1_General_100_CI_AI_SC_UTF8 NULL,
            u0 varchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            un nvarchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            ca AS UPPER(a),
            ci AS CAST(id AS varchar(9)));
        GO
        CREATE VIEW dbo.wl AS SELECT 'x' AS l;
        GO
        CREATE VIEW dbo.wv AS SELECT a, 'x' AS l, k COLLATE Latin1_General_CI_AI AS e, k + 'x' AS kx FROM dbo.w;
        GO
        CREATE FUNCTION dbo.wf (@x varchar(9)) RETURNS TABLE AS RETURN (SELECT @x AS p);
        GO
        CREATE FUNCTION dbo.ws (@x varchar(9)) RETURNS varchar(9) AS BEGIN RETURN @x END;
        """;

    private const string Two = "strings of two collations, Latin1_General_CI_AI and Latin1_General_CS_AS";

    [Theory]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = w.k", $"w.a = w.k compares {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = w.n", $"w.a = w.n compares {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT w.a + w.k AS z FROM dbo.w AS w", $"w.a + w.k combines {Two}, which SQL Server refuses (error 457), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
    [InlineData("SELECT REPLACE(w.a, w.k, 'y') AS z FROM dbo.w AS w", $"REPLACE(w.a, w.k, '…') is given {Two}, which SQL Server refuses (error 468), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.")]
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

    /// <summary>The server refuses the conflict where the strings meet, whatever becomes of the value.</summary>
    [Theory]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN w.a ELSE w.nx END AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT w.nx AS z FROM dbo.w AS w UNION ALL SELECT w.n FROM dbo.w AS w", "4189")]
    [InlineData("SELECT COALESCE(w.x, w.a, w.nx) AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT CHOOSE(w.id, w.x, w.un) AS z FROM dbo.w AS w", "457")]
    [InlineData("SELECT q.c AS z FROM dbo.w AS w CROSS APPLY (VALUES (w.x), (w.un)) AS q (c)", "457")]
    [InlineData("SELECT IIF(w.id = 1, w.un + w.n, w.nx) AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT w.id AS z FROM dbo.w AS w WHERE IIF(w.id = 1, w.a, w.nx) IS NULL", "4189")]
    [InlineData("SELECT DATALENGTH(IIF(w.id = 1, w.un, w.x)) AS z FROM dbo.w AS w", "457")]
    [InlineData("SELECT q.id AS z FROM (SELECT w.id, IIF(w.id = 1, w.a, w.nx) AS c FROM dbo.w AS w) AS q", "4189")]
    [InlineData("SELECT IIF(w.id = 1, w.d, w.nx) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT IIF(w.id = 1, w.k, w.x) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT IIF(w.id = 1, w.a COLLATE Latin1_General_CS_AS, w.nx) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT ISNULL(w.a, w.nx) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT IIF(w.id = 1, w.a, w.nx) AS z FROM dbo.w AS w CROSS JOIN dbo.missing AS m", null)]
    public void Strings_of_two_collations_combined_with_a_text_refuse_the_module_where_they_meet(string body, string? error)
    {
        var refusals = Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated).Outcome).Select(d => d.Message).ToList();

        if (error is null)
            Assert.Empty(refusals);
        else
            Assert.Contains($"(error {error}), so the procedure cannot be created", Assert.Single(refusals), StringComparison.Ordinal);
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
    [InlineData("w.a = ANY (SELECT v.kx FROM (SELECT k + 'x' AS kx FROM dbo.w) AS v)", "468")]
    [InlineData("w.a = ANY (SELECT v.l FROM dbo.wl AS v)", "468")]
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
    // The server refuses each procedure here (468, 468, 456), but only once the view or function is there, and neither is of a form it surely takes
    // (decision 0260).
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a = ANY (SELECT v.kx FROM dbo.wv AS v)")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.k = ANY (SELECT v.e FROM dbo.wv AS v)")]
    [InlineData("SELECT dbo.ws(CONCAT(w.a, w.k)) AS z FROM dbo.w AS w")]
    public void Strings_that_conflict_over_a_view_or_function_that_may_not_be_there_are_not_warned_of(string body)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
        Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader);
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
    [InlineData("w.u LIKE w.u0 ESCAPE N'x'")]
    public void A_string_that_gives_way_to_the_other_refuses_nothing(string condition)
    {
        var (outcome, _) = InKind("procedure", "", $"SELECT 1 AS z FROM dbo.w AS w WHERE {condition}", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("SELECT w.a AS z FROM dbo.w AS w UNION ALL SELECT w.k COLLATE Latin1_General_CI_AI FROM dbo.w AS w")]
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
    // What the statement returns, and nothing after it.
    [InlineData("SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "451")]
    [InlineData("SELECT w.a + w.n AS z FROM dbo.w AS w", "451")]
    [InlineData("SELECT w.a AS z FROM dbo.w AS w UNION ALL SELECT w.n FROM dbo.w AS w", "451")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY CONCAT(w.a, w.k)", "451")]
    [InlineData("SELECT COUNT(*) AS z FROM dbo.w AS w GROUP BY CONCAT(w.a, w.k)", "451")]
    [InlineData("SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w WHERE w.a = w.k", "468")]
    [InlineData("SELECT CONCAT(w.a, w.k) AS z, UPPER(w.a + w.n) AS y FROM dbo.w AS w", "4191")]
    // What compares it or reads its characters.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE CONCAT(w.a, w.k) IS NULL", "4191")]
    [InlineData("SELECT LEN(CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "4191")]
    [InlineData("SELECT MAX(CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "4191")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE EXISTS (SELECT w.a + w.n INTERSECT SELECT 'x')", "4191")]
    [InlineData("SELECT w.a + w.n AS z FROM dbo.w AS w UNION SELECT 'x'", "5335")]
    // What makes it varchar, or tells its rows apart.
    [InlineData("SELECT CAST(w.a + w.n AS varchar(9)) AS z FROM dbo.w AS w", "446")]
    [InlineData("SELECT CAST(w.a + w.n AS text) AS z FROM dbo.w AS w", "446")]
    [InlineData("SELECT CAST(w.a + w.n AS ntext) AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT TRY_CONVERT(ntext, CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE CAST(CONCAT(w.a, w.k) AS ntext) IS NULL", "4189")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN N'x' WHEN 2 THEN CONCAT(w.a, w.k) ELSE CAST('x' AS text) END AS z FROM dbo.w AS w", "457")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN N'x' WHEN 2 THEN CONCAT(w.a, w.k) ELSE CAST('x' AS ntext) END AS z FROM dbo.w AS w", "4189")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN CONCAT(w.a, w.k) WHEN 2 THEN N'x' ELSE CAST('x' AS text) END AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN 'x' WHEN 2 THEN CONCAT(w.a, w.k) ELSE 'y' COLLATE Latin1_General_BIN2 END AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT ISNULL(CONCAT(w.a, w.k), CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT DISTINCT CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "446")]
    [InlineData("SELECT COUNT(DISTINCT CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "446")]
    [InlineData("SELECT CHECKSUM(CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "446")]
    // What combines one that isn't national, by whether it comes first.
    [InlineData("SELECT CONCAT(w.a, w.k) + 'x' AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT 'x' + CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "457")]
    [InlineData("SELECT N'x' + CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "456")]
    [InlineData("DECLARE @v varchar(9); SELECT @v = CONCAT(w.a, w.k) FROM dbo.w AS w", "456")]
    [InlineData("SELECT ASCII(w.a + w.n) AS z FROM dbo.w AS w", "457")]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN NULL ELSE CONCAT(w.a, w.k) END AS z FROM dbo.w AS w", "457")]
    // The last value of a COALESCE isn't tested, and a COLLATE over one that isn't national is refused.
    [InlineData("SELECT COALESCE('x', w.a + w.n) AS z FROM dbo.w AS w", "451")]
    [InlineData("SELECT CONCAT(w.a, w.k) COLLATE Latin1_General_BIN2 AS z FROM dbo.w AS w", "446")]
    [InlineData("SELECT UPPER(CONCAT(CONCAT(w.a, w.k), 'x')) AS z FROM dbo.w AS w", "4191")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a + w.n IN ('x', 'x' COLLATE Latin1_General_BIN2)", "4191")]
    // LIKE and its ESCAPE combine their strings at once.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE 'x' LIKE w.k ESCAPE w.a", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE 'x' COLLATE Latin1_General_BIN2 ESCAPE 'y' COLLATE Latin1_General_CS_AS", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE 'x' ESCAPE CONCAT(w.a, w.k)", "4191")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE CONCAT(w.a, w.k) LIKE 'x' ESCAPE 'y' COLLATE Latin1_General_BIN2", "456")]
    // An int needs the string's collation, and a date doesn't.
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.id = CONCAT(w.a, w.k)", "456")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.id IN (CONCAT(w.a, w.k))", "456")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN w.a WHEN 2 THEN CONCAT(w.a, w.k) ELSE w.id END AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT CASE w.id WHEN 1 THEN w.a WHEN 2 THEN CONCAT(w.a, w.k) ELSE N'x' END AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE CAST(w.id AS smallint) = CONCAT(w.a, w.k)", "456")]
    [InlineData("SELECT ISNULL(w.id, CONCAT(w.a, w.k)) AS z FROM dbo.w AS w", "456")]
    [InlineData("SELECT ISNULL(CONCAT(w.a, w.k), w.on_day) AS z FROM dbo.w AS w", "457")]
    public void A_string_without_a_collation_refuses_the_module_for_what_reads_it(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_statement_returns_without_a_collation_is_said_to_be_refused_for_that_last()
    {
        var (outcome, _) = InKind("procedure", "", "SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Equal(
            $"dbo.p1: CONCAT(w.a, w.k) reads a string made of {Two}, which SQL Server refuses (error 451), so the procedure cannot be created; give one of them the other's collation with `COLLATE`.",
            Assert.Single(Refusals(outcome)).Message);
    }

    [Theory]
    [InlineData("SELECT DATALENGTH(CONCAT(w.a, w.k)) AS z, HASHBYTES('SHA2_256', w.a + w.n) AS y FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(CONCAT(w.a, w.k)) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CAST(CONCAT(w.a, w.k) AS int) AS z FROM dbo.w AS w")]
    [InlineData("SELECT (w.a + w.n) COLLATE Latin1_General_BIN2 AS z FROM dbo.w AS w")]
    [InlineData("SELECT CONCAT(w.a, w.k COLLATE Latin1_General_CI_AI) AS z FROM dbo.w AS w")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a + w.n = 'x' COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT 1 AS z FROM (SELECT CONCAT(w.a, w.k) AS c FROM dbo.w AS w) AS q")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE EXISTS (SELECT CONCAT(w.a, w.k))")]
    [InlineData("DECLARE @v nvarchar(9); SELECT @v = w.a + w.n FROM dbo.w AS w")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE EXISTS (SELECT w.a + w.n INTERSECT SELECT 'x' COLLATE Latin1_General_BIN2)")]
    [InlineData("SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w FOR XML RAW, TYPE")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE w.k ESCAPE 'x' COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a LIKE w.a + w.n ESCAPE 'x' COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.on_day = CONCAT(w.a, w.k)")]
    [InlineData("SELECT CASE WHEN w.id = 1 THEN w.on_day ELSE CONCAT(w.a, w.k) END AS z FROM dbo.w AS w")]
    [InlineData("SELECT ISNULL(w.on_day, CONCAT(w.a, w.k)) AS z FROM dbo.w AS w")]
    [InlineData("DECLARE @d date; SELECT @d = CONCAT(w.a, w.k) FROM dbo.w AS w")]
    [InlineData("SELECT DATALENGTH(JSON_MODIFY(w.u, '$.x', w.u0)) AS z, QUOTENAME(w.u, w.u0) AS y FROM dbo.w AS w")]
    [InlineData("SELECT JSON_QUERY(w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8, w.d COLLATE Latin1_General_100_CI_AI_SC) AS z FROM dbo.w AS w")]
    [InlineData("SELECT JSON_MODIFY(w.d COLLATE Latin1_General_100_CI_AI_SC_UTF8, '$.x', w.d COLLATE Latin1_General_100_CI_AI_SC) AS z FROM dbo.w AS w")]
    // Created, since the function may be made later.
    [InlineData("SELECT CONCAT(w.a, w.k) AS z, $PARTITION.missing(1) AS y FROM dbo.w AS w")]
    // Refused for another error, which haruspex doesn't name: 4191 and 457, and then 4108 for a window function.
    [InlineData("SELECT N'x' AS z UNION SELECT w.a + w.n FROM dbo.w AS w")]
    [InlineData("SELECT JSON_VALUE(w.a, w.a + w.n) AS z FROM dbo.w AS w")]
    [InlineData("SELECT (SELECT TOP (1) q.c FROM (VALUES (MAX(w.a) OVER ()), (w.n)) AS q (c)) AS z FROM dbo.w AS w")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE LAG(w.a + w.n, 1) OVER (ORDER BY w.id) = 'x'")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w JOIN dbo.w AS v ON w.a = v.k AND ROW_NUMBER() OVER (ORDER BY w.id) = 1")]
    [InlineData("DELETE w FROM dbo.w AS w WHERE w.a = w.k AND ROW_NUMBER() OVER (ORDER BY w.id) = 1")]
    [InlineData("UPDATE w SET id = ROW_NUMBER() OVER (ORDER BY NULLIF(w.a, w.k)) FROM dbo.w AS w")]
    [InlineData("UPDATE w SET id = 1 FROM dbo.w AS w WHERE ROW_NUMBER() OVER (ORDER BY w.id) = 1 AND w.a = w.k")]
    [InlineData("MERGE dbo.w AS w USING dbo.w AS s ON w.id = s.id WHEN MATCHED AND ROW_NUMBER() OVER (ORDER BY s.id) = 1 AND w.a = s.k THEN DELETE")]
    [InlineData("INSERT INTO dbo.w (id, a) VALUES (ROW_NUMBER() OVER (ORDER BY (SELECT 1)), NULLIF('x' COLLATE Latin1_General_CI_AI, 'y' COLLATE Latin1_General_CS_AS))")]
    // Refused for the conversion (402, 257).
    [InlineData("SELECT NEWID() + CONCAT(w.a, w.k) AS z FROM dbo.w AS w")]
    [InlineData("SELECT ISNULL(CONCAT(w.a, w.k), CAST(w.id AS sql_variant)) AS z FROM dbo.w AS w")]
    [InlineData("SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w WHERE ROW_NUMBER() OVER (ORDER BY w.id) = 1")]
    public void Nothing_is_refused_for_a_string_without_a_collation_that_isn_t_read_as_one(string body)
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
    public void A_deep_coalesce_is_read_once_at_each_level()
    {
        var deep = string.Concat(Enumerable.Repeat("COALESCE(", 60)) + "w.a + w.n" + string.Concat(Enumerable.Repeat(", 'x')", 60));
        var (outcome, _) = InKind("procedure", "", $"SELECT {deep} AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains("(error 4191)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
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
    // The first query's string stays a column where the other's COLLATE names its own collation, and is else converted to it. A UNION combines the two.
    [InlineData("SELECT w.a AS z FROM dbo.w AS w EXCEPT SELECT w.d COLLATE Latin1_General_CI_AI FROM dbo.w AS w UNION SELECT w.d FROM dbo.w AS w", "468")]
    [InlineData("SELECT w.k AS z FROM dbo.w AS w EXCEPT SELECT CAST(w.a AS varchar(90)) COLLATE Latin1_General_CS_AS FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w", "468")]
    [InlineData("SELECT 'x' AS z EXCEPT SELECT w.k FROM dbo.w AS w UNION SELECT w.a FROM dbo.w AS w", "468")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a IN (SELECT 'x' UNION SELECT v.d FROM dbo.w AS v)", "468")]
    [InlineData("SELECT $PARTITION.missing(1) AS y FROM dbo.w AS w; SELECT CONCAT(w.a, w.k) AS z FROM dbo.w AS w", "451")]
    // Vectors of two lengths come first here (42204), which goes unsaid.
    [InlineData("SELECT CAST(NULL AS vector(2)) AS z, w.id AS y FROM dbo.w AS w UNION ALL SELECT CAST(NULL AS vector(3)), w.on_day FROM dbo.w AS w", "206, or another for the same values")]
    // An operation inside another is refused first, which one with a type that isn't known may be.
    [InlineData("SELECT w.x AS z, w.id AS y FROM dbo.w AS w UNION (SELECT w.x, CHOOSE(1, w.id) FROM dbo.w AS w UNION ALL SELECT w.x, w.id FROM dbo.w AS w)", "5335, or another for the same values")]
    [InlineData("SELECT w.x AS z, w.id AS y FROM dbo.w AS w UNION (SELECT w.x, w.id FROM dbo.w AS w UNION ALL SELECT w.x, w.id FROM dbo.w AS w)", "5335")]
    // A type that can't be compared is seen inside an operation whose own type isn't known. What comes after it isn't the first error.
    [InlineData("DECLARE @d date; SELECT CHOOSE(1, w.n) AS z FROM dbo.w AS w INTERSECT (SELECT CAST(NULL AS xml) UNION ALL SELECT CHOOSE(1, w.n) FROM dbo.w AS w); SELECT @d + @d AS y", "5335, or another for the same values")]
    // The first of two operations inside another is refused before the second one.
    [InlineData("(SELECT CHOOSE(1, w.id) AS z FROM dbo.w AS w UNION ALL SELECT CAST(NULL AS geography)) EXCEPT (SELECT CAST(NULL AS geography) EXCEPT SELECT CAST(NULL AS geography))", "403")]
    [InlineData("(SELECT CAST(NULL AS geography) AS z UNION ALL SELECT CAST(NULL AS geography)) EXCEPT (SELECT CAST(NULL AS geography) EXCEPT SELECT CAST(NULL AS geography))", "403")]
    // Two strings beside another type leave a doubt only where their collations may conflict.
    [InlineData("SELECT w.k AS z FROM dbo.w AS w INTERSECT SELECT w.x FROM dbo.w AS w INTERSECT SELECT CAST(NULL AS uniqueidentifier)", "206")]
    [InlineData("SELECT w.x AS z FROM dbo.w AS w UNION ALL SELECT w.k FROM dbo.w AS w UNION ALL SELECT w.on_day FROM dbo.w AS w", "206")]
    [InlineData("SELECT w.x AS z FROM dbo.w AS w UNION ALL SELECT w.a FROM dbo.w AS w UNION ALL SELECT w.on_day FROM dbo.w AS w", "206, or another for the same values")]
    // The server gives 8120 here, since it converts what variables are set to once the select list is gone through.
    [InlineData("DECLARE @i int, @j int, @n int; SELECT @i = w.on_day, @j = w.id, @n = MAX(w.id) FROM dbo.w AS w", "206")]
    // What goes unsaid leaves what follows it in doubt, and what stands before it certain: 209, 4104 and 116. What isn't read as a column has no error.
    [InlineData("SELECT id AS z, ABS(w.on_day) AS y FROM dbo.w AS w JOIN dbo.w AS v ON v.id = w.id", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y, id AS z FROM dbo.w AS w JOIN dbo.w AS v ON v.id = w.id", "206")]
    [InlineData("SELECT q.id AS z, ABS(w.on_day) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w JOIN dbo.w AS v ON u.id = 1 JOIN dbo.w AS u ON u.id = v.id", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w JOIN dbo.w AS v JOIN dbo.w AS u ON u.id = v.id ON v.id = w.id", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w CROSS APPLY (SELECT u.id AS k) AS f CROSS JOIN dbo.w AS u", "206")]
    [InlineData("SELECT (SELECT 1, 2) AS z, ABS(w.on_day) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w WHERE EXISTS (SELECT 1, 2)", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w JOIN dbo.w AS v ON EXISTS (SELECT 1 FROM dbo.w AS p JOIN dbo.w AS r ON u.id = 1) JOIN dbo.w AS u ON u.id = v.id", "206")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY ABS(w.on_day), q.id) AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY q.id, ABS(w.on_day)) AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY (SELECT ABS(w.on_day)), q.id) AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY (SELECT q.id WHERE ABS(w.on_day) = 1)) AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w JOIN (SELECT 1 AS one) AS o ON id IS NULL JOIN dbo.w AS v ON v.id = w.id", "206")]
    [InlineData("SELECT ABS(w.on_day) AS y FROM dbo.w AS w JOIN (SELECT 1 AS one) AS o ON EXISTS (SELECT id) JOIN dbo.w AS v ON v.id = w.id", "206")]
    [InlineData("SELECT w.id AS y FROM dbo.w AS w JOIN dbo.w AS v ON SUM(w.id) = 1 AND ABS(w.on_day) = 1", "206")]
    [InlineData("DECLARE @u TABLE (dd date, n AS ABS(dd)); DECLARE @t TABLE (a int, c AS q.x)", "206")]
    [InlineData("DECLARE @t TABLE (c AS q.x, dd date, n AS ABS(dd))", "206")]
    [InlineData("DECLARE @t TABLE (dd date, n AS ABS(dd), c AS q.x)", "206")]
    [InlineData("DECLARE @t TABLE (dd date, n int CHECK (ABS(dd) = 1), c AS q.x)", "206")]
    [InlineData("DECLARE @t TABLE (e int CHECK (q.x = 1), dd date, n AS ABS(dd))", "206")]
    [InlineData("DECLARE @t TABLE (a int, c AS q.x); SELECT ABS(w.on_day) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT DATEADD(day, 1, w.on_day) AS z, ABS(w.on_day) AS y FROM dbo.w AS w", "206")]
    [InlineData("UPDATE w SET id = 1, k = ABS(w.on_day) FROM dbo.w AS w JOIN dbo.w AS v ON v.id = w.id", "206")]
    public void The_error_named_is_the_one_the_server_gives_first(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cte_that_reads_itself_has_the_collation_of_its_first_query()
    {
        var (outcome, _) = InKind("procedure", "WITH c (a) AS (SELECT w.a FROM dbo.w AS w UNION ALL SELECT c.a FROM c)", "SELECT 1 AS z FROM c JOIN dbo.w AS v ON c.a = v.k", "Latin1_General_100_CI_AS", 170, Collated);

        Assert.Contains("(error 468)", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CHECK (a = 'x')", "dbo.p", 468)]
    // The table isn't created, so the procedure is, and fails when it runs.
    [InlineData("CHECK (a = k)", "dbo.w2", 468)]
    [InlineData("c AS a + k", "dbo.w2", 457)]
    public void Only_the_table_is_refused_where_its_own_collations_conflict(string part, string refused, int error)
    {
        var table = $"CREATE TABLE dbo.w2 (a varchar(9) COLLATE Latin1_General_CI_AI NOT NULL, k varchar(9) COLLATE Latin1_General_CS_AS NOT NULL, {part});";
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS z FROM dbo.w2 AS w WHERE w.a = w.k", "Latin1_General_100_CI_AS", 170, table);

        var warning = Assert.Single(Refusals(outcome)).Message;
        Assert.StartsWith(refused, warning, StringComparison.Ordinal);
        Assert.Contains($"(error {error})", warning, StringComparison.Ordinal);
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

    /// <summary>An int beside two strings makes an int of them, so no collations meet; a NULL beside them leaves them to.</summary>
    [Theory]
    [InlineData("v.n", "dbo.wn AS v", false)]
    [InlineData("v.n", "dbo.wi() AS v", false)]
    [InlineData("(SELECT v.n)", "(SELECT NULL AS n) AS v", false)]
    [InlineData("(SELECT v.n)", "c AS v", false)]
    [InlineData("ISNULL(v.n, 5)", "(SELECT NULL AS n) AS v", false)]
    [InlineData("ISNULL(v.n, 5)", "(VALUES (NULL)) AS v (n)", false)]
    [InlineData("v.n + 1", "(SELECT NULL AS n) AS v", false)]
    [InlineData("v.n + v.n", "(SELECT NULL AS n) AS v", true)]
    [InlineData("v.n", "(SELECT NULL AS n) AS v", true)]
    [InlineData("ISNULL(v.n, w.a)", "(SELECT NULL AS n) AS v", true)]
    [InlineData("ISNULL(v.n, w.a)", "dbo.wn AS v", false)]
    public void A_column_that_is_only_null_is_a_string_beside_two_only_until_something_makes_it_an_int(string value, string source, bool refused)
    {
        const string Nulls = Collated + "\nGO\nCREATE VIEW dbo.wn AS SELECT NULL AS n;\nGO\nCREATE FUNCTION dbo.wi () RETURNS TABLE AS RETURN (SELECT NULL AS n);";
        foreach (var place in new[] { "CASE w.id WHEN 1 THEN {0} WHEN 2 THEN w.a ELSE w.k END", "GREATEST({0}, w.a, w.k)" })
        {
            var body = (source == "c AS v" ? "WITH c AS (SELECT NULL AS n) " : "") + $"SELECT {place.Replace("{0}", value, StringComparison.Ordinal)} AS z FROM dbo.w AS w CROSS JOIN {source}";

            Assert.Equal(refused ? 1 : 0, Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Nulls).Outcome).Count);
        }
    }

    /// <summary>The server refuses each, but what the string without a collation is read from has no type known here, so nothing is said of it.</summary>
    [Theory]
    [InlineData("SELECT * FROM (SELECT CONCAT(w.a, w.k) AS c FROM dbo.w AS w) AS q")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE JSON_VALUE(w.n, w.a) = 'x'")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w WHERE w.a + STRING_ESCAPE(w.k, 'json') = 'x'")]
    public void A_string_without_a_collation_whose_type_is_not_known_is_not_said_to_refuse_its_module(string body) =>
        Assert.Empty(Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Collated).Outcome));

    /// <summary>One value that may be of any type leaves all it meets unknown, since beside a number two strings are no longer strings. A literal in its place has them conflict.</summary>
    [Theory]
    [InlineData("'x'", true)]
    [InlineData("v.i", false)]
    [InlineData("v.al", false)]
    [InlineData("v.u", false)]
    [InlineData("v.vb", false)]
    [InlineData("v.bt", false)]
    [InlineData("v.x", false)]
    [InlineData("v.sv", false)]
    [InlineData("v.h", false)]
    [InlineData("p.other", false)]
    [InlineData("dbo.missing(1)", false)]
    [InlineData("JSON_ARRAY(1 RETURNING json)", false)]
    [InlineData("JSON_ARRAY(v.js)", false)]
    [InlineData("JSON_OBJECT('a': 1 RETURNING json)", false)]
    [InlineData("JSON_VALUE(w.a, '$.a' RETURNING int)", false)]
    public void Two_collations_beside_what_is_no_string_or_has_no_known_type_are_not_said_to_conflict(string value, bool conflict)
    {
        const string Others = Collated + """

            GO
            CREATE TYPE dbo.alias FROM int;
            GO
            CREATE TABLE dbo.o (i int, al dbo.alias, u uniqueidentifier, vb varbinary(9), bt bit, x xml, sv sql_variant, h hierarchyid, js json);
            GO
            CREATE TABLE dbo.p (other dbo.elsewhere);
            """;
        foreach (var place in new[] { "CASE w.id WHEN 1 THEN {0} WHEN 2 THEN w.a ELSE w.k END", "COALESCE({0}, w.a, w.k)", "CHOOSE(w.id, {0}, w.a, w.k)", "GREATEST({0}, w.a, w.k)" })
        {
            var body = $"SELECT {place.Replace("{0}", value, StringComparison.Ordinal)} AS z FROM dbo.w AS w CROSS JOIN {(value == "p.other" ? "dbo.p AS p" : "dbo.o AS v")}";

            Assert.Equal(conflict, Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Others).Outcome).Any(r => r.Message.Contains("collation", StringComparison.Ordinal)));
        }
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
