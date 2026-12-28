using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// XML's <c>nodes()</c> in FROM or APPLY, <c>CROSS APPLY o.lines.nodes('/lines/line') AS i(n)</c> or <c>FROM @x.nodes('/r/i')
/// AS t(c)</c>: a row for each node its path finds in <see cref="Target"/>, with one column, the one its column list names. The
/// parser reads the first form as a call of a function named by the parts before <c>nodes</c>; its column list tells it apart,
/// since a function's is refused (317), and <c>nodes()</c> without one is refused too (208: observed). Why:
/// docs/decisions/0137-xml-s-nodes-query-for-xml-and-openxml-are-typed-as-the-server-gives-them.md.
/// </summary>
/// <param name="Syntax">The call: a <see cref="SchemaObjectFunctionTableReference"/> or a <see cref="VariableMethodCallTableReference"/>.</param>
/// <param name="Target">The value it is called on: a column reference made of the parts before <c>nodes</c>, or the variable.</param>
/// <param name="Path">Its arguments, as written.</param>
/// <param name="Arguments">The scope its target is read in: the enclosing query's, or an APPLY's left input's.</param>
/// <param name="Columns">The one column its column list names; null when the list names another number, which the server refuses (8159).</param>
public sealed record XmlNodesCall(TableReference Syntax, ScalarExpression Target, EquatableArray<ScalarExpression> Path, QueryScope Arguments, EquatableArray<string>? Columns)
    : RelationSymbol(Alias(Syntax), Columns)
{
    /// <summary>
    /// The column <c>nodes()</c> is called on, made of the parts of the name before it (<c>x</c>, <c>o.x</c>, <c>dbo.o.x</c>),
    /// placed where they are so that it binds and is located as written; null when the call is a function's, or there are none, or more than a column has.
    /// </summary>
    /// <param name="call">A call in FROM, as the parser reads it.</param>
    public static ColumnReferenceExpression? TargetOf(SchemaObjectFunctionTableReference call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var name = call.SchemaObject;
        var parts = name.Identifiers.Take(name.Identifiers.Count - 1).ToList();
        if (call.Columns.Count == 0 || XmlMethods.Named(name.BaseIdentifier.Value) != XmlMethod.Nodes || parts.Count is < 1 or > 3)
            return null;
        var identifier = new MultiPartIdentifier
        {
            FirstTokenIndex = parts[0].FirstTokenIndex,
            LastTokenIndex = parts[^1].LastTokenIndex,
            ScriptTokenStream = name.ScriptTokenStream,
        };
        foreach (var part in parts)
            identifier.Identifiers.Add(part);
        return new ColumnReferenceExpression
        {
            ColumnType = ColumnType.Regular,
            MultiPartIdentifier = identifier,
            FirstTokenIndex = identifier.FirstTokenIndex,
            LastTokenIndex = identifier.LastTokenIndex,
            ScriptTokenStream = name.ScriptTokenStream,
        };
    }

    /// <summary>The name it is read by: its alias, which the server requires with the column list.</summary>
    private static string Alias(TableReference? syntax) => (syntax as TableReferenceWithAlias)?.Alias?.Value ?? "nodes()";
}
