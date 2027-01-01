using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Graph;

/// <summary>A DDL event that a statement of a body raises in another database.</summary>
/// <param name="Body">The body.</param>
/// <param name="Event">The event.</param>
/// <param name="At">Where the statement is.</param>
/// <param name="IsDynamic">Whether the statement is in SQL that is run from a string.</param>
internal sealed record RaisedElsewhere(ReadBody Body, RaisedEvent Event, SourceLocation At, bool IsDynamic);
