namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A graph table's pseudo-column: <c>$node_id</c> of a node table, and <c>$edge_id</c>, <c>$from_id</c> and <c>$to_id</c> of an
/// edge table, which stand for columns the server names when it creates the table and computes from hidden ones.
/// </summary>
public enum GraphPseudoColumn
{
    /// <summary><c>$node_id</c>, a node table's.</summary>
    NodeId,

    /// <summary><c>$edge_id</c>, an edge table's.</summary>
    EdgeId,

    /// <summary><c>$from_id</c>, an edge table's: the node it starts at.</summary>
    FromId,

    /// <summary><c>$to_id</c>, an edge table's: the node it ends at.</summary>
    ToId,
}
