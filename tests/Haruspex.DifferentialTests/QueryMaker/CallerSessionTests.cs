using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Batches that tell haruspex the callers' options, so that a lost NULL reason can't hide behind an overflow's.</summary>
public class CallerSessionTests
{
    private static Inferred Of(string select, bool declared) =>
        Inference.Infer($"CREATE PROCEDURE qm.p AS {select}", Path.Combine(Path.GetTempPath(), "hxqm1-test-" + Guid.NewGuid().ToString("N")), Schema.Script, declared);

    private static IReadOnlyList<IrNullRule> Reasons(Inferred inferred) =>
        [.. inferred.Ir!.Types.Values.Single().Fields.Single().NullableBecause.Select(r => r.Rule)];

    [Fact]
    public void A_declared_session_leaves_a_sum_only_the_reason_that_it_has_no_rows()
    {
        const string Sum = "SELECT SUM(s.station_id) AS c1 FROM qm.station AS s;";

        Assert.Contains(IrNullRule.ArithmeticOverflow, Reasons(Of(Sum, declared: false)));
        Assert.DoesNotContain(IrNullRule.ArithmeticOverflow, Reasons(Of(Sum, declared: true)));
        Assert.Single(Reasons(Of(Sum, declared: true)));
    }

    [Fact]
    public void Both_kinds_of_schema_are_run_with_the_options_declared_and_some_batch_without()
    {
        var seeds = Enumerable.Range(1, 40).ToList();

        Assert.Contains(seeds, s => CallerSession.IsDeclaredFor(s) && SchemaMaker.For(s).Writable);
        Assert.Contains(seeds, s => CallerSession.IsDeclaredFor(s) && !SchemaMaker.For(s).Writable);
        Assert.Equal(seeds.Count / CallerSession.UndeclaredEvery, seeds.Count(s => !CallerSession.IsDeclaredFor(s)));
    }

    [Fact]
    public void A_nullable_column_no_call_returned_null_in_is_counted_by_its_reason()
    {
        var inferred = Of("SELECT s.region AS c1 FROM qm.station AS s;", declared: true);
        var (nulls, report) = (new NullsSeen(), new BatchReport(1));
        void Call(string? value) => nulls.Add("qm.p", inferred.Ir!, inferred.Object!, IrValidator.Validate(inferred.Ir!, "qm.p", [new(["c1"], [[value]])]).Seen);

        Call("north");
        nulls.Report(report);
        Assert.Equal(1, report.Nullable);
        Assert.Equal(1, report.NeverNull.Values.Sum());

        report = new BatchReport(1);
        Call(null);
        nulls.Report(report);
        Assert.Empty(report.NeverNull);
    }
}
