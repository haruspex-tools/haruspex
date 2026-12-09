namespace Haruspex.SqlServer.Model;

/// <summary>
/// What kind of graph table a table is, which decides the pseudo-columns it has: a node table's <c>$node_id</c>, and an edge
/// table's <c>$edge_id</c>, <c>$from_id</c> and <c>$to_id</c>, which no other table has (observed: Msg 207). A folder reads it
/// from <c>AS NODE</c> and <c>AS EDGE</c>; a DACPAC, built or extracted, from the table's <c>IsNode</c> and <c>IsEdge</c>.
/// </summary>
public enum GraphKind
{
    /// <summary>Not a graph table.</summary>
    None,

    /// <summary>A node table, <c>AS NODE</c>.</summary>
    Node,

    /// <summary>An edge table, <c>AS EDGE</c>.</summary>
    Edge,
}
