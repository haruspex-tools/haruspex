using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>A column a write stores a value in.</summary>
/// <param name="Name">The name the write knows it by: a view's or a CTE's own, where it writes through one.</param>
/// <param name="Table">The table it is a column of.</param>
/// <param name="Column">The table's column.</param>
internal sealed record StoredColumn(string Name, ITable Table, Column Column)
{
    /// <summary>
    /// The views on the way to the table, the one written first: the writes each has an <c>INSTEAD OF</c> trigger for, which runs in their place, and which of its columns this one is.
    /// </summary>
    public EquatableArray<(DmlEvents Instead, int Ordinal)> Views { get; init; } = [];

    /// <summary>
    /// Whether the server refuses a write that stores a value in this column after one in <paramref name="earlier"/>, as they are one column (264). One name twice always is. Two names are
    /// one column of the table, but where a trigger runs instead: there they are taken if they are two columns of the first view on the way that has one, whatever is underneath it (observed:
    /// <c>RefusedWriteObservationTests</c>).
    /// </summary>
    /// <param name="earlier">A column stored before it.</param>
    /// <param name="write">What the write does.</param>
    public bool Repeats(StoredColumn earlier, DmlEvents write) =>
        ReferenceEquals(earlier.Column, Column) && (IsNamedAs(earlier) || Triggered(write) is not { } ordinal || earlier.Triggered(write) == ordinal);

    /// <summary>Whether the write names this column as it names <paramref name="other"/>.</summary>
    private bool IsNamedAs(StoredColumn other) => string.Equals(other.Name, Name, StringComparison.Ordinal);

    /// <summary>Which column of the first view on the way with a trigger for <paramref name="write"/> this is, or null where none has one.</summary>
    private int? Triggered(DmlEvents write) => Views.Where(v => (v.Instead & write) != DmlEvents.None).Select(v => (int?)v.Ordinal).FirstOrDefault();

    /// <summary>The first column stored a second time, by its place, and the place it was stored first; null where each is stored once.</summary>
    /// <param name="stored">The columns, in the order they are stored.</param>
    /// <param name="write">What the write does.</param>
    /// <param name="byName">Whether to look only for one name written twice.</param>
    public static (int First, int Second)? Twice(IReadOnlyList<StoredColumn> stored, DmlEvents write, bool byName = false)
    {
        for (var i = 1; i < stored.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (stored[i].Repeats(stored[j], write) && (!byName || stored[i].IsNamedAs(stored[j])))
                    return (j, i);
            }
        }

        return null;
    }
}
