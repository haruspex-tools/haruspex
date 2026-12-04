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

    /// <summary>
    /// Each pair of NULL arguments, one from each database, and what the combined parameter holds: refused where either refuses,
    /// with the errors of the one that refuses, the candidate's where both do; otherwise the candidate's, an acceptance's reasons
    /// included. The two refusals name different errors so the test can tell whose are kept.
    /// </summary>
    [Theory]
    [InlineData("untested", "untested", "untested")]
    [InlineData("untested", "accepted", "accepted")]
    [InlineData("untested", "refused", "refused THROW 50002")]
    [InlineData("accepted", "untested", "untested")]
    [InlineData("accepted", "accepted", "accepted")]
    [InlineData("accepted", "refused", "refused THROW 50002")]
    [InlineData("refused", "untested", "refused THROW 50001")]
    [InlineData("refused", "accepted", "refused THROW 50001")]
    [InlineData("refused", "refused", "refused THROW 50002")]
    public void A_combined_parameter_s_null_argument_is_refused_where_either_refuses_and_otherwise_the_candidate_s(string baseline, string candidate, string combined)
    {
        static IrDocument With(string argument, string error)
        {
            IrNullArgument value = argument switch
            {
                "refused" => new IrNullRefused([new IrRefusal("procedures.sql:2:1", error)], defaultRefused: false),
                "accepted" => new IrNullAccepted([new IrNullReason(IrNullRule.NullAccepted, "procedures.sql:3:1") { Detail = "a NULL @order_id reaches the end of the procedure with no error" }]),
                _ => new IrNullUntested(),
            };
            var document = Infer(GetOrder);
            return document with { Objects = [.. document.Objects.Select(o => o with { Parameters = [.. o.Parameters.Select(p => p with { Passing = new IrPassedIn(value) })] })] };
        }

        var parameter = Assert.Single(Assert.Single(Combine(With(baseline, "THROW 50001"), With(candidate, "THROW 50002")).Document.Objects).Parameters);

        Assert.Equal(combined, parameter.Null switch
        {
            IrNullRefused refused => $"refused {Assert.Single(refused.By).Error}",
            IrNullAccepted accepted => Assert.Single(accepted.Because).At == "procedures.sql:3:1" ? "accepted" : "accepted elsewhere",
            IrNullUntested => "untested",
        });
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
