namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Finding nothing isn't success when a run tried too little.</summary>
public class RunTotalsTests
{
    private static BatchReport Report(int generated = 1000, int faults = 0, int typed = 670, int refused = 110, int calls = 3500, int validated = 3400, string? without = null)
    {
        var report = new BatchReport(1) { Generated = generated, MeantValid = generated * 9 / 10, Typed = typed, Created = generated - refused, Calls = calls, Validated = validated };
        if (faults > 0)
            report.CreateErrors["an error"] = faults;
        foreach (var kind in RunTotals.Kinds.Where(k => k != without))
            report.ClaimsChecked[kind] = 1;
        return report;
    }

    private static IReadOnlyList<string> Shortfalls(params BatchReport[] reports)
    {
        var totals = new RunTotals();
        foreach (var report in reports)
            totals.Add(report);
        return totals.Shortfalls();
    }

    [Fact]
    public void A_run_as_measured_falls_short_of_nothing() => Assert.Empty(Shortfalls(Report()));

    [Fact]
    public void Each_share_below_its_floor_or_above_its_ceiling_is_told()
    {
        Assert.Contains("The server created 800 of 900 procedures meant to be created (88.9%)", Assert.Single(Shortfalls(Report(faults: 100))), StringComparison.Ordinal);
        Assert.Contains("typed every column of 500 of 1000 procedures (50.0%)", Assert.Single(Shortfalls(Report(typed: 500))), StringComparison.Ordinal);
        Assert.Contains("refused 0 of 1000", Assert.Single(Shortfalls(Report(refused: 0))), StringComparison.Ordinal);
        Assert.Contains("refused 300 of 1000", Assert.Single(Shortfalls(Report(refused: 300))), StringComparison.Ordinal);
        Assert.Contains("validated 3000 of 3500 calls", Assert.Single(Shortfalls(Report(validated: 3000))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_that_called_nothing_falls_short() => Assert.Contains(Shortfalls(Report(calls: 0, validated: 0)), s => s.Contains("0 of 0 calls", StringComparison.Ordinal));

    [Fact]
    public void A_kind_of_claim_no_batch_checked_is_told_and_one_that_another_batch_checked_is_not()
    {
        Assert.Contains("json tuple", Assert.Single(Shortfalls(Report(without: "json tuple"))), StringComparison.Ordinal);
        Assert.Empty(Shortfalls(Report(without: "json tuple"), Report(without: "json record")));
    }

    [Fact]
    public void A_short_run_is_held_to_no_more_than_its_size_allows()
    {
        Assert.Empty(Shortfalls(Report(generated: 150, faults: 100, typed: 0, refused: 0)));
        Assert.Empty(Shortfalls(Report(generated: 200, typed: 134, refused: 22, without: "json tuple")));
        Assert.Empty(Shortfalls(Report(generated: 200, typed: 134, refused: 7)));
    }
}
