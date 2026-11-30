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
        Assert.False(parameter.Nullable);
        Assert.Equal("THROW 50001", Assert.Single(parameter.RefusedBy).Error);
    }
}
