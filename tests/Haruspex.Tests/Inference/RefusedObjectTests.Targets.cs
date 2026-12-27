using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A write's target that is an alias of its own FROM names no table, so what else is wrong with the statement refuses the module. An alias
// out of the target's reach leaves it a table the project lacks, and the server creates the module over it (observed:
// BindingObservationTests.RefusedTargets). In each the subquery of the WHERE has a derived table whose column has no name (8155).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z JOIN dbo.item AS u ON u.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM (dbo.item AS z JOIN dbo.item AS u ON u.id = z.id) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM (SELECT id, qty FROM dbo.item) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS u CROSS APPLY (SELECT u.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z CROSS APPLY (SELECT id, qty FROM dbo.item) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH u AS (SELECT id, qty FROM dbo.item) UPDATE u SET qty = 1 WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT id, qty FROM dbo.item) UPDATE u SET qty = 1 FROM c AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z JOIN dbo.item AS u ON u.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (dbo.item AS z JOIN dbo.item AS u ON u.id = z.id) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (SELECT id, qty FROM dbo.item) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS u CROSS APPLY (SELECT u.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z CROSS APPLY (SELECT id, qty FROM dbo.item) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH u AS (SELECT id, qty FROM dbo.item) DELETE u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT id, qty FROM dbo.item) DELETE u FROM c AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    public void A_refused_write_to_an_alias_of_its_from_is_warned_of(string body) =>
        Assert.Contains("(error 8155), so the procedure cannot be created", Assert.Single(Refusals(BodyIn("procedure", body).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("UPDATE u SET qty = 1 FROM (SELECT u.id FROM dbo.item AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z JOIN (SELECT u.id FROM dbo.item AS u) AS d ON d.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z CROSS APPLY (SELECT u.id FROM dbo.item AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z OUTER APPLY (SELECT u.id FROM dbo.item AS u WHERE u.id = z.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM dbo.item AS z JOIN dbo.item AS y ON EXISTS (SELECT 1 FROM dbo.item AS u) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT u.id FROM dbo.item AS u) UPDATE u SET qty = 1 FROM c WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (SELECT u.id FROM dbo.item AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z JOIN (SELECT u.id FROM dbo.item AS u) AS d ON d.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z CROSS APPLY (SELECT u.id FROM dbo.item AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z OUTER APPLY (SELECT u.id FROM dbo.item AS u WHERE u.id = z.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM dbo.item AS z JOIN dbo.item AS y ON EXISTS (SELECT 1 FROM dbo.item AS u) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT u.id FROM dbo.item AS u) DELETE u FROM c WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    public void One_whose_target_is_only_an_alias_further_in_is_unknown_and_not_warned_of(string body)
    {
        var (outcome, reader) = BodyIn("procedure", body);

        Assert.Empty(Refusals(outcome));
        Assert.Null(Object(outcome.Expected(), reader).Results);
    }

    [Theory]
    [InlineData("DELETE stock FROM shop.stock WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);", true)]
    [InlineData("UPDATE stock SET qty = 1 FROM shop.stock WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);", true)]
    // A source with an alias isn't known by its own name.
    [InlineData("DELETE stock FROM shop.stock AS s WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);", false)]
    public void One_whose_target_is_a_sources_own_name_in_another_schema_is_warned_of(string body, bool warned)
    {
        var (outcome, _) = BodyIn("procedure", body, more: "CREATE SCHEMA shop;\nGO\nCREATE TABLE shop.stock (id int NOT NULL, qty int NULL);");

        Assert.Equal(warned, Refusals(outcome).Count > 0);
    }
}
