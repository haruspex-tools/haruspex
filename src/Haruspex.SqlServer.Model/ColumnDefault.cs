using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Model;

/// <summary>The <c>DEFAULT</c> a <c>CREATE TABLE</c> gives one of its columns (<see cref="Table.Defaults"/>).</summary>
/// <param name="Column">The column's name.</param>
/// <param name="Expression">The default, as ScriptDom parsed it.</param>
public sealed record ColumnDefault(string Column, ScalarExpression Expression);
