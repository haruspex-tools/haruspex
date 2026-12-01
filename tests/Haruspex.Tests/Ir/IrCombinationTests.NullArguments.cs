using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What a NULL argument does to a parameter of a combined document (0.43): parameters narrow, so one either database refuses NULL
/// is refused, and the combined document still fits both. Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
public partial class IrCombinationTests
{
    private const string Guard = "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n";

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_parameter_either_database_refuses_null_is_refused_in_the_combined_document(bool baselineRefuses, bool candidateRefuses)
    {
        var baseline = Infer(baselineRefuses ? GetOrder.Replace(" AS SELECT", " AS\n" + Guard + "SELECT", StringComparison.Ordinal) : GetOrder);
        var candidate = Infer(candidateRefuses ? GetOrder.Replace(" AS SELECT", " AS\n" + Guard + "SELECT", StringComparison.Ordinal) : GetOrder);

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var parameter = Assert.Single(Assert.Single(combined.Document.Objects).Parameters);
        Assert.True(parameter.RefusesNull);
        Assert.Equal("THROW 50001", Assert.Single(parameter.RefusedBy).Error);
    }

    [Theory]
    [InlineData("NULL", "NULL", false)]
    [InlineData("NULL", "0", false)]
    [InlineData("0", "NULL", false)]
    [InlineData("0", "1", true)]
    public void A_refused_parameter_may_be_left_out_of_the_combined_document_only_where_neither_default_is_null(string baseline, string candidate, bool mayBeLeftOut)
    {
        // Decision 0161: an application that leaves it out fails against a database whose default is a NULL it refuses, so either
        // makes it required, as either refusing NULL makes it refused; and the combined document still fits both.
        static IrDocument Guarded(string value) => Infer($"CREATE PROCEDURE shop.get_order @order_id int = {value} AS\n{Guard}SELECT o.order_id, o.status FROM shop.orders AS o WHERE o.order_id = @order_id;");

        var combined = Combine(Guarded(baseline), Guarded(candidate));

        Assert.Empty(combined.Findings);
        var parameter = Assert.Single(Assert.Single(combined.Document.Objects).Parameters);
        Assert.Equal(mayBeLeftOut, parameter.MayBeLeftOut);
        Assert.True(parameter.HasDefault);
    }
}
