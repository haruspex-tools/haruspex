using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Whether an application built against one database fits another that refuses a NULL argument it accepted (0.43): a NULL the
/// application may send now fails every call, so the fit refuses it; one that now accepts NULL takes everything it took.
/// Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
public partial class IrFitTests
{
    private const string OrderCard = "CREATE PROCEDURE shop.order_card @order_id int AS\n";

    private const string ReadOrder = "SELECT o.order_id FROM shop.orders AS o WHERE o.order_id = @order_id;";

    [Fact]
    public void A_parameter_the_database_now_refuses_null_is_refused_and_one_it_now_accepts_is_no_finding()
    {
        var accepting = Infer(OrderCard + ReadOrder);
        var refusing = Infer(OrderCard + "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + ReadOrder);

        var finding = Assert.Single(IrFit.Of(accepting, refusing, new IrFitOptions()));
        Assert.Equal(IrChangeKind.ParameterNullabilityChanged, finding.Change.Kind);
        Assert.Equal(IrFitVerdict.Refused, finding.Verdict);
        Assert.Empty(IrFit.Of(refusing, accepting, new IrFitOptions()));
    }

    [Fact]
    public void A_parameter_the_application_may_leave_out_whose_default_is_now_a_null_refused_is_refused()
    {
        // Decision 0161: the application that leaves it out now sends a NULL that fails the call.
        const string Guarded = "IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + ReadOrder;
        var zero = Infer("CREATE PROCEDURE shop.order_card @order_id int = 0 AS\n" + Guarded);
        var none = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\n" + Guarded);

        var finding = Assert.Single(IrFit.Of(zero, none, new IrFitOptions()));
        Assert.Equal(IrChangeKind.ParameterLeftOutChanged, finding.Change.Kind);
        Assert.Equal(IrFitVerdict.Refused, finding.Verdict);
        Assert.Empty(IrFit.Of(none, zero, new IrFitOptions()));
    }

    [Fact]
    public void A_parameter_added_whose_default_is_a_null_refused_is_refused_and_one_of_another_default_is_ignored()
    {
        var before = Infer("CREATE PROCEDURE shop.order_card AS SELECT 1 AS one;");
        var none = Infer("CREATE PROCEDURE shop.order_card @order_id int = NULL AS\nIF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + ReadOrder);
        var zero = Infer("CREATE PROCEDURE shop.order_card @order_id int = 0 AS\nIF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n" + ReadOrder);

        Assert.Equal(IrFitVerdict.Refused, Assert.Single(IrFit.Of(before, none, new IrFitOptions()), f => f.Change.Kind == IrChangeKind.ParameterAdded).Verdict);
        Assert.Equal(IrFitVerdict.Ignored, Assert.Single(IrFit.Of(before, zero, new IrFitOptions()), f => f.Change.Kind == IrChangeKind.ParameterAdded).Verdict);
    }
}
