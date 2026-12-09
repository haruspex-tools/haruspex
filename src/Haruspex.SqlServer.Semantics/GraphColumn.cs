using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A graph table's pseudo-column, read through a source in scope that reads the table itself.</summary>
/// <param name="Source">The source.</param>
/// <param name="Table">The source's table: a node table for <c>$node_id</c>, an edge table for the others.</param>
/// <param name="Column">Which pseudo-column.</param>
public sealed record GraphColumn(BoundSource Source, Table Table, GraphPseudoColumn Column) : Resolution;
