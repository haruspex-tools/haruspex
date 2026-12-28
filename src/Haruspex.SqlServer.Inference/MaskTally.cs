using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How many masked values a typer's expressions have given, and the column the last came from: how an expression tells that one
/// of its operands was masked, whatever rule typed it (<see cref="Typer.Expression"/>). It only counts. An expression reads the
/// count before its operands are typed and after, and the column only when the count moved, which an operand of its own moved; so
/// what any read gives depends only on that read, never on what was read before. It also keeps, for each expression being typed,
/// innermost last, which expressions its rule read, so that the operands the rule didn't read can be read for their masks alone.
/// </summary>
internal sealed class MaskTally
{
    /// <summary>How many masked values have been given.</summary>
    public int Count { get; private set; }

    /// <summary>The masked column the last one came from; null before any.</summary>
    public string? Last { get; private set; }

    /// <summary>Counts a masked value from <paramref name="column"/>.</summary>
    public void Add(string column)
    {
        Count++;
        Last = column;
    }

    private readonly List<List<ScalarExpression>> open = [];

    /// <summary>Opens the list of what is read for an expression about to be typed, which the expression around it reads.</summary>
    public void Open(ScalarExpression expression)
    {
        if (open.Count > 0)
            open[^1].Add(expression);
        open.Add([]);
    }

    /// <summary>Closes the innermost list, giving what was read for its expression.</summary>
    public IReadOnlyList<ScalarExpression> Close()
    {
        var read = open[^1];
        open.RemoveAt(open.Count - 1);
        return read;
    }
}
