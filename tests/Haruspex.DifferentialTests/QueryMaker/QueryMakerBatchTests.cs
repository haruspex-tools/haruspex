using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Runs batches of the query maker (spike QM1). Explicit, so neither CI nor the gates run it: it is run by hand, on a server of
/// its own, a few batches at a time (README.md says how). The seed of the first batch is <c>HARUSPEX_QM_SEED</c> (1 when unset),
/// and <c>HARUSPEX_QM_BATCHES</c> batches run (1 when unset), each with the next seed.
/// </summary>
public class QueryMakerBatchTests
{
    [Fact(Explicit = true)]
    public async Task Generated_procedures_break_no_claim_of_haruspex()
    {
        var seed = Read("HARUSPEX_QM_SEED", 1);
        var batches = Read("HARUSPEX_QM_BATCHES", 1);

        // A smaller batch, for trying a change to the generator; scarab-run.sh doesn't pass it, so a batch on a scarab has 200.
        var procedures = Read("HARUSPEX_QM_PROCEDURES", 200);
        // A folder to write each batch's procedures and data sets to, for reading or comparing two runs; a scarab's container
        // is removed after its run, so this is for a run on the machine itself.
        var dump = Environment.GetEnvironmentVariable("HARUSPEX_QM_DUMP") is { Length: > 0 } folder ? folder : null;
        Assert.True(QueryMakerServer.Server is not null, $"{SqlServerFixture.ServerVariable} must name the server the batches run on.");
        var output = TestContext.Current.TestOutputHelper!;
        var findings = new List<string>();
        var identity = new List<string>();
        for (var i = 0; i < batches; i++)
        {
            if (dump is not null)
                Batch.Dump(seed + i, procedures, Path.Combine(dump, (seed + i).ToString(CultureInfo.InvariantCulture)));
            var report = await Batch.RunAsync(seed + i, new BatchOptions(procedures), TestContext.Current.CancellationToken);
            output.WriteLine(report.Summary());
            identity.AddRange(report.IdentityFailures.Select(f => $"seed {report.Seed}, {f}"));
            foreach (var (finding, n) in report.Findings.Select((f, n) => (f, n + 1)))
            {
                var block = $"==== QM1 finding {n}, seed {report.Seed}: {finding.Signature}\n{finding.Script(report.Seed)}==== end of finding {n}, seed {report.Seed}\n";
                output.WriteLine(block);
                findings.Add(block);
            }
        }

        // A write left behind would make every later call's data, and so the batch, depend on the order of the calls.
        Assert.True(identity.Count == 0, "The identity after the calls differs from a fresh load's:\n" + string.Join("\n", identity));
        Assert.True(findings.Count == 0, $"{findings.Count} finding(s); each is printed in full above, as a script.");
    }

    private static int Read(string variable, int otherwise) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : otherwise;
}
