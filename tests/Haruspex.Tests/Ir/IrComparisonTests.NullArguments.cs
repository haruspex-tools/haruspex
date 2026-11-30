using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What <c>check</c> reports of what a NULL argument does to a parameter (0.43): whether it is refused is a claim, and the errors that
/// refuse it and the reason one isn't are for people, as a field's reasons are.
/// Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
public partial class IrComparisonTests
{
    private const string Card = "CREATE PROCEDURE shop.order_card @order_id int AS\n";

    private const string Read = "SELECT o.order_id FROM shop.orders AS o WHERE o.order_id = @order_id;";

    [Fact]
    public void A_parameter_that_becomes_refused_null_is_a_change_and_so_is_one_that_stops_being()
    {
        var accepting = Infer(Card + Read);
        var refusing = Infer(Card + "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + Read);

        var refused = Assert.Single(IrComparison.Compare(accepting, refusing));
        Assert.Equal(IrChangeKind.ParameterNullabilityChanged, refused.Kind);
        Assert.Equal("parameters[\"@order_id\"]", refused.Path);
        Assert.Equal(("true", "false"), (refused.Before, refused.After));
        Assert.Equal(IrChangeKind.ParameterNullabilityChanged, Assert.Single(IrComparison.Compare(refusing, accepting)).Kind);
    }

    [Fact]
    public void Another_error_or_another_reason_for_accepting_null_is_no_change()
    {
        var thrown = Infer(Card + "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + Read);
        var raised = Infer(Card + "IF @order_id IS NULL BEGIN RAISERROR(N'order_id is required', 16, 1); RETURN; END\n" + Read);
        var returned = Infer(Card + "IF @order_id IS NULL RETURN;\n" + Read);
        var printed = Infer(Card + "IF @order_id IS NULL BEGIN PRINT N'no order'; RETURN; END\n" + Read);

        Assert.Empty(IrComparison.Compare(thrown, raised));
        Assert.Empty(IrComparison.Compare(returned, printed));
    }
}
