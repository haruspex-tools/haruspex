using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What ScriptDom calls each pseudo-column, and how T-SQL writes it.</summary>
public static class GraphPseudoColumns
{
    /// <summary>The pseudo-column a column reference is, or null for any other reference.</summary>
    /// <param name="type">The reference's column type.</param>
    public static GraphPseudoColumn? Of(ColumnType type) => type switch
    {
        ColumnType.PseudoColumnGraphNodeId => GraphPseudoColumn.NodeId,
        ColumnType.PseudoColumnGraphEdgeId => GraphPseudoColumn.EdgeId,
        ColumnType.PseudoColumnGraphFromId => GraphPseudoColumn.FromId,
        ColumnType.PseudoColumnGraphToId => GraphPseudoColumn.ToId,
        _ => null,
    };

    /// <summary>The pseudo-column as T-SQL writes it, <c>$node_id</c> and the rest.</summary>
    /// <param name="column">The pseudo-column.</param>
    public static string Text(this GraphPseudoColumn column) => column switch
    {
        GraphPseudoColumn.NodeId => "$node_id",
        GraphPseudoColumn.EdgeId => "$edge_id",
        GraphPseudoColumn.FromId => "$from_id",
        _ => "$to_id",
    };
}
