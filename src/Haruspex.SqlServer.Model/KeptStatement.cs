using Haruspex.Diagnostics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Model;

/// <summary>A statement of the source, as it was parsed: a table's definition, a foreign key added to one, an index, a security policy.</summary>
/// <param name="Span">Where it is; every position inside it is in this span's file.</param>
/// <param name="Statements">The statement, alone in its list.</param>
/// <param name="IsDeployed">Whether it is in a deployment script, whose statements define nothing the model takes and may or may not leave what they say.</param>
public sealed record KeptStatement(SourceSpan Span, StatementList Statements, bool IsDeployed)
{
    /// <summary>Whether no script has it: it says what an element of a package is, and its place is the element's.</summary>
    public bool IsElement { get; init; }
}
