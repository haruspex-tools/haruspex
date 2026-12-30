using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

/// <summary>What the paths returned at one position, which joins as a list without repeats does, in its order.</summary>
public class ProducedListTests
{
    private static readonly List<Produced> Results = [.. from type in new[] { "int", "bigint", "money" } from at in LatticeSample.Places
        select new Produced(new ResultShape(IrEncoding.Rowset, ScalarShape.FromIr(new IrScalar(IrScalarKind.Number, IrFormat.Int32, type)), []), at)];

    private static ProducedList List(IEnumerable<Produced> results) => results.Aggregate(ProducedList.Empty, (list, one) => list.With(ProducedList.Of(one)));

    [Fact]
    public void Two_lists_join_in_the_order_of_the_first_and_then_what_the_second_adds()
    {
        // Every pair of lists drawn from four results, forwards and backwards.
        var lists = Enumerable.Range(0, 16).Select(bits => Results.Take(4).Where((_, i) => (bits & (1 << i)) != 0).ToList()).ToList();
        foreach (var first in lists)
        {
            foreach (var second in lists.Concat(lists.Select(l => l.AsEnumerable().Reverse().ToList())))
                Assert.Equal(first.Concat(second).Distinct(), List(first).With(List(second)));
        }
    }

    [Fact]
    public void A_list_that_adds_nothing_gives_the_same_list_back()
    {
        var all = List(Results);

        Assert.Same(all, all.With(List(Results.Take(2))));
        Assert.Same(all, all.With(ProducedList.Empty));
        Assert.Equal(Results, List(Results));
        Assert.Equal(Results[2], all[2]);
    }
}
