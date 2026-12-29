using Haruspex.Cli;
using Haruspex.Tests.Sources;

namespace Haruspex.Tests.Cli;

/// <summary>
/// No message, report or generated file shows what a string of the database's SQL holds, since it may be a password
/// (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md). Each statement here gives one a value found nowhere else, so that wherever it is
/// printed is found. What a query returns and what a query file runs are the exceptions, and each is looked for where it belongs.
/// </summary>
public class HiddenStringTests
{
    /// <summary>What each string holds, before its number.</summary>
    private const string Secret = "swordfish";

    /// <summary>The bodies of procedures, each with a string where a password, a key or an address with a token in it may be.</summary>
    private static readonly string[] Bodies =
    [
        "SELECT a.id FROM OPENROWSET('MSOLEDBSQL', 'far';'reader';'?', 'SELECT 1 AS id') AS a;",
        "SELECT a.id FROM OPENROWSET('MSOLEDBSQL', 'Server=far;PWD=?;', 'SELECT 1 AS id') AS a;",
        "SELECT a.BulkColumn FROM OPENROWSET(BULK 'https://b.example/x?sig=?', SINGLE_CLOB) AS a;",
        "SELECT a.id FROM OPENDATASOURCE('MSOLEDBSQL', 'Server=far;PWD=?').db.dbo.t AS a;",
        "SELECT * FROM OPENDATASOURCE('MSOLEDBSQL', 'Server=far;PWD=?').db.dbo.t;",
        "SELECT a.id FROM OPENQUERY(far, 'SELECT id FROM f(''?'')') AS a;",
        "EXEC OPENDATASOURCE('MSOLEDBSQL', 'Server=far;PWD=?').db.dbo.p;",
        "EXEC sp_addlinkedsrvlogin 'far', 'false', NULL, 'reader', '?';",
        "EXEC sp_addlinkedsrvlogin far, false, NULL, reader, ?;",
        "EXEC dbo.not_here @password = '?';",
        "EXEC dbo.not_here @password = [?];",
        "EXEC ('CREATE LOGIN b WITH PASSWORD = ''?''');",
        "EXEC ('SELECT ''?''') AT far;",
        "EXEC sp_executesql N'SELECT * FROM OPENROWSET(''x'', ''far'';''reader'';''?'', ''q'')';",
        "CREATE TABLE #r (id int); INSERT INTO #r EXEC sp_addlinkedsrvlogin 'far', 'false', NULL, 'reader', '?'; SELECT id FROM #r;",
        "SELECT MISSING('?') AS a;",
        "SELECT dbo.nope(N'?') AS a;",
        "SELECT '?' - '?' AS a;",
        "SELECT CONVERT(int, '?') AS a;",
        "SELECT REGEXP_REPLACE('?', '(', 'x') AS a;",
        "SELECT ENCRYPTBYPASSPHRASE('?', 'x') AS a, HASHBYTES('SHA2_256', '?') AS b;",
        "SELECT DECRYPTBYPASSPHRASE('?', 0x01) AS a, (SELECT DECRYPTBYPASSPHRASE('?', 0x01) AS v FOR JSON PATH) AS b;",
        "SELECT PWDCOMPARE('?', 0x01) AS a;",
        "SELECT missing FROM dbo.t WHERE name = '?';",
        "SELECT JSON_VALUE(name, '$.' + '?') AS a FROM dbo.t;",
        "SELECT '{\"a\":\"?' + name + '\"}' AS a FROM dbo.t;",
        "CREATE LOGIN reader WITH PASSWORD = N'?'; SELECT 1 AS id;",
        "OPEN SYMMETRIC KEY k DECRYPTION BY PASSWORD = '?'; SELECT 1 AS id;",
        "CREATE DATABASE SCOPED CREDENTIAL c WITH IDENTITY = 'i', SECRET = '?'; SELECT 1 AS id;",
        "EXECUTE AS LOGIN = '?'; SELECT 1 AS id; REVERT;",
        "THROW 50000, '?', 1;",
        "SELECT JSON_QUERY('{\"password\":\"?' + '') AS a, JSON_QUERY('[\"ā ?') AS b;",
        "SELECT JSON_QUERY('{\"password\":\"?') AS a;",
        "DECLARE @x nvarchar(max) = '?'; SELECT JSON_QUERY(@x) AS a;",
        "DECLARE @v vector(2) = '[1,2]'; SELECT VECTOR_NORM(@v, '?') AS a, VECTOR_DISTANCE('?', @v, @v) AS b;",
        "SELECT JSON_VALUE(name, '?') AS a FROM dbo.t;",
        "RAISERROR('?', 16, 1); SELECT 1 AS id;",
        "DECLARE @r nvarchar(max); EXEC sp_invoke_external_rest_endpoint @url = N'https://x.example?code=?', @response = @r OUTPUT; SELECT JSON_QUERY(@r, '$.result') AS r;",
        "DECLARE @r nvarchar(max); EXEC sp_invoke_external_rest_endpoint @url = N'https://x.example/plans/?', @method = 'GET', @response = @r OUTPUT; SELECT JSON_QUERY(@r, '$.result') AS r;",
        "DECLARE @r nvarchar(max); DECLARE @h nvarchar(4000) = N'{\"Accept\":\"' + N'?' + N'\"}'; EXEC sp_invoke_external_rest_endpoint @url = N'https://x.example/one', @method = 'GET', @headers = @h, @response = @r OUTPUT; SELECT JSON_QUERY(@r, '$.result') AS r;",
    ];

    private const string Tables = "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, name varchar(50) NULL DEFAULT 'swordfishDefault', CHECK (name <> 'swordfishCheck'));";

    private static IEnumerable<(string Name, string Body)> Procedures => Bodies.Select((b, i) => ($"p{i}", b.Replace("?'", $"{Secret}{i}'", StringComparison.Ordinal)
        .Replace("?;", $"{Secret}{i};", StringComparison.Ordinal).Replace("[?]", $"[{Secret}{i}]", StringComparison.Ordinal)));

    /// <summary>The source in each form haruspex reads.</summary>
    public static TheoryData<string> Sources => ["db", "db/store.sqlproj", "store.dacpac"];

    [Theory]
    [MemberData(nameof(Sources))]
    public void No_output_shows_what_a_string_of_the_database_holds(string source)
    {
        using var folder = Store(source);
        var said = new List<(string Where, string Text)>();
        foreach (var format in new[] { "text", "github", "json", "sarif" })
        {
            foreach (var command in new[] { "generate", "check" })
                said.Add(($"{command} --format {format}", Run(folder, command, "--format", format, "-v")));
        }

        said.AddRange(Directory.EnumerateFiles(Path.Combine(folder.Path, "out"), "*", SearchOption.AllDirectories).Select(f => (Path.GetFileName(f), File.ReadAllText(f))));

        // The bodies are read: what each is known by, or why it isn't, is there to be shown.
        Assert.Contains(said, s => s.Where == "haruspex.ir.json" && s.Text.Contains("OPENROWSET('…', '…';'…';'…', '…')", StringComparison.Ordinal));
        Assert.All(Procedures, p => Assert.Contains(said, s => s.Where == "haruspex.ir.json" && s.Text.Contains($"\"dbo.{p.Name}\"", StringComparison.Ordinal)));
        Assert.All(
            ["it may send a request that no endpoint declared in the config file matches", "all match", "its @headers accept a type whose format was not observed",
                "The literal '…' is not valid JSON", "SQL Server knows no such norm: it takes norm1, norm2 or norminf.", "SQL Server knows no such metric: it takes cosine, euclidean or dot."],
            why => Assert.Contains(said, s => s.Where == "haruspex.ir.json" && s.Text.Contains(why, StringComparison.Ordinal)));
        Assert.Equal([], said.SelectMany(s => Showing(s.Where, s.Text)));
    }

    [Fact]
    public void A_baseline_s_report_shows_none_either()
    {
        using var folder = Store("db");
        folder.File("before/t.sql", Tables);
        foreach (var (name, _) in Procedures)
            folder.File($"before/{name}.sql", $"CREATE PROCEDURE dbo.{name} AS\nBEGIN\n    SELECT 1 AS before;\nEND;");

        Assert.Equal([], Showing("check", Run(folder, "check", "--baseline", "before", "-v")));
    }

    [Theory]
    [InlineData("db/bad.sql", "CREATE LOGIN reader WITH PASSWORD = 'swordfish' 'swordfish';")]
    [InlineData("db/bad.sql", "EXEC sp_addlinkedsrvlogin 'reader', 'swordfish")]
    [InlineData("db/bad.sql", "PRINT 'it's; EXEC sp_addlinkedsrvlogin 'reader', 'swordfish'")]
    [InlineData("q/bad.sql", "SELECT 1 AS a WHERE 'a' = 'swordfish' 'swordfish';")]
    [InlineData("q/bad.sql", "SELECT 'a AS a WHERE 'swordfish' = 'b';")]
    [InlineData("q/bad.sql", "GO\nSELECT 1 AS a WHERE 'a' = 'swordfish' 'swordfish';\nGO")]
    public void A_syntax_error_shows_none(string file, string sql)
    {
        using var folder = Store("db");
        folder.File(file, sql);

        foreach (var format in new[] { "text", "github", "json", "sarif" })
        {
            var said = Run(folder, "generate", "--format", format);
            Assert.Contains("HAR1001", said, StringComparison.Ordinal);
            Assert.Equal([], Showing(format, said));
        }
    }

    [Fact]
    public void A_syntax_error_in_a_package_shows_none()
    {
        using var folder = Store("store.dacpac");
        File.Delete(Path.Combine(folder.Path, "store.dacpac"));
        TestPackage.Write(Path.Combine(folder.Path, "store.dacpac"), TestPackage.Table("dbo", "t", "id int")
            + TestPackage.Check("dbo", "t", "id = 'swordfish' 'swordfish'") + TestPackage.Procedure("dbo", "p", "EXEC sp_addlinkedsrvlogin 'reader' 'swordfish';"));

        var said = Run(folder, "generate");

        Assert.Contains("HAR1001", said, StringComparison.Ordinal);
        Assert.Equal([], Showing("generate", said));
    }

    [Fact]
    public void What_a_query_file_runs_is_only_where_it_must_be()
    {
        using var folder = Store("db");
        folder.File("q/far.sql", "SELECT a.id FROM OPENROWSET('MSOLEDBSQL', 'far';'reader';'swordfishQuery', 'SELECT 1 AS id') AS a;");
        var said = Run(folder, "generate", "-v");

        // The function sends the file's SQL whole, so the module that holds it does, and the IR the module is made from (SECURITY.md).
        var files = Directory.EnumerateFiles(Path.Combine(folder.Path, "out")).Where(f => File.ReadAllText(f).Contains("swordfishQuery", StringComparison.Ordinal)).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(["haruspex.ir.json", "haruspex.mssql.ts"], files);
        Assert.Equal([], Showing("generate", said));
    }

    [Theory]
    // A file the server refuses to run, a column it lacks after a document it refuses, and a name in two cases, one of them perhaps rolled back.
    [InlineData("HAR2109", "q/bad.sql", "SELECT 'swordfish' - 'swordfish' AS a;")]
    [InlineData("HAR2109", "q/bad.sql", "SELECT CAST('swordfish' AS date) % 2 AS a;")]
    [InlineData("HAR2110", "q/bad.sql", "SELECT 'swordfish' FOR JSON PATH; SELECT id FROM dbo.t WHERE missing = 'swordfish';")]
    [InlineData("in a transaction that begins at", "db/two.sql", "BEGIN TRAN;\nGO\nCREATE PROCEDURE dbo.Two AS SELECT 'swordfish' AS a;\nGO\nROLLBACK;\nGO\nCREATE PROCEDURE dbo.two AS EXEC dbo.not_here @password = 'swordfish';")]
    public void What_is_said_of_a_file_shows_none(string said, string file, string sql)
    {
        using var folder = Store("db");
        folder.File(file, sql);

        foreach (var format in new[] { "text", "github", "json", "sarif" })
        {
            var output = Run(folder, "generate", "--format", format, "-v");
            Assert.Contains(said, output, StringComparison.Ordinal);
            Assert.Equal([], Showing(format, output));
        }
    }

    [Fact]
    public void A_crash_shows_no_value_an_exception_names()
    {
        var repeated = Assert.Throws<ArgumentException>(() => new Dictionary<string, int> { { Secret, 1 }, { Secret, 2 } });
        Assert.Contains(Secret, repeated.Message, StringComparison.Ordinal);

        var report = CrashReport.Of(new IOException("No space left on device : '/a/it's\n swordfish'", repeated));

        Assert.StartsWith("System.IO.IOException: No space left on device : '…'\n ---> System.ArgumentException: (its message isn't shown, since it may hold a string of the SQL)\n   at ", report, StringComparison.Ordinal);
        Assert.Equal([], Showing("crash", report));
    }

    [Fact]
    public void A_crash_says_where_it_was_thrown()
    {
        using var folder = Store("db");

        // A NUL in a path throws where the path is resolved (ExitCodeTests).
        var said = Run(folder, "generate", "--out", "out\0");

        Assert.StartsWith("haruspex: internal error: System.ArgumentException: ", said, StringComparison.Ordinal);
        Assert.Contains("   at Haruspex.Cli.", said, StringComparison.Ordinal);
    }

    /// <summary>The lines of a text that show one of the strings.</summary>
    private static IEnumerable<string> Showing(string where, string text) =>
        text.Split('\n').Where(l => l.Contains(Secret, StringComparison.OrdinalIgnoreCase)).Select(l => $"{where}: {l.Trim()}");

    private static string Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        HaruspexCli.Run(args, output, error, folder.Path);
        return output.ToString() + error;
    }

    private static TempDirectory Store(string source)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", $$"""
            { "source": "{{source}}", "out": "out", "queries": "q", "schemas": { "dbo": { "include": ["*"] } }, "emit": ["zod", "mssql", "json-schema", "mapping"],
              "endpoints": [{ "url": "https://x.example/plans/{id}", "method": "GET", "response": "plan.schema.json" }, { "url": "https://x.example/{what}/{id}", "method": "GET", "response": "plan.schema.json" }] }
            """);
        folder.File("plan.schema.json", """{ "type": "object" }""");
        folder.File("q/one.sql", "SELECT 1 AS one;");
        if (source.EndsWith(".dacpac", StringComparison.Ordinal))
        {
            TestPackage.Write(Path.Combine(folder.Path, source), TestPackage.Table("dbo", "t", "id int", "name varchar(50)?") + TestPackage.Check("dbo", "t", "name <> 'swordfishCheck'")
                + TestPackage.Default("dbo", "t", "name", "'swordfishDefault'", inline: false) + string.Concat(Procedures.Select(p => TestPackage.Procedure("dbo", p.Name, p.Body))));
            return folder;
        }

        folder.File("db/t.sql", Tables);
        folder.File("db/store.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.0.0"><PropertyGroup><Name>store</Name></PropertyGroup></Project>""");
        foreach (var (name, body) in Procedures)
            folder.File($"db/{name}.sql", $"CREATE PROCEDURE dbo.{name} AS\nBEGIN\n    {body}\nEND;");
        return folder;
    }
}
