using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// When SQL Server refuses a query file, sent as its generated function sends it: through <c>sys.sp_executesql</c>, after the two options, its parameters declared.
/// </summary>
public class QueryFileRefusalObservationTests(SqlServerFixture server)
{
    /// <summary>What a file sets: the server refuses it for the column, unless it only parses the file, or reads a name in it otherwise.</summary>
    private static readonly (string File, string Outcome)[] Settings =
    [
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY ON;", ""),
        ("SET PARSEONLY ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; IF 1 = 0 SET NOCOUNT, PARSEONLY ON;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY OFF;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY ON; SET PARSEONLY OFF;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET PARSEONLY OFF; SET PARSEONLY ON;", ""),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; USE tempdb;", "refused 207"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.missing = 1; SET NOEXEC ON;", "refused 207"),
        ("SET NOEXEC ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SET FMTONLY ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 207"),
        ("SET SHOWPLAN_ALL ON; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "refused 1067"),
        ("SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\"; SET QUOTED_IDENTIFIER OFF;", "refused 207"),
        ("SET QUOTED_IDENTIFIER OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("IF 1 = 0 SET QUOTED_IDENTIFIER OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("SET ANSI_DEFAULTS OFF; SELECT i.id FROM dbo.item AS i WHERE i.n = \"missing\";", "ran"),
        ("USE tempdb; SELECT i.id FROM dbo.item AS i WHERE i.missing = 1;", "ran 208"),
    ];

    [Fact]
    public async Task What_a_file_sets_decides_whether_it_is_compiled_as_it_is_read()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, n nvarchar(20) NULL);", token);
        var outcomes = new List<(string, string)>();
        foreach (var (file, _) in Settings)
            outcomes.Add((file, await RefusedModules.SentAsAFile(scratch, file, token)));

        Assert.Equal(Settings, outcomes);
    }

    private const string Schema = """
        CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, d date NULL, qty int NOT NULL, x xml NULL, n nvarchar(20) NULL);
        GO
        CREATE TYPE dbo.short FROM nvarchar(5);
        GO
        CREATE TYPE dbo.ids AS TABLE (id int NOT NULL);
        GO
        CREATE VIEW dbo.v AS SELECT id, d FROM dbo.item;
        GO
        CREATE FUNCTION dbo.f (@a int) RETURNS int AS BEGIN RETURN @a; END;
        """;

    /// <summary>Each file, with its parameter or null, what comes of sending it, and the error haruspex warns of or null.</summary>
    private static readonly (string? Parameter, string File, string Outcome, string? Said)[] Files =
    [
        (null, "SELECT 1 AS a FROM dbo.nowhere; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "SELECT CAST(1 AS date) AS y; SELECT 1 AS a FROM dbo.nowhere", "refused 529", null),
        (null, "SELECT CAST(1 AS date) AS y FROM dbo.nowhere", "ran 208", null),
        (null, "SELECT n.a, i.d % 2 AS y FROM dbo.item AS i JOIN dbo.nowhere AS n ON n.a = i.id", "ran 208", null),
        (null, "SELECT 1 AS a FROM dbo.nowhere", "ran 208", null),
        (null, "SELECT i.nope FROM dbo.item AS i", "refused 207", null),
        (null, "SELECT 5 AS a; RETURN; SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "BEGIN TRY SELECT CAST(1 AS date) AS y; END TRY BEGIN CATCH SELECT 2 AS c; END CATCH", "refused 529", "529"),
        (null, "IF 1 = 0 SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", "402"),
        (null, "WITH c AS (SELECT 1 AS a), c AS (SELECT 2 AS a) SELECT a FROM c", "refused 239", "239"),
        (null, "WITH c AS (SELECT 1 AS a), c AS (SELECT 2 AS a) SELECT c.a FROM c JOIN dbo.nowhere AS n ON n.a = c.a", "refused 239", null),
        (null, "SELECT 1 AS a, 2 AS a", "ran", null),
        (null, "SELECT 1", "ran", null),
        (null, "SELECT 1 FOR JSON PATH", "refused 13605", "13605"),
        (null, "SELECT 1 AS a FOR JSON AUTO", "refused 13600", "13600"),
        (null, "SELECT (SELECT 1 FOR JSON PATH) AS j", "refused 13605", "13605"),

        // A NULL tag of the file's own document is refused as a row comes, and what else is wrong with it before any does.
        (null, "SELECT NULL AS Tag, NULL AS Parent, 1 AS [a!1!b] FROM dbo.item AS i WHERE i.id < 0 FOR XML EXPLICIT", "ran", null),
        (null, "SELECT NULL AS Tag, NULL AS Parent, 1 AS [a!1!b] FOR XML EXPLICIT", "ran 6803", null),
        (null, "SELECT NULL AS Tag, NULL AS Parent, 1 AS [a!1!b] FROM dbo.item AS i WHERE i.id < 0 FOR XML EXPLICIT, TYPE", "refused 6803", "6803"),
        (null, "SELECT NULL AS Tag, NULL AS b, 1 AS [a!1!b] FOR XML EXPLICIT", "refused 6820", "6820"),
        (null, "SELECT NULL AS Tag, CAST(1 AS smallint) AS Parent, 1 AS [a!1!b] FOR XML EXPLICIT", "refused 6804", "6804"),
        (null, "SELECT NULL AS Tag, NULL AS Parent, 1 AS b FOR XML EXPLICIT", "refused 6802", "6802"),
        (null, "SELECT 'a' AS Tag, NULL AS Parent, 1 AS [a!1!b] FOR XML EXPLICIT", "refused 6803", "6803"),
        (null, "SELECT 1 AS [1a] FOR XML PATH", "refused 6850", "6850"),
        (null, "SELECT -'a' AS z", "refused 403", "403"),
        (null, "SELECT 5 AS z FROM dbo.item FOR BROWSE", "ran", null),
        (null, "PRINT (SELECT 1)", "refused 1046", "1046"),
        (null, "SET PARSEONLY ON; SELECT CAST(1 AS date) AS y", "", null),
        (null, "SET NOEXEC ON; SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "SET FMTONLY ON; SELECT CAST(1 AS date) AS y; SET FMTONLY OFF", "refused 529", "529"),
        (null, "SELECT i.d % 2 AS y FROM item AS i", "refused 402", "402"),
        (null, "CREATE TABLE #t (i int); SELECT CAST(t.i AS date) AS y FROM #t AS t", "ran 529", null),
        (null, "CREATE TABLE #t (i int); SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "DECLARE @t TABLE (i int); SELECT CAST(t.i AS date) AS y FROM @t AS t", "refused 529", "529"),
        (null, "DECLARE @t TABLE (i int, i int); SELECT 5 AS z", "refused 2705", "2705"),
        (null, "CREATE TABLE dbo.made (i int, i int); SELECT 5 AS z", "refused 2705", null),
        (null, "ALTER TABLE dbo.item ALTER COLUMN qty float; SELECT i.qty % 2 AS y FROM dbo.item AS i", "ran 402", null),
        (null, "ALTER TABLE dbo.item ALTER COLUMN d datetime; SELECT i.d + 1 AS y FROM dbo.item AS i", "refused 206", null),
        (null, "DROP TABLE dbo.item; CREATE TABLE dbo.item (d int); SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", null),
        (null, "ALTER TABLE dbo.item ADD w date NULL; SELECT i.w % 2 AS y FROM dbo.item AS i", "refused 207", null),
        (null, "EXEC (N'SELECT CAST(1 AS date) AS y')", "ran 529", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT \"a\" AS z", "ran", null),
        (null, "SET DATEFORMAT dmy; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "SELECT id FROM dbo.item ORDER BY 'a'", "refused 408", "408"),
        (null, "SELECT TOP (2.5) id FROM dbo.item", "refused 1060", "1060"),
        (null, "SELECT id, COUNT(*) AS c FROM dbo.item", "refused 8120", "8120"),
        (null, "SELECT JSON_VALUE('', '$.a') AS z", "refused 13609", "13609"),
        (null, "SELECT JSON_VALUE('x', '$.a') AS z FROM dbo.item", "refused 13609", "13609"),
        (null, "SELECT LEFT('abc', -1) AS z", "refused 536", "536"),
        (null, "SELECT LEFT(n, -1) AS z FROM dbo.item", "refused 536", "536"),
        (null, "SELECT SUBSTRING(n, 1, -1) AS z FROM dbo.item WHERE id = 3", "refused 536", "536"),
        (null, "SELECT NTILE(0) OVER (ORDER BY id) AS z FROM dbo.item", "refused 4116", "4116"),
        (null, "SELECT ROW_NUMBER() OVER (ORDER BY 1) AS z FROM dbo.item", "refused 5308", "5308"),
        (null, "SELECT id + 1 AS z, COUNT(*) AS c FROM dbo.item GROUP BY id + 2", "refused 8120", null),
        (null, "SELECT id + 1 AS z, COUNT(*) AS c FROM dbo.item GROUP BY id + 1", "ran", null),
        (null, "SELECT id FROM dbo.item GROUP BY 1", "refused 164", "164"),
        (null, "SELECT DISTINCT id FROM dbo.item ORDER BY qty", "refused 145", "145"),
        (null, "SELECT x FROM dbo.item GROUP BY x", "refused 305", "305"),
        (null, "SELECT COALESCE(NULL, NULL) AS z", "refused 4127", "4127"),
        (null, "SELECT id INTO #q FROM dbo.item; SELECT q.nope FROM #q AS q", "ran 207", null),
        (null, "SELECT id, 1 INTO #q FROM dbo.item", "refused 1038", null),
        (null, "SELECT STRING_AGG(n, 1) AS z FROM dbo.item", "refused 8116", "8116"),
        (null, "INSERT dbo.item (id, id) VALUES (1, 2)", "refused 264", "264"),
        (null, "UPDATE dbo.item SET d = 1.5", "refused 206", "206"),
        (null, "DECLARE @n int = GETDATE(); SELECT 5 AS z", "refused 257", "257"),
        (null, "SELECT id FROM dbo.item UNION SELECT id, qty FROM dbo.item", "refused 205", "205"),
        (null, "MERGE dbo.item AS w USING dbo.item AS s ON s.id = w.id WHEN MATCHED THEN DELETE WHEN MATCHED THEN DELETE;", "refused 10714", "10714"),
        (null, "WITH c AS (SELECT 1 AS a) SELECT 5 AS z", "refused 422", "422"),
        (null, "SELECT dbo.f(GETDATE()) AS z", "refused 257", null),
        (null, "SELECT dbo.f(1, 2) AS z", "refused 8144", null),
        (null, "EXEC dbo.nowhere; SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "DECLARE @t dbo.nowhere; SELECT 5 AS z", "refused 2715", null),
        (null, "SELECT CAST(1 AS dbo.nowhere) AS z", "refused 243", null),
        (null, "SELECT [LEN]('a') AS z", "refused 102", "102"),
        (null, "SELECT 1 AS z WHERE UPDATE(id)", "refused 140", null),
        (null, "DECLARE c CURSOR FOR SELECT id FROM dbo.item FOR BROWSE", "refused 16907", "16907"),
        (null, "SELECT a FROM (SELECT 1) AS q", "refused 8155", null),
        (null, "SELECT q.a FROM (SELECT 1 AS a, 2 AS a) AS q", "refused 8156", "8156"),
        (null, "SELECT q.a FROM (VALUES (1), (2, 3)) AS q (a)", "refused 10709", "10709"),
        ("@p date", "SELECT @p + 1 AS z", "refused 206", "206"),
        ("@p date", "SELECT @p % 2 AS z", "refused 402", "402"),
        ("@p datetime", "SELECT @p + 1 AS z", "ran", null),
        ("@p nvarchar(10)", "SELECT @p + 1 AS z", "ran", null),
        ("@p float", "SELECT @p % 2 AS z", "refused 402", "402"),
        ("@p xml", "SELECT 1 AS z WHERE @p = @p", "refused 305", "305"),
        ("@p json", "SELECT 1 AS z WHERE @p = '1'", "refused 402", "402"),
        ("@p text", "SELECT 1 AS z WHERE @p = '1'", "refused 402", "402"),
        ("@p sql_variant", "SELECT id FROM dbo.item WHERE id = @p", "ran", null),
        ("@p decimal(5,2)", "SELECT TOP (@p) id FROM dbo.item", "refused 1060", "1060"),
        ("@p nvarchar(max)", "SELECT STRING_AGG(n, @p) AS z FROM dbo.item", "refused 8734", "8734"),
        ("@p int", "SELECT LEFT(n, @p) AS z FROM dbo.item ORDER BY @p", "refused 1008", "1008"),
        ("@p date", "INSERT dbo.item (id, qty) VALUES (1, @p)", "refused 206", "206"),
        ("@p date", "SET @p = 1; SELECT 5 AS z", "refused 206", "206"),
        ("@p uniqueidentifier", "SELECT id FROM dbo.item WHERE id = @p", "refused 206", "206"),
        ("@p dbo.short", "SELECT @p % 2 AS z", "ran", null),
        ("@p short", "SELECT @p % 2 AS z", "ran", null),
        ("@p dbo.nowhere", "SELECT CAST(1 AS date) AS z", "refused 2715", null),
        ("@p nvarchar(9000)", "SELECT CAST(1 AS date) AS z", "refused 131", null),
        ("@p nvarchar(9000)", "SELECT 5 AS z", "refused 131", null),
        ("@p dbo.ids", "SELECT id FROM @p", "refused 352", null),
        ("@p dbo.ids READONLY", "SELECT CAST(id AS date) AS z FROM @p", "refused 206", null),
        ("@p cursor", "SELECT 5 AS z", "refused 206", null),
        ("@p timestamp", "SELECT @p % 2 AS z", "refused 257", null),
        ("@p table", "SELECT 5 AS z", "refused 156", null),
        ("@p int", "DECLARE @p int; SELECT CAST(1 AS date) AS z", "refused 134", null),
        ("@p int", "SELECT CAST(1 AS date) AS z, @q AS q", "refused 137", null),
        (null, "SET PARSEONLY ON; SELECT i.nope FROM dbo.item AS i", "", null),
        (null, "SELECT i.d % 2 AS y FROM dbo.item AS i; SET PARSEONLY ON", "", null),
        (null, "IF 1 = 0 SET PARSEONLY ON; SELECT i.d % 2 AS y FROM dbo.item AS i", "", null),
        (null, "SET PARSEONLY OFF; SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", "402"),
        (null, "SET PARSEONLY ON; SELECT -'a' AS z", "refused 403", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT \"nope\" AS z FROM dbo.item", "ran", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT LEFT(\"abc\", 1) AS z, id FROM dbo.item ORDER BY id", "ran", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT \"a\" AS z FROM dbo.item AS i ORDER BY \"id\"", "refused 408", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT \"d\" % 2 AS z FROM dbo.item", "ran 245", null),
        (null, "SET QUOTED_IDENTIFIER OFF; SELECT i.d % 2 AS z FROM dbo.item AS i", "refused 402", "402"),
        (null, "SELECT \"d\" % 2 AS z FROM dbo.item; SET QUOTED_IDENTIFIER OFF", "refused 402", null),
        (null, "SET ANSI_DEFAULTS OFF; SELECT \"nope\" AS z FROM dbo.item", "ran", null),
        (null, "SET ANSI_NULLS OFF; SELECT i.d % 2 AS z FROM dbo.item AS i", "refused 402", "402"),
        (null, "SELECT 1 AS a FOR XML AUTO; SELECT 5 AS z FROM (SELECT 1) AS q", "refused 6800", "6800"),
        (null, "SELECT 5 AS z FROM (SELECT 1) AS q; SELECT 1 AS a FOR XML AUTO", "refused 8155", "8155"),
        (null, "SELECT 1 FOR JSON PATH; SELECT CAST(1 AS date) AS y", "refused 13605", "13605"),
        (null, "SELECT CAST(1 AS date) AS y; SELECT 1 FOR JSON PATH", "refused 529", "529"),
        (null, "SELECT 5 AS a; SELECT 1 FOR JSON PATH", "refused 13605", "13605"),
        (null, "SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", "refused 13601", "13601"),
        (null, "SELECT 1 FROM dbo.nowhere FOR JSON PATH", "ran 208", null),
        (null, "WITH q AS (SELECT DISTINCT qty FROM dbo.item) UPDATE q SET qty = 1; SELECT CAST(1 AS date) AS y", "refused 4403", null),
        (null, "SELECT CAST(1 AS date) AS y; WITH q AS (SELECT DISTINCT qty FROM dbo.item) UPDATE q SET qty = 1", "refused 529", "529"),
        (null, "SELECT 5 AS a; WITH q AS (SELECT DISTINCT qty FROM dbo.item) UPDATE q SET qty = 1", "refused 4403", null),
        (null, "CREATE TABLE #t (a int, a int); SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 2705", null),
        (null, "EXECUTE AS USER = 'guest'; SELECT i.d % 2 AS y FROM dbo.item AS i; REVERT", "refused 402", null),
        (null, "DROP TABLE dbo.item; SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", null),
        (null, "DROP TABLE IF EXISTS dbo.item; CREATE TABLE dbo.item (d int); SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", null),
        (null, "EXEC sp_rename 'dbo.item', 'other'; SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", "402"),
        (null, "SELECT i.d % 2 AS y INTO dbo.made FROM dbo.item AS i", "refused 402", null),
        (null, "SELECT id INTO dbo.made FROM dbo.item; SELECT m.id % GETDATE() AS y FROM dbo.made AS m", "ran 402", null),
        (null, "DECLARE @s nvarchar(20) = N'x'; EXEC sp_executesql @s; SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", "402"),
        (null, "SELECT v.d % 2 AS y FROM dbo.v AS v", "refused 402", "402"),
        (null, "SELECT i.d % 2 AS y FROM dbo.item AS i OPTION (RECOMPILE)", "refused 402", "402"),
        (null, "SELECT i.d % 2 AS y FROM dbo.item AS i WHERE i.nope = 1", "refused 207", null),
        (null, "SELECT i.nope AS y FROM dbo.item AS i WHERE i.d % 2 = 1", "refused 402", null),
        (null, "BEGIN TRANSACTION; SELECT i.d % 2 AS y FROM dbo.item AS i; ROLLBACK", "refused 402", "402"),
        (null, "WHILE 1 = 0 SELECT i.d % 2 AS y FROM dbo.item AS i", "refused 402", "402"),
        (null, "GOTO done; SELECT i.d % 2 AS y FROM dbo.item AS i; done: SELECT 5 AS z", "refused 402", null),
        (null, "SELECT REGEXP_REPLACE('a', 'a', 'b') AS z", "ran", null),
        ("@p dbo.nowhere", "SELECT @p AS p, CAST(1 AS date) AS z", "refused 2715", null),
        ("@p dbo.short", "SELECT @p AS p, CAST(1 AS date) AS z", "refused 529", "529"),
        ("@p nvarchar(9000)", "SELECT @p AS p, CAST(1 AS date) AS z", "refused 131", null),
        ("@p dbo.short", "SELECT @p + 1 AS p, id FROM dbo.item ORDER BY @p", "refused 1008", "1008"),
        ("@p date", "SELECT i.id FROM dbo.item AS i WHERE i.d + @p = 1", "refused 8117", "8117"),
        ("@p xml", "SELECT DISTINCT @p AS p FROM dbo.item", "refused 421", "421"),
        (null, "USE tempdb; SELECT i.d % 2 AS y FROM dbo.item AS i", "ran 208", null),
        (null, "USE tempdb; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "USE tempdb; SELECT i.nope FROM dbo.item AS i", "ran 208", null),
        (null, "SELECT 1 AS a UNION SELECT 2 FOR JSON AUTO", "refused 13600", null),
        (null, "SELECT 1 AS a UNION SELECT 2 FOR JSON AUTO; SELECT CAST(1 AS date) AS y", "refused 13600", null),
        (null, "SELECT 1 UNION SELECT 2 FOR JSON PATH", "refused 13605", "13605"),
        (null, "SELECT 1 AS [a.] FOR JSON PATH", "refused 13603", "13603"),
        (null, "SELECT i.id AS [a.b], i.qty AS a FROM dbo.item AS i FOR JSON PATH", "refused 13601", "13601"),
        (null, "SELECT i.id FROM dbo.item AS i FOR XML RAW", "ran", null),
        (null, "SELECT 1 FROM dbo.item AS i FOR XML RAW", "refused 6809", "6809"),
        (null, "SELECT i.id, i.id FROM dbo.item AS i FOR XML RAW", "refused 6810", "6810"),
        (null, "SELECT i.id, 1 FROM dbo.item AS i FOR XML AUTO", "refused 6809", "6809"),
        (null, "SELECT i.id FROM dbo.item AS i FOR XML EXPLICIT", "refused 6801", "6801"),
        (null, "SELECT i.n, i.id AS [@id] FROM dbo.item AS i FOR XML PATH", "refused 6852", "6852"),
        (null, "SELECT CAST(1 AS binary(4)) AS b FROM dbo.item FOR XML RAW", "refused 6829", "6829"),
        (null, "SELECT 1 FROM dbo.item AS i FOR XML RAW ('a b')", "refused 6809", "6809"),
        (null, "SELECT i.d % 2 AS y FROM dbo.item AS i FOR XML RAW ('a b')", "refused 402", "402"),
        (null, "SELECT i.id FROM dbo.item AS i FOR XML RAW ('a b'); SELECT CAST(1 AS date) AS y", "refused 6850", "6850"),
        (null, "SELECT 1 AS a FROM STRING_SPLIT('a', ',') AS s FOR JSON AUTO", "refused 13600", "13600"),
        (null, "DECLARE @v int = 1; IF @v = 2 SELECT 1 FOR JSON PATH; ELSE SELECT 2 AS b", "refused 13605", "13605"),
        (null, "DELETE dbo.item WHERE d % 2 = 1", "refused 402", "402"),
        (null, "WITH q AS (SELECT DISTINCT qty FROM dbo.item) DELETE q WHERE EXISTS (SELECT 1 FROM (SELECT 1) AS d)", "refused 8155", null),
        (null, "WITH q AS (SELECT qty FROM dbo.item) UPDATE q SET qty = 1; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "UPDATE i SET qty = 1 FROM dbo.item AS i; SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "DECLARE @t TABLE (i int); INSERT @t VALUES (1); SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "DECLARE c CURSOR FOR SELECT id FROM dbo.item; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "SELECT i.d % 2 AS y FROM dbo.item AS i; USE tempdb", "refused 402", "402"),
        (null, "SET SHOWPLAN_ALL ON; SELECT CAST(1 AS date) AS y", "refused 1067", null),
        (null, "SELECT CAST(1 AS date) AS y; SET SHOWPLAN_ALL ON", "refused 1067", null),
        (null, "SELECT 1 AS \"a\" FROM (SELECT 1) AS q; SET QUOTED_IDENTIFIER OFF", "refused 8155", null),
        ("@p int", "SELECT @p FOR JSON PATH", "refused 13605", "13605"),
        (null, "SELECT i.x AS [@x] FROM dbo.item AS i FOR XML PATH", "refused 6851", "6851"),
        (null, "SELECT i.nope FROM dbo.item AS i; SELECT CAST(1 AS date) AS y", "refused 207", null),
        (null, "SELECT CAST(1 AS date) AS y; SELECT i.nope FROM dbo.item AS i", "refused 529", null),
        (null, "WITH c AS (SELECT 1 AS a), c AS (SELECT 2 AS a) SELECT a FROM c FOR JSON PATH", "refused 239", "239"),
        // A document the server refuses ends the check, so a column after it that isn't there gets no error; before it, or in its own statement, the column's comes first. HAR2110 warns of those.
        (null, "SELECT 1 FOR JSON PATH; SELECT i.id FROM dbo.item AS i WHERE i.nope = 1", "refused 13605", null),
        (null, "SELECT i.id FROM dbo.item AS i WHERE i.nope = 1; SELECT 1 FOR JSON PATH", "refused 207", null),
        (null, "SELECT 1 AS a FOR JSON AUTO; SELECT i.id FROM dbo.item AS i WHERE i.nope = 1", "refused 13600", null),
        (null, "SELECT i.id FROM dbo.item AS i WHERE i.nope = 1; SELECT 1 AS a FOR JSON AUTO", "refused 207", null),
        (null, "SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH; SELECT i.id FROM dbo.item AS i WHERE i.nope = 1", "refused 13601", null),
        (null, "SELECT i.id FROM dbo.item AS i WHERE i.nope = 1; SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", "refused 207", null),
        (null, "SELECT 1 FROM dbo.item AS i FOR XML RAW; SELECT i.id FROM dbo.item AS i WHERE i.nope = 1", "refused 6809", null),
        (null, "SELECT i.id FROM dbo.item AS i WHERE i.nope = 1; SELECT 1 FROM dbo.item AS i FOR XML RAW", "refused 207", null),
        (null, "SELECT 1 AS a FOR XML AUTO; SELECT i.id FROM dbo.item AS i WHERE i.nope = 1", "refused 6800", null),
        (null, "SELECT i.id FROM dbo.item AS i WHERE i.nope = 1; SELECT 1 AS a FOR XML AUTO", "refused 207", null),
        (null, "SELECT 1 FROM dbo.item AS i WHERE i.nope = 1 FOR JSON PATH", "refused 207", null),
        (null, "SET IDENTITY_INSERT dbo.item ON; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "INSERT dbo.v (id, d) VALUES (1, NULL); SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "UPDATE STATISTICS dbo.item; SELECT CAST(1 AS date) AS y", "refused 529", null),
        (null, "SELECT CAST(1 AS date) AS y; CREATE TABLE #t (a int, a int)", "refused 529", "529"),
        // A file is planned too, so a hint is refused before the statement after it, and after what the statement itself is refused for.
        (null, "SELECT id FROM dbo.item WITH (INDEX(nope)); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "SELECT id FROM dbo.item WITH (INDEX(99)); SELECT CAST(1 AS date) AS y", "refused 307", null),
        (null, "SELECT id FROM dbo.item WITH (FORCESEEK); SELECT CAST(1 AS date) AS y", "refused 8622", null),
        (null, "SELECT id FROM dbo.item WITH (FORCESEEK (nope (id))); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "SELECT a.id FROM dbo.item AS a INNER HASH JOIN dbo.item AS b ON a.id < b.id; SELECT CAST(1 AS date) AS y", "refused 8622", null),
        (null, "SELECT a.id FROM dbo.item AS a JOIN dbo.item AS b ON a.id < b.id OPTION (MERGE JOIN); SELECT CAST(1 AS date) AS y", "refused 8622", null),
        (null, "IF EXISTS (SELECT 1 FROM dbo.item WITH (INDEX(nope))) PRINT 'a'; SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "DECLARE @n int = (SELECT MAX(id) FROM dbo.item WITH (INDEX(nope))); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "UPDATE i SET qty = 1 FROM dbo.item AS i WITH (INDEX(nope)); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "WITH c AS (SELECT id FROM dbo.item WITH (INDEX(nope))) DELETE dbo.item WHERE id IN (SELECT id FROM c); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "MERGE dbo.item AS t USING dbo.item AS s ON t.id < s.id WHEN MATCHED THEN DELETE OPTION (HASH JOIN); SELECT CAST(1 AS date) AS y", "refused 8622", null),
        (null, "IF 1 = 0 SELECT id FROM dbo.item WITH (INDEX(nope)); SELECT CAST(1 AS date) AS y", "refused 308", null),
        (null, "SELECT id FROM dbo.item WITH (NOLOCK); SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "SELECT id FROM dbo.item WITH (UPDLOCK, HOLDLOCK); SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "SELECT id FROM dbo.item WITH (READCOMMITTED, ROWLOCK, XLOCK, NOWAIT); SELECT id FROM dbo.item WITH (READCOMMITTEDLOCK, PAGLOCK); SELECT id FROM dbo.item WITH (TABLOCKX, REPEATABLEREAD); SELECT id FROM dbo.item WITH (TABLOCK, SERIALIZABLE); SELECT id FROM dbo.item WITH (READUNCOMMITTED); SELECT CAST(1 AS date) AS y", "refused 529", "529"), // cspell:disable-line (the server's names for its hints)
        (null, "SELECT id FROM dbo.item OPTION (RECOMPILE); SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "SELECT id FROM dbo.item OPTION (MAXDOP 1, FAST 5); SELECT CAST(1 AS date) AS y", "refused 529", "529"),
        (null, "SELECT CAST(1 AS date) AS y; SELECT id FROM dbo.item WITH (INDEX(nope))", "refused 529", "529"),
        (null, "SELECT CAST(1 AS date) AS y FROM dbo.item WITH (INDEX(nope))", "refused 529", "529"),
        (null, "SELECT i.id + 1 FROM dbo.item AS i WITH (INDEX(nope)) FOR JSON PATH", "refused 13605", "13605"),
        (null, "SELECT i.id, i.id FROM dbo.item AS i WITH (INDEX(nope)) FOR XML RAW", "refused 6810", "6810"),
        (null, "SELECT i.x AS [@x] FROM dbo.item AS i WITH (INDEX(nope)) FOR XML PATH", "refused 6851", "6851"),
    ];

    [Fact]
    public async Task A_file_haruspex_warns_of_is_refused_before_it_runs_with_the_error_it_names()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync("INSERT dbo.item VALUES (7, '2020-01-01', 9, '<a/>', N'a');", token);

        // A file with a parameter of a type 2022 lacks is refused for that, whatever else is wrong with it, and one that calls a function it lacks for that.
        var files = Files.Select(f => f with { Outcome = server.HasAllIn(f.Parameter ?? "") ? server.OrRefused(f.File, f.Outcome, "refused ") : "refused 2715" }).ToList();
        var warned = RefusedModules.WarnedFiles(Schema, [.. Files.Select(f => f.Parameter is { } p ? $"-- @param {p}\n{f.File}" : f.File)], 170);
        var outcomes = new List<(string?, string, string, string?)>();
        foreach (var (i, (parameter, file, _, _)) in Files.Index())
            outcomes.Add((parameter, file, await RefusedModules.SentAsAFile(scratch, file, token, parameter), warned.GetValueOrDefault(i)));

        Assert.DoesNotContain(outcomes, o => server.HasAllIn(o.Item1 ?? "") && server.HasAllIn(o.Item2) && o.Item4 is { } said && !said.Split(" or ").Any(e => o.Item3 == $"refused {e}"));
        Assert.Equal(files, outcomes);
    }
}
