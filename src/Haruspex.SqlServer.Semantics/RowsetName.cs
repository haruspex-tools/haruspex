using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The name of an ordinary call that stands where the parser read a built-in rowset function, since the project's own object of that name is what the call runs, or may be
/// (<see cref="OwnRowsetFunctions"/>).
/// </summary>
/// <param name="builtIn">What the parser read, which goes back where another compatibility level has the function.</param>
/// <param name="unsettled">Why which of the two runs isn't known, in a sentence; null where it is the project's.</param>
internal sealed class RowsetName(TableReference builtIn, string? unsettled) : SchemaObjectName
{
    /// <summary>What the parser read.</summary>
    public TableReference BuiltIn { get; } = builtIn;

    /// <summary>Why which of the two runs isn't known, in a sentence; null where it is the project's.</summary>
    public string? Unsettled { get; } = unsettled;
}
