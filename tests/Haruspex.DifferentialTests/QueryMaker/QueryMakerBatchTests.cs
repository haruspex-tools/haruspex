using System.Diagnostics;
using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Runs batches of the query maker. Explicit, so neither CI's tests nor the gates run it: it is run by hand, a few
/// batches at a time (README.md says how). The seed of the first batch is <c>HARUSPEX_QM_SEED</c> (1 when unset),
/// each batch after it has the next, and <see cref="RunLength"/> says how many run: <c>HARUSPEX_QM_BATCHES</c> of them, or as many
/// as <c>HARUSPEX_QM_MINUTES</c> holds. A run that tried too little fails too (<see cref="RunTotals"/>).
/// </summary>
public class QueryMakerBatchTests
{
    [Fact(Explicit = true)]
    public async Task Generated_procedures_break_no_claim_of_haruspex()
    {
        var seed = Read("HARUSPEX_QM_SEED", 1);
        var length = RunLength.From(ReadOptional("HARUSPEX_QM_BATCHES"), ReadOptional("HARUSPEX_QM_MINUTES"));

        // A smaller batch, for trying a change to the generator; a batch has 200 procedures when it is unset.
        var procedures = Read("HARUSPEX_QM_PROCEDURES", 200);
        // A folder to write each batch's procedures and data sets to, for reading or comparing two runs; it is written on the
        // machine the test runs on.
        var dump = Environment.GetEnvironmentVariable("HARUSPEX_QM_DUMP") is { Length: > 0 } folder ? folder : null;
        // A folder to write each batch's report and each finding's script to, which a run no one watches keeps.
        var keep = Environment.GetEnvironmentVariable("HARUSPEX_QM_KEEP") is { Length: > 0 } kept ? Directory.CreateDirectory(kept).FullName : null;
        var output = TestContext.Current.TestOutputHelper!;
        await using var server = await QueryMakerServer.StartAsync(output.WriteLine);
        var totals = new RunTotals();
        var findings = new List<string>();
        var identity = new List<string>();
        var clock = Stopwatch.StartNew();
        for (var i = 0; length.Another(i, clock.Elapsed); i++)
        {
            if (dump is not null)
                Batch.Dump(seed + i, procedures, Path.Combine(dump, (seed + i).ToString(CultureInfo.InvariantCulture)));
            var report = await Batch.RunAsync(seed + i, new BatchOptions(procedures, length.Left(clock.Elapsed)), TestContext.Current.CancellationToken);
            output.WriteLine(report.Summary());
            totals.Add(report);
            if (keep is not null)
                await File.WriteAllTextAsync(Path.Combine(keep, string.Create(CultureInfo.InvariantCulture, $"{report.Seed}.txt")), report.Summary(), TestContext.Current.CancellationToken);
            identity.AddRange(report.IdentityFailures.Select(f => $"seed {report.Seed}, {f}"));
            foreach (var (finding, n) in report.Findings.Select((f, n) => (f, n + 1)))
            {
                var block = $"==== query maker finding {n}, seed {report.Seed}: {finding.Signature}\n{finding.Script(report.Seed)}==== end of finding {n}, seed {report.Seed}\n";
                output.WriteLine(block);
                findings.Add(block);
                if (keep is not null)
                    await File.WriteAllTextAsync(Path.Combine(keep, string.Create(CultureInfo.InvariantCulture, $"{report.Seed}-{n}.sql")), finding.Script(report.Seed), TestContext.Current.CancellationToken);
            }

            // Neither a new finding nor surely an open case: a longer run of the seed says which.
            foreach (var (finding, n) in report.NotJudged.Select((f, n) => (f, n + 1)))
            {
                output.WriteLine($"==== query maker not judged {n}, seed {report.Seed}: {finding.Signature}\n{finding.Script(report.Seed)}==== end of not judged {n}, seed {report.Seed}\n");
                if (keep is not null)
                    await File.WriteAllTextAsync(Path.Combine(keep, string.Create(CultureInfo.InvariantCulture, $"{report.Seed}-not-judged-{n}.sql")), finding.Script(report.Seed), TestContext.Current.CancellationToken);
            }
        }

        // A write left behind would make every later call's data, and so the batch, depend on the order of the calls.
        Assert.True(identity.Count == 0, "The identity after the calls differs from a fresh load's:\n" + string.Join("\n", identity));
        Assert.True(findings.Count == 0, $"{findings.Count} finding(s); each is printed in full above, as a script.");

        // Last, so that a finding is what a run reports first.
        var shortfalls = totals.Shortfalls();
        Assert.True(shortfalls.Count == 0, "The run found nothing, but tried too little to say so:\n" + string.Join("\n", shortfalls));
    }

    private static int Read(string variable, int otherwise) => ReadOptional(variable) ?? otherwise;

    private static int? ReadOptional(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : null;
}
