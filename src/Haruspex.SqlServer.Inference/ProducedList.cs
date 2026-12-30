using System.Collections;
using System.Collections.Immutable;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What the paths returned at one position (<see cref="ResultTrack"/>): each result once, in the order they were found, which the IR lists them in. It keeps them as a set too, so that joining two paths doesn't compare every
/// result of one with every result of the other.
/// </summary>
internal sealed class ProducedList : IReadOnlyList<Produced>
{
    private readonly ImmutableList<Produced> inOrder;
    private readonly ImmutableHashSet<Produced> all;

    private ProducedList(ImmutableList<Produced> inOrder, ImmutableHashSet<Produced> all)
    {
        this.inOrder = inOrder;
        this.all = all;
    }

    /// <summary>None.</summary>
    public static ProducedList Empty { get; } = new([], []);

    /// <inheritdoc/>
    public int Count => inOrder.Count;

    /// <inheritdoc/>
    public Produced this[int index] => inOrder[index];

    /// <summary>One result.</summary>
    public static ProducedList Of(Produced one) => new([one], [one]);

    /// <summary>These, then those of <paramref name="others"/> that aren't among them.</summary>
    public ProducedList With(ProducedList others)
    {
        if (others.Count == 0 || ReferenceEquals(this, others))
            return this;
        if (Count == 0)
            return others;

        // The shorter is looked up in the longer's set. Along a chain of ELSE IFs the first has one result, and the second all that follow.
        if (Count < others.Count)
        {
            var both = inOrder.Where(others.all.Contains).ToHashSet();
            return new(inOrder.AddRange(both.Count == 0 ? others.inOrder : others.inOrder.Where(p => !both.Contains(p))), others.all.Union(inOrder));
        }

        var more = others.inOrder.Where(p => !all.Contains(p)).ToList();
        return more.Count == 0 ? this : new(inOrder.AddRange(more), all.Union(more));
    }

    /// <summary>These with each changed by <paramref name="change"/>.</summary>
    public ProducedList Each(Func<Produced, Produced> change)
    {
        var changed = inOrder.Select(change).Distinct().ToList();
        return new([.. changed], [.. changed]);
    }

    /// <inheritdoc/>
    public IEnumerator<Produced> GetEnumerator() => inOrder.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
