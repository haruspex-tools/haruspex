using System.Collections.Immutable;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The result sets the paths reaching a point have returned. Result sets are positional: a client receives them in order,
/// and one that does not run is not there at all, so a later one takes its place (observed). So the track keeps, for each
/// position, every result some path returned there, and the numbers of results the paths have returned so far. A result
/// returned now lands at every position some path is at.
/// The idea, and the alternatives, are in docs/internals/07-summaries-and-recursion.md.
/// </summary>
internal sealed class ResultTrack : IEquatable<ResultTrack>
{
    private ResultTrack(ImmutableList<ProducedList> positions, ImmutableSortedSet<int> counts, bool mayUseMore)
    {
        Positions = positions;
        Counts = counts;
        MayUseMore = mayUseMore;
    }

    public static ResultTrack None { get; } = new([], [0], false);

    /// <summary>For each position, what the paths returned there.</summary>
    public ImmutableList<ProducedList> Positions { get; }

    /// <summary>How many result sets the paths have returned: one number per group of paths.</summary>
    public ImmutableSortedSet<int> Counts { get; }

    /// <summary>
    /// Whether sets that didn't arrive may have used more positions than are counted: a call that declares its sets, over a callee that isn't read, may have had any number of
    /// them refused. Only a declaration further out counts them (<see cref="Received"/>).
    /// </summary>
    public bool MayUseMore { get; }

    /// <summary>A track of given positions and counts: what a call that declares its result sets gave.</summary>
    public static ResultTrack Of(IEnumerable<ProducedList> positions, IEnumerable<int> counts, bool mayUseMore) => new([.. positions], [.. counts], mayUseMore);

    public ResultTrack Append(ResultShape result, SourceLocation at, bool mayBeTaken = false)
    {
        var produced = new Produced(result, at) { ErrorMayBeTaken = mayBeTaken };
        var positions = Positions;
        foreach (var count in Counts)
        {
            while (positions.Count <= count)
                positions = positions.Add(ProducedList.Empty);
            positions = positions.SetItem(count, positions[count].With(ProducedList.Of(produced)));
        }

        return new ResultTrack(positions, [.. Counts.Select(c => c + 1)], MayUseMore);
    }

    /// <summary>
    /// The results of a call appended: a callee's result sets arrive in the caller's stream where it is called, in order
    /// (observed), so the callee's k-th lands at every position some path of the caller is at, plus k.
    /// </summary>
    public ResultTrack Then(ResultTrack callee)
    {
        if (callee.Positions.Count == 0 && callee.Counts.SetEquals([0]) && !callee.MayUseMore)
            return this;
        var positions = Positions;
        foreach (var count in Counts)
        {
            for (var i = 0; i < callee.Positions.Count; i++)
            {
                while (positions.Count <= count + i)
                    positions = positions.Add(ProducedList.Empty);
                positions = positions.SetItem(count + i, positions[count + i].With(callee.Positions[i]));
            }
        }

        return new ResultTrack(positions, [.. Counts.SelectMany(c => callee.Counts.Select(k => c + k))], MayUseMore || callee.MayUseMore);
    }

    /// <summary>The same results, stopped after any number of them: what a client has received when an error cuts a call short.</summary>
    public ResultTrack Prefixes() => new(Positions, [.. Enumerable.Range(0, Counts.Max + 1)], MayUseMore);

    /// <summary>The same results with each changed by <paramref name="change"/>, which is given its position.</summary>
    public ResultTrack Changed(Func<int, ResultShape, ResultShape> change) =>
        new([.. Positions.Select((p, i) => p.Each(r => r with { Result = change(i, r.Result) }))], Counts, MayUseMore);

    /// <summary>The same results, sent inside a <c>TRY</c> that may take an error raised there and go on.</summary>
    public ResultTrack Taken() =>
        Positions.All(p => p.All(r => r.ErrorMayBeTaken)) ? this : new([.. Positions.Select(p => p.Each(r => r with { ErrorMayBeTaken = true }))], Counts, MayUseMore);

    /// <summary>Every result some path returns that may arrive, at any position.</summary>
    public IEnumerable<Produced> All => Positions.SelectMany(p => p).Where(p => !p.NeverArrives);

    /// <summary>
    /// What a client receives: the results that may arrive at each of its positions, and how few arrive. A refused result leaves its position here, and
    /// the ones after it move up, so one arrives at any position from its own less those before it that may be refused, to its own less those that surely are.
    /// </summary>
    public (IReadOnlyList<ProducedList> Positions, int Fewest) Received()
    {
        if (!Positions.Any(p => p.Any(r => r.RefusedBecause.Count > 0)))
            return (Positions, Counts.Min);

        var received = new List<ProducedList>();
        int fewest = 0, most = 0;
        var fewestByCount = new List<int> { 0 };
        foreach (var position in Positions)
        {
            foreach (var produced in position.Where(p => !p.NeverArrives))
            {
                for (var i = fewest; i <= most; i++)
                {
                    while (received.Count <= i)
                        received.Add(ProducedList.Empty);
                    received[i] = received[i].With(ProducedList.Of(produced));
                }
            }

            if (position.All(p => p.RefusedBecause.Count == 0))
                fewest++;
            if (!position.All(p => p.NeverArrives))
                most++;
            fewestByCount.Add(fewest);
        }

        return (received, Counts.Min(c => fewestByCount[c]));
    }

    public ResultTrack Join(ResultTrack other)
    {
        var positions = Positions;
        for (var i = 0; i < other.Positions.Count; i++)
        {
            if (positions.Count <= i)
                positions = positions.Add(ProducedList.Empty);
            positions = positions.SetItem(i, positions[i].With(other.Positions[i]));
        }

        return new ResultTrack(positions, Counts.Union(other.Counts), MayUseMore || other.MayUseMore);
    }

    /// <summary>Whether two tracks hold the same results at each position, in the same order, and the same counts.</summary>
    public bool Equals(ResultTrack? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (MayUseMore == other.MayUseMore && Counts.SetEquals(other.Counts) && Positions.Count == other.Positions.Count && Positions.Zip(other.Positions).All(p => p.First.SequenceEqual(p.Second))));

    public override bool Equals(object? obj) => Equals(obj as ResultTrack);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var position in Positions)
        {
            foreach (var produced in position)
                hash.Add(produced);
            hash.Add(-1);
        }

        foreach (var count in Counts)
            hash.Add(count);
        return hash.ToHashCode();
    }
}
