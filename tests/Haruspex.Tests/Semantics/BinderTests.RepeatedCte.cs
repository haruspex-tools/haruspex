using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Semantics;

// A write whose WITH names a CTE twice, which SQL Server refuses (error 239). The walker blocks such a statement before it asks
// either guard here, so no procedure reaches them: each is held directly, so that a reader that asks first stays safe.
public partial class BinderTests
{
    private const string TwiceThenUpdate = "WITH a AS (SELECT id, name FROM dbo.t), a AS (SELECT id, code FROM dbo.t) UPDATE a SET id = id OUTPUT inserted.id;";

    [Fact]
    public void A_write_through_a_with_that_names_a_cte_twice_is_not_followed_with_why()
    {
        var sample = new Sample(TwiceThenUpdate);
        var update = (UpdateStatement)sample.Statement;

        var through = sample.Binder.WriteThrough(update.UpdateSpecification, update.UpdateSpecification.FromClause, update.WithCtesAndXmlNamespaces);

        Assert.Null(through.Table);
        Assert.Equal("its WITH names the CTE a twice, which SQL Server refuses (error 239)", through.Why);
    }

    [Fact]
    public void The_target_of_a_write_whose_with_names_a_cte_twice_is_not_modelled_with_why()
    {
        var sample = new Sample(TwiceThenUpdate);
        var update = (UpdateStatement)sample.Statement;

        var target = DmlTarget.Of(update.UpdateSpecification.Target, update.UpdateSpecification.FromClause, update.WithCtesAndXmlNamespaces, NameComparison.For(null));

        Assert.Equal("A write whose WITH names the CTE a after one whose name it may share is not modelled.", target.Unmodelled);
    }
}
