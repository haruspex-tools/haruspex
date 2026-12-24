using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The columns a module's expressions read, each with what it binds to where it stands, as <see cref="ExpressionsAtCreate"/> comes to them:
/// a refusal of a whole clause rests on which columns it reads, in its subqueries too.
/// </summary>
/// <param name="binder">The binder of the module.</param>
internal sealed class ColumnReads(Binder binder) : ICreateCheck
{
    /// <summary>In the order they are written, which is not quite the order they are come to.</summary>
    private readonly List<(ColumnReferenceExpression Column, Resolution To)> read = [];

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (node is ColumnReferenceExpression { ColumnType: ColumnType.Regular } column)
            read.Insert(From(column.StartOffset), (column, binder.Resolve(column, scope.Bound)));
    }

    /// <summary>The columns read inside <paramref name="fragment"/>, in the order they are written, and what each binds to.</summary>
    /// <param name="fragment">A clause or an expression that has been gone through.</param>
    public IReadOnlyList<(ColumnReferenceExpression Column, Resolution To)> In(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        return read[From(fragment.StartOffset)..From(fragment.StartOffset + fragment.FragmentLength)];
    }

    /// <summary>The index of the first column read at <paramref name="offset"/> or after it.</summary>
    private int From(int offset)
    {
        var (low, high) = (0, read.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (read[middle].Column.StartOffset < offset)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    /// <summary>The source of a query a column is read from, or null where that isn't sure.</summary>
    /// <param name="column">What the column binds to.</param>
    public static BoundSource? SourceOf(Resolution column) => column switch
    {
        TableColumn { Source: var source } => source,
        RelationColumn { Source: var source, Ordinal: >= 0 } => source,
        _ => null,
    };
}
