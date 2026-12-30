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
    public void A_string_cut_by_characters_is_claimed_exactly_only_where_the_collation_is_declared()
    {
        static string? Claimed(bool declared) => Of("SELECT LEFT(CAST('abcdefgh' AS varchar(20)), 2) AS c1;", declared) is { Ir: { } ir } ? Assert.IsType<IrScalar>(ir.Types.Values.Single().Fields[0].Type).Sql : null;

        Assert.Equal("varchar(2)", Claimed(declared: true));
        Assert.Equal("varchar(16)", Claimed(declared: false));
        Assert.True(ReturnedTypes.IsWidest("varchar(16)", "varchar(2)"));
        Assert.False(ReturnedTypes.IsWidest("varchar(2)", "varchar(16)"));
        Assert.False(ReturnedTypes.IsWidest("varchar(16)", "nvarchar(2)"));
    }

    [Fact]
    public void A_string_cut_out_of_the_names_unpivot_gives_is_claimed_exactly_where_the_collation_is_declared()
    {
        const string Names = "SELECT LEFT(p.w, 5) AS c1 FROM (SELECT i.serial AS u1 FROM qm.instrument AS i) AS s UNPIVOT (v FOR w IN (u1)) AS p;";
        static string? Claimed(bool declared) => Of(Names, declared) is { Ir: { } ir } ? Assert.IsType<IrScalar>(ir.Types.Values.Single().Fields[0].Type).Sql : null;

        Assert.Equal("nvarchar(5)", Claimed(declared: true));
        Assert.Equal("nvarchar(20)", Claimed(declared: false));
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
