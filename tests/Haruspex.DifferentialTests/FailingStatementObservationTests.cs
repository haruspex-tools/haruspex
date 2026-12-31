using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A statement that fails whenever it runs, in a module the server creates (HAR2113, decision 0263). Each is put in a procedure and in a trigger, reached and after a <c>RETURN</c>, so that
/// "whether or not it reaches this statement" is said only where the server fails the call that doesn't.
/// </summary>
public class FailingStatementObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.crate (id int NOT NULL PRIMARY KEY);
        GO
        INSERT INTO dbo.crate VALUES (1);
        GO
        CREATE TABLE dbo.fired (id int);
        GO
        CREATE VIEW dbo.shown AS SELECT id FROM dbo.crate;
        GO
        CREATE FUNCTION dbo.listed() RETURNS TABLE AS RETURN SELECT id FROM dbo.crate;
        GO
        CREATE SYNONYM dbo.other FOR dbo.crate;
        GO
        CREATE PROCEDURE dbo.sends AS SELECT 1 AS a FOR JSON PATH;
        GO
        CREATE PROCEDURE dbo.nests AS DECLARE @t TABLE (a int); INSERT INTO @t EXEC (N'SELECT 1');
        GO
        CREATE PROCEDURE dbo.assigns AS DECLARE @x int; SELECT @x = 1 FOR JSON PATH;
        GO
        CREATE PROCEDURE dbo.through AS EXEC dbo.sends;
        GO
        CREATE PROCEDURE dbo.recovers AS BEGIN TRY SELECT 1 AS a FOR JSON PATH END TRY BEGIN CATCH SELECT N'b' AS a END CATCH;
        GO
        CREATE PROCEDURE dbo.throws AS IF EXISTS (SELECT 1 FROM dbo.crate) THROW 50001, N'no', 1; SELECT 1 AS a FOR JSON PATH;
        """;

    private const string Table = "CREATE TABLE #t (a int, g geometry); ";

    /// <summary>A write with two faults, the second of which is all a trigger's text tells: the message allows for another error first.</summary>
    private const string TwoFaults = "UPDATE #t SET a = NULL, @i = a = NULL;";

    private const string Received = "CREATE TABLE #r (a nvarchar(max)); ";

    /// <summary>Each statement, what goes before it, the error, which the message names too, and what is said: every call, each that reaches it, the statement alone, or nothing.</summary>
    private static readonly (string Before, string Statement, string Error, string Said)[] Statements =
    [
        ("", "CREATE TABLE #d (a int, a int);", "2705", "every"),
        ("", "CREATE TABLE ##haruspex_failing (a int, a int);", "2705", "every"),
        ("", "CREATE TABLE dbo.made (a int, a int);", "2705", "every"),
        ("", "SELECT 1 AS a, 2 AS a INTO #d;", "2705", "every"),
        ("", "SELECT 1 AS a, 2 AS a INTO #d UNION ALL SELECT 3, 4;", "2705", "every"),
        ("", "SELECT id, id INTO #d FROM dbo.crate;", "2705", "every"),
        ("", "SELECT c.id, s.id INTO #d FROM dbo.crate AS c JOIN dbo.shown AS s ON s.id = c.id;", "2705", "every"),
        ("", "SELECT id, id INTO #d FROM dbo.listed();", "2705", "every"),
        ("", "SELECT id, id INTO #d FROM dbo.crate OPTION (RECOMPILE);", "2705", "reached"),
        ("", "SELECT 1 AS a, 2 AS a INTO #d OPTION (HASH JOIN, RECOMPILE);", "2705", "reached"),
        ("", "SELECT id, id INTO #d FROM dbo.crate OPTION (MAXDOP 1);", "2705", "every"),
        ("DECLARE @x int; ", "SELECT @x = 1 FOR JSON PATH OPTION (RECOMPILE);", "6819", "reached"),
        (Table, "SELECT a, a INTO #d FROM #t;", "2705", "reached"),
        ("DECLARE @x int; ", "SELECT @x = id FROM dbo.crate FOR XML PATH;", "6819", "every"),
        ("DECLARE @x int; ", "SELECT @x = 1 FOR JSON PATH;", "6819", "every"),
        (Table + "DECLARE @x int; ", "SELECT @x = a FROM #t FOR XML PATH;", "6819", "reached"),
        (Table, "INSERT INTO #t (a, a) VALUES (1, 2);", "264", "reached"),
        (Table, "UPDATE #t SET a = 1, a = 2;", "264", "reached"),
        (Table, "UPDATE #t SET g = NULL, g.STSrid = 2;", "264", "reached"),
        (Table, "UPDATE dbo.crate SET id = 1 OUTPUT inserted.id, 2 INTO #t (a, a);", "264", "reached"),
        (Table, "MERGE #t AS t USING dbo.crate AS c ON c.id = t.a WHEN MATCHED THEN UPDATE SET a = 1, a = 2;", "264", "reached"),
        (Table + "DECLARE @i tinyint; ", "UPDATE #t SET @i = a = 5;", "425", "reached"),
        ("CREATE TABLE #t (a varchar(10)); DECLARE @i varchar(5); ", "UPDATE #t SET @i = a = NULL;", "426", "reached"),
        ("CREATE TABLE #t (a varbinary(max)); DECLARE @i varbinary(8); ", "UPDATE #t SET @i = a = a;", "426", "reached"),
        ("SELECT CAST(NULL AS nvarchar(10)) AS a INTO #t; DECLARE @i nvarchar(5); ", "UPDATE #t SET @i = a = NULL;", "426", "reached"),
        ("CREATE TABLE #t (a decimal(9,2)); DECLARE @i decimal(5,2); ", "UPDATE #t SET @i = a = NULL;", "4187", "reached"),
        ("CREATE TABLE #t (a decimal(9,2)); DECLARE @i decimal(9,1); ", "UPDATE #t SET @i = a = a;", "4187", "reached"),
        ("CREATE TABLE #t (a datetime2(7)); DECLARE @i datetime2(3); ", "UPDATE #t SET @i = a = NULL;", "4187", "reached"),
        ("CREATE TABLE #t (a varchar(10) COLLATE Latin1_General_BIN2); DECLARE @i varchar(10); ", "UPDATE #t SET @i = a = NULL;", "549", "reached"),
        ("CREATE TABLE #t (a varchar(10) COLLATE DATABASE_DEFAULT); DECLARE @i varchar(10); ", "UPDATE #t SET @i = a = NULL;", "", "nothing"),
        ("CREATE TABLE #t (a varchar(10) COLLATE Latin1_General_BIN2); DECLARE @i varchar(5); ", "UPDATE #t SET @i = a = NULL;", "426", "reached"),
        ("CREATE TABLE #t (a varchar(10), b int); DECLARE @i varchar(5), @j tinyint; ", "UPDATE #t SET @i = a = NULL, @j = b = 1;", "426", "reached"),
        ("CREATE TABLE #t (a nvarchar(max)); DECLARE @i json; ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a json); DECLARE @i nvarchar(max); ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a json); DECLARE @i vector(3); ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a vector(3)); DECLARE @i int; ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a vector(4)); DECLARE @i vector(3); ", "UPDATE #t SET @i = a = NULL;", "42204", "reached"),
        ("CREATE TABLE #t (a vector(3)); DECLARE @i vector(4); ", "UPDATE #t SET @i = a = NULL;", "42204", "reached"),
        ("CREATE TABLE #t (a sql_variant); DECLARE @i int; ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a geometry); DECLARE @i geography; ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a xml); DECLARE @i json; ", "UPDATE #t SET @i = a = NULL;", "425", "reached"),
        ("CREATE TABLE #t (a vector(3)); DECLARE @i vector(3); ", "UPDATE #t SET @i = a = NULL;", "", "nothing"),
        ("CREATE TABLE #t (a json); DECLARE @i json; ", "UPDATE #t SET @i = a = NULL;", "", "nothing"),
        ("CREATE TABLE #t (a xml); DECLARE @i xml; ", "UPDATE #t SET @i = a = NULL;", "", "nothing"),
        ("CREATE TABLE #t (a geometry); DECLARE @i geometry; ", "UPDATE #t SET @i = a = NULL;", "", "nothing"),
        ("CREATE TABLE #t (a varchar(10)); DECLARE @i varchar(5); ", TwoFaults, "426", "reached"),
        (Received, "INSERT INTO #r EXEC dbo.sends;", "13602", "statement"),
        (Received, "INSERT INTO #r EXEC dbo.through;", "13602", "statement"),
        (Received, "INSERT INTO #r EXEC dbo.nests;", "8164", "statement"),
        (Received, "INSERT INTO #r EXEC dbo.assigns;", "6819", "nothing"),
        (Received, "INSERT INTO #r EXEC dbo.throws;", "50001", "nothing"),
        (Received, "INSERT INTO #r EXEC dbo.recovers;", "3930", "nothing"),
        ("DECLARE @i tinyint, @n int = 0; CREATE TABLE #t (a int); ", "WHILE @n < 2 BEGIN IF @n = 1 UPDATE #t SET @i = a = 5; ALTER TABLE #t ALTER COLUMN a tinyint; SET @n += 1 END;", "", "nothing"),
        ("DECLARE @i tinyint, @n int = 0; CREATE TABLE #t (a int); ", "again: IF @n = 1 UPDATE #t SET @i = a = 5; ALTER TABLE #t ALTER COLUMN a tinyint; SET @n += 1; IF @n < 2 GOTO again;", "", "nothing"),
        ("DECLARE @v varchar(5), @n int = 0; CREATE TABLE #t (a char(10)); ", "WHILE @n < 2 BEGIN IF @n = 1 UPDATE #t SET @v = a = NULL; ALTER TABLE #t ALTER COLUMN a varchar(20); SET @n += 1 END;", "426", "nothing"),
        (Table, "UPDATE #t SET a = 1;", "", "nothing"),
        (Table + "INSERT INTO #t VALUES (1, NULL); ", "UPDATE t SET g.STSrid = 1, a = 2 FROM #t AS t JOIN dbo.crate AS g ON g.id = 2;", "", "nothing"),
        ("", "CREATE TABLE #d (a int, b int);", "", "nothing"),
        (Table, "SELECT g.STX, g.STY INTO #d FROM #t;", "1038", "nothing"),
    ];

    private static readonly (string Before, string Statement, string Error, string Said)[] Below130 =
    [
        ("DECLARE @n int; ", "SELECT @n = COUNT(*) FROM STRING_SPLIT(N'a', N',');", "208", "reached"),
        ("DECLARE @n int; ", "IF EXISTS (SELECT 1 FROM STRING_SPLIT(N'a', N',')) SET @n = 1;", "208", "reached"),
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(120)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_statement_said_to_fail_does_and_every_call_only_where_one_that_misses_it_fails_too(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var all = level < 130 ? [.. Statements, .. Below130] : Statements;
        var cases = all.Where(c => server.HasAllIn(c.Before + c.Statement)).ToArray();
        Assert.Equal(server.Has(ServerFeature.JsonType) ? 0 : 9, all.Length - cases.Length);
        var differences = new List<string>();
        foreach (var inTrigger in new[] { false, true })
        {
            var said = Said([.. cases.Select(c => c.Before + c.Statement)], level, inTrigger);
            foreach (var (i, (before, statement, error, expected)) in cases.Index())
            {
                var reached = await Runs(before + statement);
                var missed = await Runs(before + "IF 1 = 1 RETURN; " + statement);
                var says = inTrigger && statement == TwoFaults ? "reached 264"
                    : expected == "nothing" || (inTrigger && NeedsTheWalk(statement)) ? "nothing"
                    : $"{expected} {error}";
                if (reached != error || missed != (expected == "every" ? error : "") || said[i] != says)
                    differences.Add($"{(inTrigger ? "in a trigger, " : "")}{before}{statement} reached {reached}, missed {missed}, haruspex says {said[i]}");
            }

            async Task<string> Runs(string body)
            {
                var (create, call, drop) = inTrigger
                    ? ($"CREATE TRIGGER dbo.fires ON dbo.fired AFTER INSERT AS {body}", "INSERT INTO dbo.fired VALUES (1);", "DROP TRIGGER dbo.fires;")
                    : ($"CREATE PROCEDURE dbo.fails AS {body}", "EXEC dbo.fails;", "DROP PROCEDURE dbo.fails;");
                await scratch.ExecuteAsync(create, token);
                var error = await RefusedModules.FirstError(session, call, token);
                await scratch.ExecuteAsync(drop, token);
                return error ?? "";
            }
        }

        Assert.True(differences.Count == 0, string.Create(CultureInfo.InvariantCulture, $"{differences.Count} differ at {level}:\n") + string.Join('\n', differences));
    }

    private static readonly string[] CallersColumns = ["int", "varchar(5) COLLATE DATABASE_DEFAULT", "varchar(20)", "geometry"];

    /// <summary>Statements of a callee over the caller's <c>#c</c>, what each fails with where its column is each of <see cref="CallersColumns"/>, and whether anything is said.</summary>
    public static TheoryData<string, string, bool> OverACallersTable { get; } = new()
    {
        { "DECLARE @v varchar(5); UPDATE #c SET @v = a = NULL;", "425,,426,425", false },
        { "DECLARE @v varchar(5); SELECT a INTO #t FROM #c; UPDATE #t SET @v = a = NULL;", "425,,426,425", false },
        { "SELECT a INTO #t FROM #c; UPDATE #t SET a = NULL, a.STSrid = 1;", "4104,4104,4104,264", false },
        { "UPDATE #c SET a = NULL, a = NULL;", "264,264,264,264", true },
        { "SELECT a, a INTO #d FROM #c;", "2705,2705,2705,2705", true },
        { "DECLARE @x int; SELECT @x = 1 FROM #c FOR XML PATH;", "6819,6819,6819,6819", true },
    };

    [Theory]
    [MemberData(nameof(OverACallersTable))]
    public async Task What_a_callee_does_to_its_caller_s_table_is_said_to_fail_only_where_it_does_whatever_that_table_is(string body, string errors, bool said)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var modules = new List<string> { $"CREATE PROCEDURE dbo.does AS {body}" };
        modules.AddRange(CallersColumns.Select((type, i) => $"CREATE PROCEDURE dbo.calls{i} AS CREATE TABLE #c (a {type}); EXEC dbo.does;"));
        foreach (var module in modules)
            await scratch.ExecuteAsync(module, token);
        await using var session = await scratch.SessionAsync(token);
        var found = new List<string>();
        for (var i = 0; i < CallersColumns.Length; i++)
            found.Add(await RefusedModules.FirstError(session, $"EXEC dbo.calls{i};", token) ?? "");
        Assert.Equal(errors, string.Join(',', found));

        var dir = Directory.CreateTempSubdirectory("haruspex-fails-");
        try
        {
            await File.WriteAllTextAsync(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", modules), token);
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: 170);

            // A run may hold one caller, or two that agree, and not the one whose table the statement runs over.
            foreach (var included in new[] { "dbo.calls2", "dbo.calls3", "dbo.calls*", "dbo.*" })
                Assert.Equal(said, project.Infer(project.Select([ObjectPattern.Parse(included)]).Procedures).Diagnostics.Any(d => d.Code.ToString() == "HAR2113"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>What is found by the types a walk follows, or by what a call does: a trigger isn't walked, so nothing is said there.</summary>
    private static bool NeedsTheWalk(string statement) =>
        statement.Contains("EXEC", StringComparison.Ordinal) || statement.Contains("@i =", StringComparison.Ordinal) || statement.Contains("@v =", StringComparison.Ordinal) || statement.Contains("g.STSrid", StringComparison.Ordinal);

    /// <summary>What haruspex says of each body: that every call fails, each that reaches the statement, or the statement whenever it runs, with the error it names, or nothing.</summary>
    private static List<string> Said(IReadOnlyList<string> bodies, int level, bool inTrigger)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-fails-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), Schema);
            for (var i = 0; i < bodies.Count; i++)
            {
                var n = i.ToString("000", CultureInfo.InvariantCulture);
                File.WriteAllText(
                    Path.Join(dir.FullName, $"m{n}.sql"),
                    inTrigger
                        ? $"CREATE TABLE dbo.t{n} (id int);\nGO\nCREATE TRIGGER dbo.g{n} ON dbo.t{n} AFTER INSERT AS {bodies[i]}\nGO\nCREATE PROCEDURE dbo.p{n} AS INSERT INTO dbo.t{n} VALUES (1);"
                        : $"CREATE PROCEDURE dbo.p{n} AS {bodies[i]}");
            }

            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            var warnings = project.Infer(project.Procedures).Diagnostics.Where(d => d.Code.ToString() == "HAR2113").ToList();
            return [.. bodies.Select((_, i) => warnings.SingleOrDefault(w => w.At!.ToString().Contains($"m{i.ToString("000", CultureInfo.InvariantCulture)}.sql:", StringComparison.Ordinal))?.Message switch
            {
                null => "nothing",
                var m when m.StartsWith("Every ", StringComparison.Ordinal) => $"every {Named(m)}",
                var m when m.StartsWith("Each ", StringComparison.Ordinal) => $"reached {Named(m)}",
                var m => $"statement {Named(m)}",
            })];
        }
        finally
        {
            dir.Delete(recursive: true);
        }

        static string Named(string message) => Regex.Match(message, @"\(error (\d+)").Groups[1].Value;
    }
}
