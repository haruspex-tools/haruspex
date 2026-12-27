using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// <c>FOR XML</c> (6819) or <c>FOR JSON</c> (13602) on a cursor's query or a <c>SELECT INTO</c>, which SQL Server refuses as it parses the text, over a missing
/// table and after a set operation too: both take rows, and the clause gives one document (observed:
/// <c>A_document_for_a_cursor_or_a_select_into_is_refused</c>). In a subquery of either it is a value, and the server takes it.
/// </summary>
public static class DocumentForRows
{
    /// <summary>The first in <paramref name="definition"/>, reached or not, and where the clause starts; null where there is none.</summary>
    /// <param name="definition">A module's statements, or a query file's.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder();
        definition.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(CursorDefinition node) => Add(node.Select?.QueryExpression, "a cursor's query");

        public override void Visit(SelectStatement node)
        {
            if (node.Into is not null)
                Add(node.QueryExpression, "a SELECT INTO");
        }

        private void Add(QueryExpression? query, string place)
        {
            // A statement's clause is on the whole of its query, whatever its set operations and parentheses.
            if (query?.ForClause is { } clause and (XmlForClause or JsonForClause) && (Found is not { } found || clause.StartOffset < found.Offset))
                Found = (ModuleRefusal.DocumentForRows(place, clause is XmlForClause), clause.StartOffset);
        }
    }
}
