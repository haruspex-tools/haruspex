using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Graph;

/// <summary>A DDL trigger that another database's project defines, on the server or on that database, and a statement of a body fires.</summary>
/// <param name="Body">The body.</param>
/// <param name="Database">The database, as the project read first names it; null for that project's own.</param>
/// <param name="Trigger">The trigger.</param>
/// <param name="At">Where the statement is.</param>
/// <param name="IsDynamic">Whether the statement is in SQL that is run from a string.</param>
internal sealed record FiredElsewhere(ReadBody Body, string? Database, DdlTrigger Trigger, SourceLocation At, bool IsDynamic);
