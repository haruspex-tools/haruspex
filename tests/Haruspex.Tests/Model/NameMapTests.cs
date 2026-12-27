using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Model;

public class NameMapTests
{
    private static readonly string[] Names =
    [
        "item", "ITEM", "item ", "items", "vat", "wat", "cs", "ccs", "cscs", "a-b", "ab", "a:b", "ID", "id", "cafe", "café", "CAFÉ", "strasse", "straße", "ｉtem", "нет", "", " ",
    ];

    [Theory]
    [InlineData(null, null)]
    [InlineData("Latin1_General_100_CI_AS", "DATABASE_DEFAULT")]
    [InlineData("Latin1_General_100_CS_AS", "DATABASE_DEFAULT")]
    [InlineData("Latin1_General_100_CS_AS", null)]
    [InlineData("Latin1_General_100_CI_AI", null)]
    [InlineData("Latin1_General_100_BIN2", "DATABASE_DEFAULT")]
    [InlineData("Turkish_100_CI_AS", null)]
    [InlineData("Finnish_Swedish_100_CI_AI", null)]
    [InlineData("Hungarian_100_CI_AS", "DATABASE_DEFAULT")]
    [InlineData("Maori_100_CI_AS", null)]
    [InlineData("Not_A_Collation", null)]
    public void It_finds_every_name_the_collation_may_take_the_written_one_for_and_no_other(string? collation, string? catalog)
    {
        var comparison = NameComparison.Of(collation, catalog);
        foreach (var written in Names)
        {
            var map = new NameMap<int>(comparison);
            var held = Names.Where(map.TryAdd).ToList();
            var expected = held.Where(name => NameComparison.Folds(name, written) || comparison.May(name, written));

            Assert.Equal(expected, map.MayBe(written).Select(e => e.Name));
        }
    }

    [Fact]
    public void A_name_added_in_two_cases_is_found_by_the_one_the_collation_may_take_for_it()
    {
        var map = new NameMap<int>(NameComparison.For("Latin1_General_100_CS_AI"));
        map.Add("CAFÉ", 1);
        map.Add("café", 2);

        Assert.Equal(("café", 2), Assert.Single(map.MayBe("cafe")));
    }

    [Fact]
    public void A_name_it_holds_in_another_case_is_not_added_again()
    {
        var map = new NameMap<int>(NameComparison.For("Latin1_General_100_CS_AS"));

        Assert.True(map.TryAdd("item", 1));
        Assert.False(map.TryAdd("ITEM ", 2));
        Assert.Equal(("item", 1), Assert.Single(map.Entries));
    }
}
