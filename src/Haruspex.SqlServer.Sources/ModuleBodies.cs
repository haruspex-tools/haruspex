using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The definitions of a script's procedures, functions and triggers, whose bodies may run at any time, by where they are: a
/// statement is asked of once each, so the one around it is found by halving, not by asking every one.
/// </summary>
/// <param name="definitions">The definitions, in the order they are written; no two overlap, since each is a batch of its own.</param>
internal sealed class ModuleBodies(IReadOnlyList<TSqlStatement> definitions)
{
    /// <summary>The definition <paramref name="statement"/> is inside of, or is; null when there is none.</summary>
    public TSqlStatement? Around(TSqlStatement statement)
    {
        var (low, high) = (0, definitions.Count - 1);
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var definition = definitions[middle];
            if (statement.StartOffset < definition.StartOffset)
                high = middle - 1;
            else if (statement.StartOffset >= definition.StartOffset + definition.FragmentLength)
                low = middle + 1;
            else
                return definition;
        }

        return null;
    }

    /// <summary>Whether <paramref name="statement"/> is inside a definition, and not one itself.</summary>
    public bool Holds(TSqlStatement statement) => Around(statement) is { } definition && !ReferenceEquals(definition, statement);
}
