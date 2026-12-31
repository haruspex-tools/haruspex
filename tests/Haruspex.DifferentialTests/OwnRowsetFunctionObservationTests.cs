using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which function SQL Server runs for a call by the name of a built-in one that gives rows, in a database that has an object of that name: what
/// docs/decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md rests on. Each level is set in a batch of its own.
/// </summary>
public class OwnRowsetFunctionObservationTests(SqlServerFixture server) : NewDatabaseObservations(server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    /// <summary>Each of the five: its name, a call's arguments, a function's parameters that take them, and the least level that has it.</summary>
    public static TheoryData<string, string, string, int> Five { get; } = new()
    {
        { "string_split", "N'a,b', N','", "@a nvarchar(20), @b nvarchar(5)", 130 },
        { "openjson", "N'{\"a\":1}'", "@a nvarchar(20)", 130 },
        { "generate_series", "1, 2", "@a int, @b int", 160 },
        { "regexp_matches", "N'ab', N'a'", "@a nvarchar(20), @b nvarchar(5)", 170 },
        { "regexp_split_to_table", "N'a,b', N','", "@a nvarchar(20), @b nvarchar(5)", 170 },
    };

    /// <summary>A function whose one column is named <c>mine</c>, and whose one row says which schema's it is.</summary>
    private static string Own(string schema, string name, string parameters) => $"CREATE FUNCTION {schema}.{name}({parameters}) RETURNS TABLE AS RETURN SELECT N'{schema}' AS mine;";

    /// <summary>What running <paramref name="batch"/> gives: the first result's first column's name and its first value, <c>! n</c> for an error, nothing where there is no row.</summary>
    private static async Task<string> First(DatabaseSession session, string batch)
    {
        var token = TestContext.Current.CancellationToken;
        await using var command = session.Command(batch);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            return await reader.ReadAsync(token) ? $"{reader.GetName(0)} {Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)}" : "";
        }
        catch (SqlException error)
        {
            return string.Create(CultureInfo.InvariantCulture, $"! {error.Number}");
        }
    }

    /// <summary>What <paramref name="run"/> gives in a new database at <paramref name="level"/> with <paramref name="setup"/>'s objects, or the first error of making one.</summary>
    private async Task<string> At(int level, IEnumerable<string> setup, string run, string collation = Collation)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync(collation);
        await scratch.ExecuteAsync(AtLevel(level), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in setup)
        {
            if (await Executed(session, batch, token) is { } refused)
                return $"create {refused}";
        }

        return await First(session, run);
    }

    [Theory]
    [MemberData(nameof(Five))]
    public async Task Below_its_level_the_project_s_function_runs_and_from_it_the_built_in(string name, string arguments, string parameters, int from)
    {
        string[] setup = [Own("dbo", name, parameters), $"CREATE PROCEDURE dbo.p AS SELECT * FROM {name}({arguments}) AS x;"];

        Assert.Equal("mine dbo", await At(from - 10, setup, "EXEC dbo.p;"));
        Assert.DoesNotContain("mine", await At(from, setup, "EXEC dbo.p;"), StringComparison.Ordinal);
        Assert.DoesNotContain("!", await At(from, setup, "EXEC dbo.p;"), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Five))]
    public async Task A_write_s_direct_target_is_the_project_s_function_at_every_level(string name, string arguments, string parameters, int from)
    {
        string[] setup =
        [
            "CREATE TABLE dbo.t (id int NOT NULL, mine nvarchar(20) NULL); INSERT INTO dbo.t VALUES (1, N'old');",
            $"CREATE FUNCTION dbo.{name}({parameters}) RETURNS TABLE AS RETURN SELECT id, mine FROM dbo.t;",
        ];
        var call = $"{name}({arguments})";
        foreach (var level in Server.Levels(from - 10, from))
        {
            async Task<string> After(string write) => await At(level, [.. setup, write], "SELECT TOP (1) mine FROM dbo.t ORDER BY id DESC;");

            Assert.Equal("", await After($"DELETE FROM {call};"));
            Assert.Equal("mine new", await After($"UPDATE {call} SET mine = N'new';"));
            Assert.Equal("mine new", await After($"INSERT INTO {call} (id, mine) VALUES (2, N'new');"));
            Assert.Equal("mine new", await After($"MERGE INTO {call} AS m USING (SELECT 1 AS id) AS s ON m.id = s.id WHEN MATCHED THEN UPDATE SET mine = N'new';"));
        }
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int) RETURNS TABLE AS RETURN SELECT N'one' AS mine;", "create ! 8144")]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int, @c int = 1) RETURNS TABLE AS RETURN SELECT N'three' AS mine;", "create ! 313")]
    [InlineData("CREATE TABLE dbo.generate_series (mine int);", "create ! 215")]
    [InlineData("CREATE VIEW dbo.generate_series AS SELECT 1 AS mine;", "create ! 215")]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS int AS BEGIN RETURN 1; END;", "! 208")]
    [InlineData("CREATE PROCEDURE dbo.generate_series @a int, @b int AS RETURN;", "! 208")]
    [InlineData("CREATE SYNONYM dbo.generate_series FOR dbo.steps;", "mine steps")]
    [InlineData("CREATE SYNONYM dbo.generate_series FOR dbo.nowhere;", "! 5313")]
    [InlineData("CREATE FUNCTION dbo.generate_series(@a int, @b int) RETURNS @r TABLE (mine nvarchar(9)) AS BEGIN INSERT INTO @r VALUES (N'multi'); RETURN; END;", "mine multi")]
    [InlineData("SELECT 1 AS nothing;", "! 208")]
    public async Task Below_its_level_each_kind_of_object_the_name_finds_runs_or_is_an_error(string made, string expected)
    {
        string[] setup = ["CREATE FUNCTION dbo.steps(@a int, @b int) RETURNS TABLE AS RETURN SELECT N'steps' AS mine;", made, "CREATE PROCEDURE dbo.p AS SELECT * FROM generate_series(1, 2) AS x;"];

        Assert.Equal(expected, await At(150, setup, "EXEC dbo.p;"));
        Assert.Equal("value 1", await At(160, setup, "EXEC dbo.p;"));
    }

    [Theory]
    // The module's own schema and then dbo, and so never sales from dbo.
    [InlineData("dbo", "sales", "! 208")]
    [InlineData("dbo", "dbo,sales", "mine dbo")]
    [InlineData("sales", "sales", "mine sales")]
    [InlineData("sales", "dbo", "mine dbo")]
    [InlineData("sales", "dbo,sales", "mine sales")]
    public async Task Below_its_level_the_name_is_looked_for_as_any_other_is(string module, string schemas, string expected)
    {
        string[] setup = ["CREATE SCHEMA sales;", .. schemas.Split(',').Select(s => Own(s, "string_split", "@a nvarchar(20), @b nvarchar(5)")), $"CREATE PROCEDURE {module}.p AS SELECT * FROM string_split(N'a', N',') AS x;"];

        Assert.Equal(expected, await At(120, setup, $"EXEC {module}.p;"));
    }

    [Fact]
    public async Task In_sql_that_is_in_no_module_the_caller_s_schema_and_then_dbo_are_looked_in()
    {
        const string Query = "SELECT * FROM string_split(N'a', N',') AS x;";
        string[] setup =
        [
            "CREATE SCHEMA sales;", "CREATE USER seller WITHOUT LOGIN WITH DEFAULT_SCHEMA = sales;", "GRANT SELECT TO seller;",
            Own("sales", "string_split", "@a nvarchar(20), @b nvarchar(5)"),
        ];

        Assert.Equal("mine sales", await At(120, setup, $"EXECUTE AS USER = 'seller'; {Query} REVERT;"));
        Assert.Equal("! 208", await At(120, setup, Query));
    }

    [Fact]
    public async Task The_database_s_collation_compares_the_name()
    {
        string[] setup = [Own("dbo", "string_split", "@a nvarchar(20), @b nvarchar(5)")];
        const string Query = "SELECT * FROM STRING_SPLIT(N'a', N',') AS x;";

        Assert.Equal("mine dbo", await At(120, setup, Query));
        Assert.Equal("! 208", await At(120, setup, Query, "Latin1_General_100_CS_AS"));
    }

    [Theory]
    [InlineData("SELECT * FROM [string_split](N'a', N',') AS x;", 120, "mine dbo")]
    [InlineData("SELECT * FROM [string_split](N'a', N',') AS x;", 130, "value a")]
    [InlineData("SELECT * FROM [openjson](N'[7]') AS x;", 120, "mine dbo")]
    [InlineData("SELECT * FROM [openjson](N'[7]') AS x;", 130, "mine dbo")]
    [InlineData("SELECT * FROM dbo.openjson(N'[7]') AS x;", 120, "mine dbo")]
    [InlineData("SELECT * FROM dbo.openjson(N'[7]') AS x;", 130, "! 102")]
    [InlineData("SELECT * FROM dbo.[openjson](N'[7]') AS x;", 130, "mine dbo")]
    [InlineData("SELECT * FROM openjson(N'{\"a\":1}') WITH (a int) AS x;", 120, "! 319")]
    [InlineData("SELECT * FROM openjson(N'{\"a\":1}') WITH (a int) AS x;", 130, "a 1")]
    public async Task Brackets_a_schema_and_a_with_clause_decide_whether_the_name_is_an_ordinary_one(string query, int level, string expected) =>
        Assert.Equal(expected, await At(level, [Own("dbo", "string_split", "@a nvarchar(20), @b nvarchar(5)"), Own("dbo", "openjson", "@a nvarchar(20)")], query));

    /// <summary>The level of the database a view is in decides what its call runs, not the level of the one that reads the view.</summary>
    [Theory]
    [InlineData(120, "string_split", true)]
    [InlineData(120, "dbo.string_split", true)]
    [InlineData(170, "string_split", false)]
    public async Task A_view_of_another_database_is_read_by_that_database_s_level(int level, string called, bool isLost)
    {
        var token = TestContext.Current.CancellationToken;
        var top = await Server.TopLevelAsync();
        await using var other = await Server.ScratchAsync(Collation);
        await other.ExecuteAsync(AtLevel(Math.Min(level, top)), token);
        await using (var there = await other.SessionAsync(token))
        {
            // The one row the function reads is lost to UNPIVOT, since its value is NULL.
            Assert.Null(await Executed(there, "CREATE FUNCTION dbo.string_split(@a nvarchar(50), @b nvarchar(5)) RETURNS TABLE AS RETURN SELECT u.v AS value FROM (SELECT CAST(NULL AS nvarchar(50)) AS k) AS d UNPIVOT (v FOR n IN (k)) AS u;", token));
            Assert.Null(await Executed(there, $"CREATE VIEW dbo.crane AS SELECT s.value FROM {called}(N'a', N',') AS s;", token));
        }

        var condition = $"CASE WHEN (SELECT TOP (1) v.value FROM [{other.Name}].dbo.crane AS v) IS NULL THEN 1 ELSE 2 END";
        Assert.Equal(isLost ? "x " : "x 2", await At(top, [], $"DECLARE @x int; SET @x = {condition}; SELECT @x AS x;"));
        Assert.Equal(isLost ? "" : "y 2", await At(top, [], $"SELECT {condition} AS y;"));
    }
}
