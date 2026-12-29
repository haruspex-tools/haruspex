using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>A set operation, <c>UNION ALL</c> being one of its own.</summary>
/// <param name="Type">The operation.</param>
/// <param name="All">Whether it is written with <c>ALL</c>.</param>
internal sealed record SetKind(BinaryQueryExpressionType Type, bool All);
