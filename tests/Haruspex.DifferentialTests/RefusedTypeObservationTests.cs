using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which alias types, table types and sequences SQL Server creates, and what it then does with a table and a procedure over one: refuses the
/// table where the type or sequence isn't there, and so creates a procedure with an error of its own. haruspex says that procedure cannot be
/// created only where it is surely right of the type or sequence too (HAR2109), whose rule is <c>SurelyCreatedType</c>.
/// </summary>
public class RefusedTypeObservationTests(SqlServerFixture server)
{
    private const string ItsOwnError = "8155";

    public static TheoryData<int> Levels => [100, 160, 170];

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task Each_form_of_type_and_sequence_is_created_or_refused_as_listed_and_what_is_over_it_accordingly(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        var wrong = new List<string>();
        foreach (var form in TypeForms.All.Where(f => f.Before.All(server.HasAllIn)))
        {
            await RunAsync(session, "BEGIN TRANSACTION;", token);
            foreach (var before in form.Before)
                Assert.Null(await RunAsync(session, before, token));
            var refused = await RunAsync(session, form.Sql, token);
            if (!server.HasAllIn(form.Sql))
            {
                // Refused for what 2022 lacks, or for what is wrong with it. haruspex names the error for an alias of json or vector on both.
                if (refused is null || (form.Refused is 13657 or 42212 && refused != "222"))
                    wrong.Add($"{form}: {refused ?? "created"}");
                await RunAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;", token);
                continue;
            }

            if (refused != form.Refused?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{form}: {refused ?? "created"}, not {form.Refused?.ToString(CultureInfo.InvariantCulture) ?? "created"}");

            await RunAsync(session, "IF @@TRANCOUNT = 0 BEGIN TRANSACTION;", token);

            // The name of a form refused for its name is there all the same, so what is over it is created.
            if (form.Refused is not (219 or 2714))
            {
                var (table, procedure) = TypeForms.Over(form.Sql);
                if (table is not null && (await RunAsync(session, table, token) is null) != (form.Refused is null))
                    wrong.Add($"a table over {form}");
                var module = await RunAsync(session, procedure, token);
                if (module != (form.Refused is null ? ItsOwnError : table is null ? "2715" : null))
                    wrong.Add($"a procedure over {form}: {module ?? "created"}");
            }

            await RunAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>What each version says of an alias of <c>vector</c>, however it is written. 2022 doesn't have the type.</summary>
    [Fact]
    public async Task An_alias_of_vector_is_refused_with_the_error_of_each_version()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        var isThere = server.Has(ServerFeature.VectorType);
        string[] types = ["vector(3)", "vector(3, float32)", "vector(3, float16)", "vector(1999)"];
        string?[] expected = isThere ? ["42212", "42212", "195", "2717"] : ["222", "102", "102", "222"];

        async Task<string?[]> Errors()
        {
            var given = new List<string?>();
            foreach (var type in types)
                given.Add(await RunAsync(session, $"CREATE TYPE dbo.t FROM {type};", token));
            return [.. given];
        }

        Assert.Equal(expected, await Errors());

        // The project's own type of the name, which 2025 refuses to make, changes nothing.
        Assert.Equal(isThere ? "219" : null, await RunAsync(session, "CREATE TYPE dbo.vector FROM nvarchar(40);", token));
        Assert.Equal(expected, await Errors());
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task A_module_that_names_a_refused_type_is_refused_where_haruspex_says_so(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        Assert.Equal([null, "131", "2705", "8110", null], [await RunAsync(session, RefusedTypeUses.Before[0], token), await RunAsync(session, RefusedTypeUses.Before[1], token), await RunAsync(session, RefusedTypeUses.Before[2], token), await RunAsync(session, RefusedTypeUses.Before[3], token), await RunAsync(session, RefusedTypeUses.Before[4], token)]);
        var wrong = new List<string>();

        // TRY_CONVERT is there from 110.
        foreach (var use in RefusedTypeUses.All.Where(u => level > 100 || !u.Sql.Contains("TRY_CONVERT", StringComparison.Ordinal)))
        {
            await RunAsync(session, "BEGIN TRANSACTION;", token);
            var error = await RunAsync(session, use.Sql, token);
            if (error != use.Error?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{use.Sql}: {error ?? "created"}");
            await RunAsync(session, "IF @@TRANCOUNT > 0 ROLLBACK;", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task What_is_in_a_schema_that_is_not_there_is_refused_for_that_or_for_what_is_found_before_it(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var isThere in new[] { false, true })
        {
            if (isThere)
                Assert.Null(await RunAsync(session, "CREATE SCHEMA gone", token));
            foreach (var (sql, own, isBefore) in SchemaFaults.All)
            {
                var given = await RunAsync(session, sql, token);
                Assert.Equal($"{sql}: {(!server.HasAllIn(sql) && given is not null ? given : isThere || isBefore ? own : 2760)}", $"{sql}: {given}");
            }
        }
    }

    /// <summary>
    /// Every type and sequence haruspex takes as created is, among as many made at random as there are tables, and from the same seed
    /// (<see cref="RefusedTableObservationTests"/>).
    /// </summary>
    [Fact]
    public async Task Every_type_and_sequence_made_at_random_that_haruspex_is_sure_of_is_created()
    {
        var token = TestContext.Current.CancellationToken;
        var (count, seed) = (RefusedTableObservationTests.Setting("HARUSPEX_TABLES_COUNT", 300), RefusedTableObservationTests.Setting("HARUSPEX_TABLES_SEED", 236));
        var maker = new RandomTypes(new Random(seed));
        List<string> made = [.. Enumerable.Range(0, count).Select(_ => maker.Next())];
        var (sure, warned) = Said(made);

        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var before in RandomTypes.Before)
            Assert.Null(await RunAsync(session, before, token));
        var holes = new List<string>();
        var (created, both) = (0, 0);
        for (var i = 0; i < made.Count; i++)
        {
            var refused = await RunAsync(session, made[i], token);
            if (!server.HasAllIn(made[i]))
            {
                if (refused is null)
                    holes.Add($"created: {made[i]}");
                continue;
            }

            created += refused is null ? 1 : 0;
            both += refused is null && sure.ContainsKey(i) ? 1 : 0;
            if (refused is not null && sure.ContainsKey(i))
                holes.Add($"{refused}: {made[i]}");
            if (warned.TryGetValue(i, out var said) && !RefusalsSaid.IsRight(made[i], said, refused))
                holes.Add($"{refused ?? "created"}, not {said}: {made[i]}");
        }

        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"seed {seed}: {count} types and sequences, {created} created, {both} of them surely, and {warned.Count} said to be refused"));
        Assert.True(holes.Count == 0, string.Create(CultureInfo.InvariantCulture, $"seed {seed}, {holes.Count} of {sure.Count}:\n") + string.Join("\n", holes));
        Assert.True(both * 2 > created, string.Create(CultureInfo.InvariantCulture, $"sure of {both} of the {created} created"));
    }

    /// <summary>The places of the types and sequences haruspex takes as created, and of those it says are refused, with the error. The first by the procedures over them it warns of (<see cref="TypeForms.Over"/>).</summary>
    private static (Dictionary<int, string> Created, Dictionary<int, string> Refused) Said(List<string> made)
    {
        using var dir = new TempDirectory();
        var over = made.Select((sql, i) => TypeForms.Over(sql, i.ToString(CultureInfo.InvariantCulture))).ToList();
        dir.File("types.sql", string.Join("\nGO\n", [.. RandomTypes.Before, .. made, .. over.Select(o => o.Table).OfType<string>(), .. over.Select(o => o.Procedure)]));
        var project = SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS", compatibilityLevel: 170);
        Assert.Empty(project.Diagnostics);
        return (RefusalsSaid.Of(project, 'r'), RefusalsSaid.Of(project, 't'));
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
