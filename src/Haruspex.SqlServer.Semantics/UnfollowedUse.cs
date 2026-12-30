using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Semantics;

/// <summary>Something a fragment does that names can't show: what it reaches isn't known.</summary>
/// <param name="Reason">Why.</param>
/// <param name="What">What it is, in ScriptDom's or SQL Server's words, never the text of a string: a type of node, a property, a function's name.</param>
/// <param name="At">Where it is.</param>
/// <param name="Statement">Where the innermost statement that holds it is.</param>
public sealed record UnfollowedUse(UnfollowedReason Reason, string What, SourceLocation At, SourceLocation Statement);
