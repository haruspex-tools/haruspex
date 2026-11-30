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
}
