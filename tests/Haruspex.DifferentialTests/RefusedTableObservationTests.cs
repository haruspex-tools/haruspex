using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which tables SQL Server creates, and what it then does with a module over one that has an error of its own: refuses it for that error
/// over a table that is there, and creates it over one that isn't. haruspex says a module cannot be created only over a table it is
/// surely right of (HAR2109), whose rule is <c>SurelyCreatedTable</c>.
/// </summary>
public class RefusedTableObservationTests(SqlServerFixture server)
{
    private const string ItsOwnError = "8155";

    /// <summary>A number an environment variable sets, or another where it doesn't.</summary>
    internal static int Setting(string name, int otherwise) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : otherwise;

    public static TheoryData<int> Levels => [100, 160, 170];

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task Each_form_of_table_is_created_or_refused_as_listed_and_a_procedure_over_it_accordingly(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var form in TableForms.All.Where(f => f.Before.All(server.HasAllIn)))
        {
            // Rolled back, so that each form finds an empty database. A memory-optimised table is refused in a transaction for that (12331).
            if (!form.Sql.Contains("MEMORY_OPTIMIZED", StringComparison.Ordinal))
                await RunAsync(session, "BEGIN TRANSACTION;", token);
            foreach (var before in form.Before)
                Assert.Null(await RunAsync(session, before, token));
            var refused = await RunAsync(session, form.Sql, token);
            if (!server.HasAllIn(form.Sql))
            {
                // Refused for what 2022 lacks, or for what is wrong with it.
                if (refused is null)
                    wrong.Add($"{form}: created");
                await RunAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;", token);
                continue;
            }

            // NOT ENFORCED is refused as such on 2025, and on 2022 as a fault of syntax.
            if (refused != form.Refused?.ToString(CultureInfo.InvariantCulture) && !(form.Refused == 40514 && server.Version == ServerVersion.V2022 && refused is "102" or "156"))
                wrong.Add($"{form}: {refused ?? "created"}, not {form.Refused?.ToString(CultureInfo.InvariantCulture) ?? "created"}");

            await RunAsync(session, "IF @@TRANCOUNT = 0 BEGIN TRANSACTION;", token);
            var module = await RunAsync(session, $"CREATE PROCEDURE dbo.p AS SELECT 5 AS z FROM {form.Table} AS q CROSS JOIN (SELECT 1) AS d;", token);
            if (module != (form.Refused is null ? ItsOwnError : null))
                wrong.Add($"a procedure over {form}: {module ?? "created"}");
            await RunAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task Of_two_faults_of_a_table_the_server_reports_the_one_listed_and_each_refuses_what_holds_it(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in TableFaults.Before.Where(server.HasAllIn))
            Assert.Null(await RunAsync(session, before, token));
        List<(int? Error, string Sql)> cases =
        [
            .. TableFaults.All.Select(f => ((int?)f.Error, TableFaults.Table("dbo.t", 0, f))),
            .. TableFaults.Pairs.Select(p => ((int?)TableFaults.Reported(p.First, p.Second).Error, TableFaults.Table("dbo.t", 0, p.First, p.Second))),
            .. TableFaults.All.Where(f => f is { IsOfAnyTable: true, IsUnsaid: false }).SelectMany(f => TableFaults.Held(f, "dbo.t")),
        ];
        var wrong = new List<string>();
        foreach (var (error, sql) in cases)
        {
            var given = await RunAsync(session, sql, token);
            // The columns of a temporary table a procedure makes are looked at when it runs, a type 2022 lacks among them.
            if (server.HasAllIn(sql) ? given != error?.ToString(CultureInfo.InvariantCulture) : given is null && !sql.Contains('#', StringComparison.Ordinal))
                wrong.Add($"{sql}: {given ?? "created"}, not {error}");
            if (given is null)
                await RunAsync(session, $"DROP {sql.Split(' ')[1]} dbo.t;", token);
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {cases.Count}\n{string.Join("\n", wrong)}");
    }

    /// <summary>
    /// Every table haruspex takes as created is, among tables made at random: <c>HARUSPEX_TABLES_COUNT</c> of them (300 when unset) from
    /// the seed <c>HARUSPEX_TABLES_SEED</c> (236 when unset). One it takes as created and the server refuses is a hole in its list.
    /// </summary>
    [Fact]
    public Task Every_table_made_at_random_that_haruspex_is_sure_of_is_created() => AssertCreatedAsync(random => new RandomTables(random).Next, RandomTables.Before);

    /// <summary>So is every table with a computed column, <c>CHECK</c> or <c>DEFAULT</c> made at random (<see cref="RandomExpressions"/>), as many and from the same seed.</summary>
    [Fact]
    public Task Every_table_haruspex_is_sure_of_with_an_expression_made_at_random_is_created() => AssertCreatedAsync(random => new RandomExpressions(random).Next, RandomExpressions.Before);

    private async Task AssertCreatedAsync(Func<Random, Func<string>> maker, IReadOnlyList<string> definitions)
    {
        var token = TestContext.Current.CancellationToken;
        var (count, seed) = (Setting("HARUSPEX_TABLES_COUNT", 300), Setting("HARUSPEX_TABLES_SEED", 236));
        var next = maker(new Random(seed));
        await server.RequireAsync();
        List<string> tables = [.. Enumerable.Range(0, count).Select(_ => server.WithTypesItHas(next()))];
        var (sure, warned) = Said([.. definitions.Select(server.WithTypesItHas)], tables);

        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in definitions.Select(server.WithTypesItHas))
            Assert.Null(await RunAsync(session, before, token));
        var holes = new List<string>();
        var (created, both) = (0, 0);
        for (var i = 0; i < tables.Count; i++)
        {
            var refused = await RunAsync(session, tables[i], token);
            if (!server.CanRead(tables[i], RandomExpressions.NewerColumns))
            {
                if (refused is null)
                    holes.Add($"created: {tables[i]}");
                continue;
            }

            created += refused is null ? 1 : 0;
            both += refused is null && sure.ContainsKey(i) ? 1 : 0;
            if (refused is not null && sure.ContainsKey(i))
                holes.Add($"{refused}: {tables[i]}");
            if (warned.TryGetValue(i, out var said) && !RefusalsSaid.IsRight(tables[i], said, refused))
                holes.Add($"{refused ?? "created"}, not {said}: {tables[i]}");
        }

        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"seed {seed}: {count} tables, {created} created, {both} of them surely, and {warned.Count} said to be refused"));
        Assert.True(holes.Count == 0, string.Create(CultureInfo.InvariantCulture, $"seed {seed}, {holes.Count} of {sure.Count}:\n") + string.Join("\n", holes));

        // Were it sure of few, this would say little.
        Assert.True(both * 2 > created, string.Create(CultureInfo.InvariantCulture, $"sure of {both} of the {created} created"));
    }

    /// <summary>The places of the tables haruspex takes as created, and of those it says are refused, with the error. One is taken as created where it warns of a procedure over it that has an error of its own.</summary>
    private static (Dictionary<int, string> Created, Dictionary<int, string> Refused) Said(IReadOnlyList<string> definitions, List<string> tables)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", string.Join("\nGO\n", [.. definitions, .. tables]));
        dir.File("procedures.sql", string.Join("\nGO\n", tables.Select((_, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS SELECT 5 AS z FROM dbo.t{i} AS q CROSS JOIN (SELECT 1) AS d;"))));
        var project = SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS", compatibilityLevel: 170);
        Assert.Empty(project.Diagnostics);
        return (RefusalsSaid.Of(project, 'p'), RefusalsSaid.Of(project, 't'));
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
}
