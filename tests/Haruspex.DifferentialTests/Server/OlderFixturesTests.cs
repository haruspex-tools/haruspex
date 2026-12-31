using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>What SQL Server 2022 leaves out of the fixtures is what <see cref="OlderFixtures"/> says, and no more.</summary>
public class OlderFixturesTests(SqlServerFixture server)
{
    /// <summary>
    /// Each fixture that 2022 runs less of: how many procedures and runs of it each version makes. Written out, so that a fixture can't lose
    /// more of them on 2022 without a change here.
    /// </summary>
    [Fact]
    public void A_fixture_2022_runs_less_of_runs_the_procedures_counted_here()
    {
        static string Of(IEnumerable<ProcedureRun> runs) => $"{runs.Select(r => r.Procedure).Distinct(StringComparer.Ordinal).Count()} by {runs.Count()} runs";

        var counts = Runs.All.GroupBy(r => r.Fixture, StringComparer.Ordinal)
            .Select(f => (Fixture: f.Key, All: Of(f), Older: Of(f.Where(r => OlderFixtures.Runs(ServerVersion.V2022, r.Procedure)))))
            .Where(f => f.All != f.Older)
            .OrderBy(f => f.Fixture, StringComparer.Ordinal)
            .Select(f => $"{f.Fixture}: {f.All} on 2025, {f.Older} on 2022");
        Assert.Equal(
            [
                "flow: 21 by 64 runs on 2025, 18 by 57 runs on 2022",
                "folds: 4 by 8 runs on 2025, 2 by 4 runs on 2022",
                "funcs: 10 by 21 runs on 2025, 9 by 17 runs on 2022",
                "guesthouse: 6 by 18 runs on 2025, 3 by 9 runs on 2022",
                "kennel: 9 by 15 runs on 2025, 8 by 13 runs on 2022",
                "payloads: 8 by 20 runs on 2025, 0 by 0 runs on 2022",
                "trees: 6 by 22 runs on 2025, 5 by 18 runs on 2022",
            ],
            counts);
        Assert.Empty(OlderFixtures.Failing.Keys.Except(Runs.All.Select(r => r.Procedure), StringComparer.Ordinal));
        Assert.Empty(OlderFixtures.Refused.Keys.Except(Runs.Fixtures, StringComparer.Ordinal));
    }

    /// <summary>Every run of a procedure listed as one 2022 can't run gives the error listed, without the setup some of them have.</summary>
    [Fact]
    public async Task Each_procedure_listed_as_failing_on_2022_fails_there()
    {
        await server.RequireAsync();
        Assert.SkipUnless(server.Version == ServerVersion.V2022, "The list is of what SQL Server 2022 can't run.");

        var differences = new List<string>();
        foreach (var run in Runs.All.Where(r => OlderFixtures.Failing.ContainsKey(r.Procedure)))
        {
            var error = 0;
            try
            {
                await server.RunAsync(run with { Setup = null }, TestContext.Current.CancellationToken);
            }
            catch (SqlException e)
            {
                error = e.Number;
            }

            if (error != OlderFixtures.Failing[run.Procedure])
                differences.Add($"{run.Name}: {(error == 0 ? "it ran" : $"{error}")}, not {OlderFixtures.Failing[run.Procedure]}");
        }

        Assert.Empty(differences);
    }
}
