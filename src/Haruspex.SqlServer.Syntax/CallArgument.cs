using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>What a call gives one parameter of a procedure (<see cref="Renaming.Arguments"/>).</summary>
/// <param name="Text">What it is, when it is written as a literal.</param>
/// <param name="IsNull">Whether it is null, or left to its default, which is null.</param>
/// <param name="Value">What the call writes; null where it gives the parameter nothing.</param>
public readonly record struct CallArgument(string? Text, bool IsNull, ScalarExpression? Value = null);
