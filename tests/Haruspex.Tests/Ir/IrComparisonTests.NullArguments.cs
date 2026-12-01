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

    [Fact]
    public void A_refused_parameter_whose_default_becomes_null_may_no_longer_be_left_out_and_says_so()
    {
        // Decision 0161: left out, it sends a NULL the guard refuses. A default that isn't NULL leaves it optional.
        const string Guarded = "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + Read;
        var zero = Infer("CREATE PROCEDURE shop.order_card @order_id int = 0 AS\n" + Guarded);
        var none = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\n" + Guarded);

        var change = Assert.Single(IrComparison.Compare(zero, none));
        Assert.Equal(IrChangeKind.ParameterLeftOutChanged, change.Kind);
        Assert.Equal(("true", "false"), (change.Before, change.After));
        Assert.Equal("may no longer be left out: its default is NULL, which it now refuses", change.Description);
        Assert.Equal("may now be left out", Assert.Single(IrComparison.Compare(none, zero)).Description);
    }

    [Fact]
    public void A_parameter_that_gains_a_guard_over_its_null_default_is_both_refused_and_required()
    {
        // Both claims change, so both are reported, each in words that stand beside the other.
        var accepting = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\n" + Read);
        var refusing = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\nIF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + Read);

        Assert.Equal(
            ["now refuses NULL: a NULL argument fails every call", "may no longer be left out: its default is NULL, which it now refuses"],
            IrComparison.Compare(accepting, refusing).Select(c => c.Description));
        Assert.Equal(["now accepts NULL", "may now be left out"], IrComparison.Compare(refusing, accepting).Select(c => c.Description));
    }

    [Fact]
    public void A_default_that_becomes_null_on_a_parameter_not_refused_is_no_change()
    {
        var zero = Infer("CREATE PROCEDURE shop.order_card @order_id int = 0 AS\n" + Read);
        var none = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\n" + Read);

        Assert.Empty(IrComparison.Compare(zero, none));
    }
}
