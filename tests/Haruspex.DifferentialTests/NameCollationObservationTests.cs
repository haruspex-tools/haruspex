using System.Data.Common;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which collation SQL Server compares each kind of name by: the catalog's, which is the database's own unless it was created with
/// another (<c>CATALOG_COLLATION</c>), or the server's. Each kind is declared one way and read, or declared again, another: in
/// another case, with a trailing space, with an accent, and with <c>ß</c> for <c>ss</c>.
/// </summary>
/// <remarks>
/// Observed on SQL Server 2025 alone. On a server that compares by case the server's kinds do too, and the catalog's don't change;
/// the fixtures don't deploy to such a server, so that was observed apart from these tests (24 Dec 2026). A contained database compares every kind here by <c>Latin1_General_100_CI_AS_KS_WS_SC</c>,
/// the server's kinds included; that was observed on a server of its own (24 Dec 2026), since creating one needs a setting of the
/// whole server, so no test here holds it.
/// </remarks>
public class NameCollationObservationTests(SqlServerFixture server)
{
    private const string Catalog = "SQL_Latin1_General_CP1_CI_AS";

    /// <summary>The ways the second spelling differs from the first, in the order the answers are written.</summary>
    private static readonly (string First, string Second)[] Spellings = [("card", "CARD"), ("card", "card "), ("cafe", "café"), ("strasse", "straße")];

    /// <summary>
    /// The kinds the catalog's collation decides, each a list of batches: <c>{a}</c> is the first spelling and <c>{b}</c> the second,
    /// bracketed, and <c>@a</c> and <c>@b</c> are variables of them, and <c>{=a}</c> and <c>{=b}</c> are them as they are. The two are one name when every batch runs.
    /// </summary>
    private static readonly Dictionary<string, string[]> OfTheCatalog = new(StringComparer.Ordinal)
    {
        ["a table's column"] = ["CREATE TABLE dbo.t ({a} int);", "SELECT {b} FROM dbo.t;"],
        ["a key's column"] = ["CREATE TABLE dbo.t ({a} int NOT NULL, PRIMARY KEY ({b}));"],
        ["a foreign key's column"] = ["CREATE TABLE dbo.t ({a} int NOT NULL PRIMARY KEY);", "CREATE TABLE dbo.u (z int REFERENCES dbo.t ({b}));"],
        ["a column in a CHECK"] = ["CREATE TABLE dbo.t ({a} int, CHECK ({b} > 0));"],
        ["a column to insert into"] = ["CREATE TABLE dbo.t ({a} int);", "INSERT dbo.t ({b}) VALUES (1);"],
        ["inserted's column"] = ["CREATE TABLE dbo.t ({a} int);", "INSERT dbo.t OUTPUT inserted.{b} VALUES (1);"],
        ["a table"] = ["CREATE TABLE dbo.{a} (i int);", "SELECT i FROM dbo.{b};"],
        ["a table to alter"] = ["CREATE TABLE dbo.{a} (i int);", "ALTER TABLE dbo.{b} ADD j int;"],
        ["a view"] = ["CREATE VIEW dbo.{a} AS SELECT 1 AS i;", "SELECT i FROM dbo.{b};"],
        ["a procedure"] = ["CREATE PROCEDURE dbo.{a} AS SELECT 1 AS i;", "EXEC dbo.{b};"],
        ["a scalar function"] = ["CREATE FUNCTION dbo.{a}() RETURNS int AS BEGIN RETURN 1 END;", "SELECT dbo.{b}();"],
        ["a synonym"] = ["CREATE TABLE dbo.t (i int);", "CREATE SYNONYM dbo.{a} FOR dbo.t;", "SELECT i FROM dbo.{b};"],
        ["a schema"] = ["CREATE SCHEMA {a};", "CREATE TABLE {a}.t (i int);", "SELECT i FROM {b}.t;"],
        ["a type"] = ["CREATE TYPE dbo.{a} FROM int;", "DECLARE @x dbo.{b};"],
        ["a sequence"] = ["CREATE SEQUENCE dbo.{a} AS int;", "SELECT NEXT VALUE FOR dbo.{b};"],
        ["a constraint"] = ["CREATE TABLE dbo.t (i int, CONSTRAINT {a} CHECK (i > 0));", "ALTER TABLE dbo.t NOCHECK CONSTRAINT {b};"],
        ["an index"] = ["CREATE TABLE dbo.t (i int);", "CREATE INDEX {a} ON dbo.t (i);", "ALTER INDEX {b} ON dbo.t DISABLE;"],
        ["a trigger"] = ["CREATE TABLE dbo.t (i int);", "CREATE TRIGGER dbo.{a} ON dbo.t AFTER INSERT AS RETURN;", "DISABLE TRIGGER dbo.{b} ON dbo.t;"],
        ["a masked column"] = ["CREATE TABLE dbo.t ({a} int);", "ALTER TABLE dbo.t ALTER COLUMN {b} ADD MASKED WITH (FUNCTION = 'default()');"],
        ["a name in a string, renamed"] = ["CREATE TABLE dbo.{a} (i int);", "EXEC sp_rename N'dbo.{b}', N'other';"],
        ["a name in a string, described"] = ["CREATE TABLE dbo.t ({a} int);", "DECLARE @c sysname = PARSENAME(N'{b}', 1); EXEC sp_addextendedproperty N'MS_Description', N'x', N'SCHEMA', N'dbo', N'TABLE', N't', N'COLUMN', @c;"],
        ["a name in a string, looked up"] = ["CREATE TABLE dbo.{a} (i int);", "IF OBJECT_ID(N'dbo.{b}') IS NULL THROW 50000, N'none', 1;"],
        ["a table's alias"] = ["SELECT {b}.i FROM (SELECT 1 AS i) AS {a};"],
        ["a CTE"] = ["WITH {a} AS (SELECT 1 AS i) SELECT i FROM {b};"],
        ["a derived column"] = ["SELECT {b} FROM (SELECT 1 AS {a}) AS x;"],
        ["a listed column"] = ["SELECT {b} FROM (VALUES (1)) AS x ({a});"],
        ["an output column in ORDER BY"] = ["SELECT 1 AS {a} ORDER BY {b};"],
        ["an output column in ORDER BY before a source's, grouped"] = ["SELECT MAX(x.j) AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x GROUP BY x.j ORDER BY {b};"],
        ["an output column in ORDER BY before a source's, distinct"] = ["SELECT DISTINCT x.j AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x ORDER BY {b};"],
        ["an output column in ORDER BY of a UNION"] = ["SELECT x.j AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x UNION SELECT 3 ORDER BY {b};"],
        ["PIVOT's column"] = ["SELECT [1] FROM (SELECT 1 AS {a}, 5 AS n) AS x PIVOT (MAX(n) FOR {b} IN ([1])) AS p;"],
        ["a column PIVOT makes"] = ["SELECT p.{b} FROM (SELECT 'q' AS k, 5 AS n) AS x PIVOT (MAX(n) FOR k IN ({a})) AS p;"],
        ["UNPIVOT's list"] = ["SELECT v FROM (SELECT 1 AS {a}) AS x UNPIVOT (v FOR k IN ({b})) AS u;"],
        ["OPENJSON's column"] = ["SELECT {b} FROM OPENJSON(N'{}') WITH ({a} int '$.x');"],
        ["a savepoint"] = ["SAVE TRAN {a};", "ROLLBACK TRAN {b};"],
        ["a table function's column"] = ["CREATE FUNCTION dbo.f() RETURNS @r TABLE ({a} int) AS BEGIN RETURN END;", "SELECT {b} FROM dbo.f();"],
        ["a parameter at EXEC"] = ["CREATE PROCEDURE dbo.p @a int AS RETURN;", "EXEC dbo.p @b = 1;"],
        ["an argument of sp_executesql"] = ["EXEC sp_executesql N'SELECT 1', N'@a int', @b = 1;"],
    };

    /// <summary>The kinds the server's collation decides, written as <see cref="OfTheCatalog"/>'s are.</summary>
    private static readonly Dictionary<string, string[]> OfTheServer = new(StringComparer.Ordinal)
    {
        ["a variable"] = ["DECLARE @a int; SELECT @b;"],
        ["a variable for an OUTPUT parameter"] = ["CREATE PROCEDURE dbo.p @x int OUTPUT AS RETURN;", "DECLARE @a int; EXEC dbo.p @x = @b OUTPUT;"],
        ["a parameter in its body"] = ["CREATE PROCEDURE dbo.p @a int AS SELECT @b;"],
        ["a parameter of sp_executesql"] = ["EXEC sp_executesql N'SELECT @b', N'@a int', 1;"],
        ["a table variable"] = ["DECLARE @a TABLE (i int); SELECT i FROM @b;"],
        ["a table variable's column"] = ["DECLARE @t TABLE ({a} int); SELECT {b} FROM @t;"],
        ["a table variable's key"] = ["DECLARE @t TABLE ({a} int NOT NULL, PRIMARY KEY ({b}));"],
        ["a table type's column, read through a variable"] = ["CREATE TYPE dbo.tt AS TABLE ({a} int);", "DECLARE @t dbo.tt; SELECT {b} FROM @t;"],
        ["a temporary table"] = ["CREATE TABLE {#a} (i int);", "SELECT i FROM {#b};"],
        ["a temporary table's column"] = ["CREATE TABLE #t ({a} int);", "SELECT {b} FROM #t;"],
        ["a column SELECT INTO makes"] = ["SELECT 1 AS {a} INTO #t;", "SELECT {b} FROM #t;"],
        ["a temporary table's constraint"] = ["CREATE TABLE #t (i int, CONSTRAINT {a} CHECK (i > 0));", "ALTER TABLE #t DROP CONSTRAINT {b};"],
        ["a temporary procedure"] = ["CREATE PROCEDURE {#a} AS SELECT 1 AS i;", "EXEC {#b};"],
        ["a cursor"] = ["DECLARE {a} CURSOR LOCAL FOR SELECT 1; OPEN {b};"],
        ["a label"] = ["GOTO {=b}; {=a}: SELECT 1;"],
    };

    private static readonly string[] Window = ["SELECT SUM(x.i) OVER {b} FROM (SELECT 1 AS i) AS x WINDOW {a} AS (ORDER BY x.i);"];

    private static readonly string[] Differences = ["case", "space", "accent", "ß"];

    /// <summary>What refuses two spellings declared together, each with the errors that say they are one name.</summary>
    private static readonly Dictionary<string, (int[] Errors, string[] Batches, bool Server)> Together = new(StringComparer.Ordinal)
    {
        ["columns"] = ([2705], ["CREATE TABLE dbo.t ({a} int, {b} int);"], false),
        ["tables"] = ([2714], ["CREATE TABLE dbo.{a} (i int);", "CREATE TABLE dbo.{b} (i int);"], false),
        ["constraints"] = ([8168], ["CREATE TABLE dbo.t (i int, CONSTRAINT {a} CHECK (i > 0), CONSTRAINT {b} CHECK (i > 1));"], false),
        ["indexes"] = ([1913], ["CREATE TABLE dbo.t (i int);", "CREATE INDEX {a} ON dbo.t (i);", "CREATE INDEX {b} ON dbo.t (i);"], false),
        ["windows"] = ([16211], ["SELECT SUM(x.i) OVER {a} FROM (SELECT 1 AS i) AS x WINDOW {a} AS (ORDER BY x.i), {b} AS (ORDER BY x.i ROWS 1 PRECEDING);"], false),
        ["derived columns"] = ([8156], ["SELECT 1 AS v FROM (SELECT 1 AS {a}, 2 AS {b}) AS x;"], false),
        ["VALUES columns"] = ([8156], ["SELECT 1 AS v FROM (VALUES (1, 2)) AS x ({a}, {b});"], false),
        ["OPENXML columns"] = ([492], ["DECLARE @h int; SELECT 1 AS v FROM OPENXML(@h, N'/r') WITH ({a} int '@x', {b} int '@y') AS x;"], false),
        ["columns SELECT INTO makes in a temporary table"] = ([2705], ["SELECT 1 AS {a}, 2 AS {b} INTO #t;"], true),
        ["columns of a table variable"] = ([2705], ["DECLARE @t TABLE ({a} int, {b} int);"], true),
        ["variables"] = ([134], ["DECLARE @a int, @b int;"], true),
        ["temporary tables"] = ([2714], ["CREATE TABLE {#a} (i int);", "CREATE TABLE {#b} (i int);"], true),
        ["cursors"] = ([16915], ["DECLARE {a} CURSOR LOCAL FOR SELECT 1; DECLARE {b} CURSOR LOCAL FOR SELECT 2;"], true),
        ["labels"] = ([132], ["{=a}: {=b}: SELECT 1;"], true),
    };

    /// <summary>
    /// The databases asked, with the pairs of <see cref="Spellings"/> their catalog takes for one name, in order: case, a trailing
    /// space, an accent, <c>ß</c>.
    /// </summary>
    public static TheoryData<string, string?, string> Databases => new()
    {
        { "Latin1_General_100_CI_AS", null, "case, space, ß" },
        { "Latin1_General_100_CS_AS", null, "space, ß" },
        { "Latin1_General_100_CI_AI", null, "case, space, accent, ß" },
        { "Latin1_General_100_BIN2", null, "space" },
        { "Latin1_General_100_CS_AS", Catalog, "case, space, ß" },
        { "Latin1_General_100_CI_AI", Catalog, "case, space, ß" },
    };

    /// <summary>
    /// An assembly's name is the catalog's too. It is asked of the one every database has, whose drop is refused as the system's (6560)
    /// where it is found, and as of none (15151) where it isn't.
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", null, 'y', 'ý', 6560)]
    [InlineData("Latin1_General_100_CI_AI", Catalog, 'y', 'ý', 15151)]
    [InlineData("Latin1_General_100_CS_AS", null, 'S', 's', 15151)]
    [InlineData("Latin1_General_100_CS_AS", Catalog, 'S', 's', 6560)]
    public async Task An_assembly_is_dropped_by_any_spelling_the_catalog_takes_for_its_name(string collation, string? catalogCollation, char letter, char other, int error)
    {
        await using var scratch = await server.ScratchAsync(collation, catalogCollation);
        var refused = await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync($"DROP ASSEMBLY [{"Microsoft.SqlServer.Types".Replace(letter, other)}];", TestContext.Current.CancellationToken));
        Assert.Equal(error, refused.Number);
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Each_kind_of_name_is_compared_by_the_collation_that_decides_it(string collation, string? catalogCollation, string oneName)
    {
        await using var scratch = await server.ScratchAsync(collation, catalogCollation);
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        var ofTheServer = OfTheServersCollation(await ScalarAsync(connection, "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('Collation'));"));
        var wrong = new List<string>();
        foreach (var (kinds, expected) in new[] { (OfTheCatalog, oneName), (OfTheServer, ofTheServer) })
        {
            foreach (var (kind, batches) in kinds)
                Compare(kind, expected, await AnswersAsync(connection, batches, error => error is null, wrong));
        }

        foreach (var (kind, (errors, batches, byTheServer)) in Together)
            Compare($"two {kind}", byTheServer ? ofTheServer : oneName, await AnswersAsync(connection, batches, error => error is { } number && errors.Contains(number), wrong));

        Assert.Empty(wrong);

        void Compare(string kind, string expected, string observed)
        {
            // A variable's or a label's name holds no space, so those two aren't asked with one.
            var asked = observed.Contains("not asked", StringComparison.Ordinal) ? expected.Replace("space, ", "", StringComparison.Ordinal).Replace("space", "", StringComparison.Ordinal) : expected;
            var given = observed.Replace("not asked", "", StringComparison.Ordinal);
            if (asked != given)
                wrong.Add($"{kind}: one name by {given}, not by {asked}");
        }
    }

    /// <summary>The table a function returns is refused where either collation takes two of its columns for one: the catalog's, or the server's.</summary>
    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Two_columns_of_the_table_a_function_returns_are_one_by_either_collation(string collation, string? catalogCollation, string oneName)
    {
        await using var scratch = await server.ScratchAsync(collation, catalogCollation);
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        var ofTheServer = OfTheServersCollation(await ScalarAsync(connection, "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('Collation'));"));
        var either = string.Join(", ", Differences.Where(d => $"{oneName}, {ofTheServer}".Split(", ").Contains(d)));

        Assert.Equal(either, await AnswersAsync(connection, ["CREATE FUNCTION dbo.f() RETURNS @r TABLE ({a} int, {b} int) AS BEGIN RETURN END;"], error => error == 2705, []));
    }

    [Theory]
    // A window's name is never matched by ß for ss, though two windows of those names are refused as one (16211, above); nor, under a
    // binary collation, by a trailing space.
    [InlineData("Latin1_General_100_CI_AS", "case, space")]
    [InlineData("Latin1_General_100_CS_AS", "space")]
    [InlineData("Latin1_General_100_CI_AI", "case, space, accent")]
    [InlineData("Latin1_General_100_BIN2", "")]
    public async Task A_window_is_found_by_fewer_spellings_than_two_are_refused_by(string collation, string oneName)
    {
        await using var scratch = await server.ScratchAsync(collation);
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(oneName, await AnswersAsync(connection, Window, error => error is null, []));
    }

    /// <summary>
    /// <c>OPENJSON</c> is the one relation that gives two columns of one name. Read by the second's name, it gives the first's value, an
    /// <c>int</c>, where the catalog's collation takes the two for one, and the second's elsewhere.
    /// </summary>
    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Openjson_gives_two_columns_of_one_name_and_a_name_reads_the_first(string collation, string? catalogCollation, string oneName)
    {
        await using var scratch = await server.ScratchAsync(collation, catalogCollation);
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        var one = new List<string>();
        foreach (var (i, name) in Differences.Index())
        {
            var (first, second) = Spellings[i];
            var from = $"FROM OPENJSON(N'{{\"x\":1,\"y\":\"text\"}}') WITH ([{first}] int '$.x', [{second}] nvarchar(9) '$.y') AS r";

            // Both are given, whatever their names: in the types they declare.
            Assert.Equal("int,nvarchar(9)", await ScalarAsync(connection, $"SELECT STRING_AGG(system_type_name, ',') WITHIN GROUP (ORDER BY column_ordinal) FROM sys.dm_exec_describe_first_result_set(N'{$"SELECT * {from}".Replace("'", "''", StringComparison.Ordinal)}', NULL, 0);"));
            Assert.Equal("int", await ScalarAsync(connection, $"SELECT CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY(CONVERT(sql_variant, r.[{first}]), 'BaseType')) {from};"));
            if (await ScalarAsync(connection, $"SELECT CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY(CONVERT(sql_variant, r.[{second}]), 'BaseType')) {from};") == "int")
                one.Add(name);
        }

        Assert.Equal(oneName, string.Join(", ", one));
    }

    /// <summary>The pairs of <see cref="Spellings"/> a server that ignores case and heeds accents takes for one name; any other is passed over.</summary>
    private static string OfTheServersCollation(string collation)
    {
        Assert.SkipUnless(collation.Contains("_CI_AS", StringComparison.Ordinal), $"The server's collation is {collation}, whose answers this test doesn't know.");
        return "case, space, ß";
    }

    /// <summary>
    /// The pairs of <see cref="Spellings"/> <paramref name="one"/> says are one name, given the error the batches end with (null for
    /// none), and <c>not asked</c> where a name can't hold a space.
    /// </summary>
    private static async Task<string> AnswersAsync(DbConnection connection, string[] batches, Func<int?, bool> one, List<string> unexpected)
    {
        var bare = batches.Any(b => b.Contains("@a", StringComparison.Ordinal) || b.Contains("{=a}", StringComparison.Ordinal));
        var found = new List<string>();
        foreach (var (i, name) in Differences.Index())
        {
            var (first, second) = Spellings[i];
            if (bare && name == "space")
                continue;
            var error = await ErrorAsync(connection, [.. batches.Select(b => Filled(b, first, second))]);
            if (one(error))
                found.Add(name);
            // The first spelling alone runs, so an error is the second's.
            if (name == "case" && await ErrorAsync(connection, [.. batches.Select(b => Filled(b, first, first))]) is { } own && !one(own))
                unexpected.Add($"{string.Join(" ", batches)}: error {own.ToString(CultureInfo.InvariantCulture)} for one spelling");
        }

        return string.Join(", ", found) + (bare ? "not asked" : "");
    }

    private static string Filled(string batch, string first, string second) => batch
        .Replace("{a}", $"[{first}]", StringComparison.Ordinal).Replace("{b}", $"[{second}]", StringComparison.Ordinal)
        .Replace("{#a}", $"[#{first}]", StringComparison.Ordinal).Replace("{#b}", $"[#{second}]", StringComparison.Ordinal)
        .Replace("@a", $"@{first}", StringComparison.Ordinal).Replace("@b", $"@{second}", StringComparison.Ordinal)
        .Replace("{=a}", first, StringComparison.Ordinal).Replace("{=b}", second, StringComparison.Ordinal);

    /// <summary>The first error of the batches, or null when each runs; whatever they made is gone after.</summary>
    private static async Task<int?> ErrorAsync(DbConnection connection, string[] batches)
    {
        // A type can't be used in the transaction that creates it, so those are dropped by name.
        var types = batches.Any(b => b.Contains("CREATE TYPE", StringComparison.Ordinal));
        if (!types)
            await ExecuteAsync(connection, "SET XACT_ABORT OFF; BEGIN TRAN;");
        try
        {
            foreach (var batch in batches)
                await ExecuteAsync(connection, batch);
            return null;
        }
        catch (SqlException error)
        {
            return error.Errors[0].Number;
        }
        finally
        {
            await ExecuteAsync(connection, types
                ? "DECLARE @drop nvarchar(max) = N''; SELECT @drop += N'DROP TYPE dbo.' + QUOTENAME(name) + N';' FROM sys.types WHERE is_user_defined = 1; EXEC (@drop);"
                : "IF @@TRANCOUNT > 0 ROLLBACK;");
        }
    }

    private static async Task ExecuteAsync(DbConnection connection, string batch)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // An observation test's own batches.
        command.CommandText = batch;
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        do
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
            }
        }
        while (await reader.NextResultAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<string> ScalarAsync(DbConnection connection, string query)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // An observation test's own query.
        command.CommandText = query;
#pragma warning restore CA2100
        return Assert.IsType<string>(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }
}
