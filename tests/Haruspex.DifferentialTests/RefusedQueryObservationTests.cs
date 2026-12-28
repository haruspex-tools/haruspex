using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which views and functions SQL Server creates, and what it then does with a procedure over one that has an error of its own: refuses it for that error where the
/// view is there, and creates it where it isn't. haruspex says a module cannot be created only over a view it is surely right of (HAR2109), whose rule is
/// <c>AcceptedQueries</c>.
/// </summary>
public class RefusedQueryObservationTests(SqlServerFixture server)
{
    private const string ItsOwnError = "8155";

    public static TheoryData<int> Levels => [100, 160, 170];

    [Theory]
    [InlineData(32, false, "8155")]
    [InlineData(33, false, "217")]
    [InlineData(32, true, "8155")]
    [InlineData(33, true, "217")]
    public async Task A_procedure_over_views_too_deep_in_each_other_is_refused_for_that(int depth, bool withFunctions, string error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        var (definitions, last) = ModuleForms.Chain(depth, withFunctions);
        foreach (var definition in definitions)
            Assert.Null(await RunAsync(session, definition, token));

        Assert.Equal(error, await RunAsync(session, $"CREATE PROCEDURE dbo.p AS SELECT 5 AS z FROM {last} AS q CROSS JOIN (SELECT 1) AS d", token));
    }

    [Theory]
    [InlineData(170, "156")]
    [InlineData(160, null)]
    [InlineData(100, null)]
    public async Task A_name_that_is_a_keyword_at_170_is_none_without_brackets(int level, string? error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        string[] statements =
        [
            "CREATE VIEW dbo.a AS SELECT 1 AS regexp_like",
            "CREATE VIEW dbo.b AS SELECT 1 AS k FROM (SELECT 1 AS a) AS regexp_like",
            "CREATE VIEW dbo.c AS WITH regexp_like AS (SELECT 1 AS a) SELECT 1 AS k",
            "CREATE VIEW dbo.d (regexp_like) AS SELECT 1 AS k",
            "CREATE TABLE dbo.e (regexp_like int)",
            "CREATE TABLE dbo.f (a int CONSTRAINT regexp_like CHECK (a > 1))",
        ];
        foreach (var statement in statements)
        {
            Assert.Equal(error, await RunAsync(session, statement, token));
            var quoted = await RunAsync(session, statement.Replace("dbo.", "dbo.q", StringComparison.Ordinal).Replace("regexp_like", "[regexp_like]", StringComparison.Ordinal), token);
            Assert.True(quoted is null || (error is null && quoted == "2714"), statement);
        }
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task Each_form_of_view_and_function_is_created_or_refused_as_listed_and_a_procedure_over_it_accordingly(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in ModuleForms.Before)
            Assert.Null(await RunAsync(session, before, token));
        var wrong = new List<string>();
        foreach (var form in ModuleForms.All)
        {
            var refused = await RunAsync(session, form.Sql, token);
            if (refused != form.Refused?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{form}: {refused ?? "created"}, not {form.Refused?.ToString(CultureInfo.InvariantCulture) ?? "created"}");
            var module = await RunAsync(session, form.Reader, token);
            if (module != (form.Refused is null ? ItsOwnError : null) && !form.Sql.Contains("VIEW dbo.pr", StringComparison.Ordinal))
                wrong.Add($"a procedure over {form}: {module ?? "created"}");
            await RunAsync(session, "DROP PROCEDURE IF EXISTS dbo.p; DROP VIEW IF EXISTS dbo.v; DROP FUNCTION IF EXISTS dbo.v;", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("Latin1_General_CS_AS")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8")]
    [InlineData("Latin1_General_100_BIN2_UTF8")]
    [InlineData("Turkish_100_CI_AI")]
    [InlineData("Japanese_BIN")]
    public async Task Views_over_strings_of_the_database_s_collation_are_created_whatever_it_is(string collation)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in ModuleForms.Before)
            Assert.Null(await RunAsync(session, before, token));
        var wrong = new List<string>();
        foreach (var form in ModuleForms.All.Where(f => f.IsSure))
        {
            if (await RunAsync(session, form.Sql, token) is { } refused)
                wrong.Add($"{form}: {refused}");
            if (await RunAsync(session, form.Reader, token) is var module && module != ItsOwnError)
                wrong.Add($"a procedure over {form}: {module ?? "created"}");
            await RunAsync(session, "DROP PROCEDURE IF EXISTS dbo.p; DROP VIEW IF EXISTS dbo.v; DROP FUNCTION IF EXISTS dbo.v;", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS k", "BEGIN TRANSACTION;", "ROLLBACK;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS k", "SET NOEXEC ON;", "SET NOEXEC OFF;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS k", "SELECT 1 AS one;", "EXEC sp_rename 'dbo.v', 'w';")]
    [InlineData("CREATE FUNCTION dbo.v() RETURNS TABLE AS RETURN SELECT 1 AS k", "BEGIN TRANSACTION;", "ROLLBACK;")]
    [InlineData("CREATE FUNCTION dbo.v() RETURNS TABLE AS RETURN SELECT 1 AS k", "SET NOEXEC ON;", "SET NOEXEC OFF;")]
    [InlineData("CREATE FUNCTION dbo.v() RETURNS TABLE AS RETURN SELECT 1 AS k", "SELECT 1 AS one;", "EXEC sp_rename 'dbo.v', 'w';")]
    public async Task A_view_or_function_is_not_there_where_its_script_may_not_leave_it(string sql, string before, string after)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in new[] { before, sql, after })
            Assert.Null(await RunAsync(session, batch, token));

        Assert.Null(await RunAsync(session, new ModuleForm(null, sql).Reader, token));
    }

    /// <summary>
    /// Every view and inline function haruspex takes as created is, among those made at random (<see cref="RandomQueries"/>): <c>HARUSPEX_QUERIES_COUNT</c> of them (400
    /// when unset) from the seed <c>HARUSPEX_QUERIES_SEED</c> (260 when unset). One it takes as created and the server refuses is a hole in its list.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task Every_view_and_function_made_at_random_that_haruspex_is_sure_of_is_created(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var (count, seed) = (RefusedTableObservationTests.Setting("HARUSPEX_QUERIES_COUNT", 400), RefusedTableObservationTests.Setting("HARUSPEX_QUERIES_SEED", 260));
#pragma warning disable CA5394 // The same seed gives the same queries, which is the point; nothing here is secret.
        var random = new RandomQueries(new Random(seed));
#pragma warning restore CA5394
        List<string> queries = [.. Enumerable.Range(0, count).Select(_ => random.Next())];
        var sure = Sure(queries, level);

        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in RandomQueries.Before)
            Assert.Null(await RunAsync(session, before, token));
        var holes = new List<string>();
        var unsure = new List<string>();
        var refusals = new List<string>();
        var (created, both) = (0, 0);
        for (var i = 0; i < queries.Count; i++)
        {
            var refused = await RunAsync(session, queries[i], token);
            if (refused is null)
            {
                created++;
                if (sure.Contains(i))
                    both++;
                else
                    unsure.Add(queries[i]);
            }
            else
            {
                refusals.Add(refused);
                if (sure.Contains(i))
                    holes.Add($"{refused}: {queries[i]}");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"seed {seed}, level {level}: {count} queries, {created} created, {both} of them surely"));
        TestContext.Current.TestOutputHelper?.WriteLine("refused: " + string.Join(", ", refusals.CountBy(r => r).OrderByDescending(r => r.Value).Select(r => $"{r.Key} ({r.Value})")));
        TestContext.Current.TestOutputHelper?.WriteLine("created, not surely:\n" + string.Join("\n", unsure.OrderBy(q => q.Length).Take(20)));
        Assert.True(holes.Count == 0, string.Create(CultureInfo.InvariantCulture, $"seed {seed}, {holes.Count} of {sure.Count}:\n") + string.Join("\n", holes.OrderBy(h => h.Length)));

        // Were it sure of few, this would say little.
        Assert.True(both * 2 > created, string.Create(CultureInfo.InvariantCulture, $"sure of {both} of the {created} created"));
    }

    /// <summary>The places of the queries haruspex takes as created: those a procedure over which, with an error of its own, it warns of.</summary>
    private static HashSet<int> Sure(List<string> queries, int level)
    {
        using var dir = new TempDirectory();
        dir.File("queries.sql", string.Join("\nGO\n", [.. RandomQueries.Before, .. queries]));
        dir.File("procedures.sql", string.Join("\nGO\n", queries.Select((q, i) =>
            string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS SELECT 5 AS z FROM dbo.q{i}{(q.StartsWith("CREATE FUNCTION", StringComparison.Ordinal) ? "(1, N'a')" : "")} AS q CROSS JOIN (SELECT 1) AS d;"))));
        var project = SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS", compatibilityLevel: level);
        Assert.Empty(project.Diagnostics.Select(d => d.ToString()).Take(3));
        return
        [
            .. project.Infer(project.Procedures).Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject && d.Message.StartsWith("dbo.p", StringComparison.Ordinal))
                .Select(d => int.Parse(d.Message["dbo.p".Length..d.Message.IndexOf(':', StringComparison.Ordinal)], CultureInfo.InvariantCulture)),
        ];
    }

    /// <summary>Runs a batch, and gives the number of its first error, or null where it has none.</summary>
    private static async Task<string?> RunAsync(DatabaseSession session, string batch, CancellationToken token)
    {
        await using var command = session.Command(batch);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return null;
        }
        catch (SqlException error)
        {
            return error.Errors[0].Number.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>What the typer says of such a call (<c>Typer.TypingOf</c>), whatever the function: with a schema before it the name may be a function of the project's.</summary>
    [Theory]
    [MemberData(nameof(Levels))]
    public async Task A_built_in_functions_name_in_brackets_or_quotes_is_refused(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        string[] calls =
        [
            "LEFT|('a', 1)", "RIGHT|('a', 1)", "COALESCE|(1, 2)", "NULLIF|(1, 2)", "CONVERT|(1, 1)", "TRY_CONVERT|(1, 1)", "CAST|(1)", "TRY_CAST|(1)", "PARSE|('a')", "TRY_PARSE|('a')", "IIF|(1, 1, 2)",
            "CURRENT_TIMESTAMP|()", "USER|()", "LEN|('a')", "COUNT|(1)", "GETDATE|()", "TRIM|('a')", "CONCAT|('a', 'b')", "no_such|(1)",
        ];
        foreach (var call in calls.Select(c => c.Split('|')))
        {
            Assert.Equal("102", await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS SELECT [{call[0]}]{call[1]} AS a", token));
            Assert.Equal("102", await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS SELECT \"{call[0]}\"{call[1]} AS a", token));
        }

        Assert.Null(await RefusedModules.FirstError(session, "CREATE PROCEDURE dbo.p AS SELECT dbo.[LEFT]('a', 1) AS a", token));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(170)]
    public async Task A_call_by_a_name_in_brackets_is_refused_for_where_it_stands(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        Assert.Null(await RefusedModules.FirstError(session, "CREATE TABLE dbo.t (a int)", token));
        Assert.Null(await RefusedModules.FirstError(session, "CREATE FUNCTION dbo.f (@a varchar(9)) RETURNS int AS BEGIN RETURN 1; END", token));
        var wrong = new List<string>();
        foreach (var (function, error) in BracketedCalls.Returned)
            Assert.Equal(error.ToString(CultureInfo.InvariantCulture), await RefusedModules.FirstError(session, function, token));
        foreach (var (query, error) in BracketedCalls.Queries)
        {
            foreach (var module in BracketedCalls.Holding(query))
            {
                var given = await RefusedModules.FirstError(session, module, token);
                if (given != error.ToString(CultureInfo.InvariantCulture))
                    wrong.Add($"{module}: {given ?? "created"}");
            }
        }

        Assert.Equal(level < 110 ? "325" : "156", await RefusedModules.FirstError(session, "CREATE PROCEDURE dbo.p AS SELECT [LEN](TRY_CONVERT(int, 1)) AS a", token));
        foreach (var (body, error) in BracketedCalls.All.Concat(BracketedCalls.Unsure))
        {
            var given = await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {body}", token);
            if (given != error?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{body}: {given ?? "created"}");
            await RefusedModules.FirstError(session, "DROP PROCEDURE IF EXISTS dbo.p", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
