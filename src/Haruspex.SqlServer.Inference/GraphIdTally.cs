namespace Haruspex.SqlServer.Inference;

/// <summary>
/// For each expression a typer is typing, innermost last, how many graph ids the expressions it typed directly gave: how an
/// expression tells that an operand of its own was an id, whatever rule typed it (<see cref="Typer.Expression"/>). An expression
/// opens its count before its operands are typed and closes it after, so what any read gives depends only on that read, never on
/// what was read before.
/// </summary>
internal sealed class GraphIdTally
{
    private readonly List<int> open = [];

    /// <summary>Opens a count for an expression about to be typed.</summary>
    public void Open() => open.Add(0);

    /// <summary>Closes the innermost count, giving how many ids its expression's operands gave.</summary>
    public int Close()
    {
        var ids = open[^1];
        open.RemoveAt(open.Count - 1);
        return ids;
    }

    /// <summary>Counts an id given to the expression whose count is innermost, if any is open.</summary>
    public void Add()
    {
        if (open.Count > 0)
            open[^1]++;
    }
}
