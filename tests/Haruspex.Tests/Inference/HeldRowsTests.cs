using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

/// <summary>How the rows that a body's own table may hold add up, statement by statement, and meet where paths do.</summary>
public class HeldRowsTests
{
    // From the fewest to the most.
    private static readonly HeldRows[] Levels = [HeldRows.None, HeldRows.AtMostOne, HeldRows.OneUnlessRepeated, HeldRows.Many];

    [Fact]
    public void Where_paths_meet_the_greater_count_holds()
    {
        for (var i = 0; i < Levels.Length; i++)
        {
            for (var j = 0; j < Levels.Length; j++)
                Assert.Equal(Levels[Math.Max(i, j)], Levels[i].Or(Levels[j]));
        }
    }

    [Fact]
    public void A_second_insert_makes_it_any_number_and_one_into_an_empty_table_is_its_own_count()
    {
        foreach (var level in Levels)
        {
            Assert.Equal(level, HeldRows.None.Plus(level));
            Assert.Equal(level, level.Plus(HeldRows.None));
            foreach (var other in Levels.Where(l => l != HeldRows.None && level != HeldRows.None))
                Assert.Equal(HeldRows.Many, level.Plus(other));
        }
    }

    [Fact]
    public void A_query_that_a_scan_may_make_give_its_row_twice_fills_the_table_with_one_only_if_it_does_not()
    {
        Assert.Equal(HeldRows.AtMostOne, Of(IrCardinality.One, IrCardinality.Many));
        Assert.Equal(HeldRows.AtMostOne, Of(IrCardinality.AtMostOne, IrCardinality.Many));
        Assert.Equal(HeldRows.OneUnlessRepeated, Of(IrCardinality.Many, IrCardinality.AtMostOne));
        Assert.Equal(HeldRows.Many, Of(IrCardinality.Many, IrCardinality.Many));

        static HeldRows Of(IrCardinality rows, IrCardinality committed) => new Row([], null, rows) { CommittedRows = committed }.AsHeld();
    }

    [Fact]
    public void A_table_nobody_counted_holds_any_number() => Assert.Equal(HeldRows.Many, default);
}
