using Haruspex.Diagnostics;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>SQL that a script or a module's body runs from a string.</summary>
/// <param name="Text">The SQL.</param>
/// <param name="Span">The statement or the module that holds the string, whose file its places are in.</param>
/// <param name="InBody">Whether that is a module's body.</param>
/// <param name="IsDeployed">Whether it is in a deployment script.</param>
internal sealed record RanText(RunText Text, SourceSpan Span, bool InBody, bool IsDeployed);
