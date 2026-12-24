using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What the statements around a <c>CREATE TABLE</c>, in its batch and in its script, leave of the table: which a script's reader follows
/// (<c>ScriptCreations</c>), so that HAR2109 is given of a module only where the tables it reads are there.
/// </summary>
public class RefusedScriptObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_script_leaves_its_table_there_or_not_as_listed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var wrong = new List<string>();
        foreach (var form in ScriptForms.All)
        {
            await RunAsync(scratch, form.Batches, token);
            if (await IsThereAsync(scratch, token) != form.IsThere)
                wrong.Add($"{(form.IsThere ? "not there" : "there")}: {form}");
            await RunAsync(scratch, [Clear], token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    [Fact]
    public async Task A_guard_that_holds_stops_a_procedure_with_its_table_unless_it_is_turned_off_again()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var wrong = new List<string>();
        foreach (var (isProcedureAlone, batches) in ScriptForms.Guarded)
        {
            await RunAsync(scratch, batches, token);
            var isAlone = await IsThereAsync(scratch, token, "dbo.r") && !await IsThereAsync(scratch, token);
            if (isAlone != isProcedureAlone)
                wrong.Add($"{(isAlone ? "alone" : "not alone")}: {string.Join(" / ", batches)}");
            await RunAsync(scratch, ["DROP PROCEDURE IF EXISTS dbo.r;", Clear], token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    [Fact]
    public async Task Each_script_leaves_its_schema_there_for_another_script_s_table_or_not_as_listed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var wrong = new List<string>();
        foreach (var form in ScriptForms.Schemas)
        {
            await RunAsync(scratch, form.Batches, token);
            await RunAsync(scratch, [ScriptForms.TableInSchema], token);
            if (await IsThereAsync(scratch, token, "zz.t") != form.IsThere)
                wrong.Add($"{(form.IsThere ? "not there" : "there")}: {form}");
            await RunAsync(scratch, ["DROP TABLE IF EXISTS zz.t;", "DROP SCHEMA IF EXISTS zz;", "DROP SCHEMA IF EXISTS yy;"], token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    /// <summary>Drops what a script made, in an order each can go in.</summary>
    private const string Clear = """
        DROP TABLE IF EXISTS dbo.t, dbo.t2, dbo.u;
        IF OBJECT_ID('other.t') IS NOT NULL DROP TABLE other.t;
        DROP SCHEMA IF EXISTS other;
        DROP TABLE IF EXISTS dbo.q, dbo.q2;
        DROP FUNCTION IF EXISTS dbo.late, dbo.early, dbo.f;
        DROP SEQUENCE IF EXISTS dbo.late, dbo.s, dbo.u;
        DROP TYPE IF EXISTS dbo.late;
        DROP TYPE IF EXISTS dbo.early;
        DROP TYPE IF EXISTS dbo.a;
        DROP TYPE IF EXISTS dbo.u;
        DROP VIEW IF EXISTS dbo.ck;
        DROP TABLE IF EXISTS dbo.ck;
        DROP DEFAULT IF EXISTS dbo.ck;
        DROP RULE IF EXISTS dbo.ck;
        IF OBJECT_ID('dbo.ck', 'SQ') IS NOT NULL DROP QUEUE dbo.ck;
        """;

    private static async Task<bool> IsThereAsync(ScratchDatabase scratch, CancellationToken token, string name = "dbo.t")
    {
        await using var session = await scratch.SessionAsync(token);
        await using var ask = session.Command($"SELECT IIF(OBJECT_ID('{name}') IS NULL, 0, 1);");
        return await ask.ExecuteScalarAsync(token) is 1;
    }

    /// <summary>Runs batches in a session of their own, whatever comes of each: a script goes on after one that fails.</summary>
    private static async Task RunAsync(ScratchDatabase scratch, IReadOnlyList<string> batches, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in batches)
        {
            await using var command = session.Command(batch);
            try
            {
                await command.ExecuteNonQueryAsync(token);
            }
            catch (SqlException)
            {
            }
        }
    }
}
