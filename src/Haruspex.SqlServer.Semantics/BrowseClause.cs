using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>FOR BROWSE</c> that isn't on a <c>SELECT</c> statement that returns its rows, which SQL Server refuses as it parses the text, over a
/// missing table too, with an error for each place (observed: <c>For_browse_is_refused_wherever_it_isn_t_on_a_select_that_returns_its_rows</c>).
/// </summary>
/// <remarks>
/// Where parentheses make it a syntax error (156), inside them on a statement's own query and after them anywhere else, the parser
/// refuses the file too, as it does one in an <c>INSERT</c>.
/// </remarks>
public static class BrowseClause
{
    /// <summary>The first refused <c>FOR BROWSE</c> in <paramref name="definition"/>, reached or not, and where it stands; null where there is none.</summary>
    /// <param name="definition">A module's statements, a view's or inline function's query, or a query file's statements.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder(definition is StatementList);
        definition.Accept(finder);
        return finder.Found;
    }

    /// <param name="statements">Whether it reads statements; a view's or inline function's query is no statement of its own.</param>
    private sealed class Finder(bool statements) : TSqlFragmentVisitor
    {
        /// <summary>The queries that are a statement's own, each visited after its statement.</summary>
        private readonly HashSet<QueryExpression> ofStatements = [];

        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(CursorDefinition node)
        {
            // Found before its SELECT is visited, whose own refusal is at the same place and so isn't taken.
            // On a set operation 2022 gives what it gives of a statement's own (observed: An_unread_cte_or_for_browse_is_refused_in_every_kind_that_holds_the_statement).
            if (node.Select is not null)
                Statement(node.Select, ModuleRefusal.Browse("closes a cursor's query", Unwrapped(node.Select) is BinaryQueryExpression ? ModuleRefusal.ByVersion("198", 16907) : "16907"));
        }

        public override void Visit(SelectStatement node)
        {
            if (!statements)
                return;
            Statement(node, Unwrapped(node) switch
            {
                BinaryQueryExpression => ModuleRefusal.Browse("closes a set operation", "198"),
                _ when node.Into is not null => ModuleRefusal.Browse("closes a SELECT INTO", "171"),
                QuerySpecification specification when specification.SelectElements.Any(e => e is SelectSetVariable) => ModuleRefusal.Browse("closes a SELECT that sets a variable", "114"),
                _ => null,
            });
        }

        public override void Visit(QueryExpression node)
        {
            if (!ofStatements.Contains(node))
                Add(node, ModuleRefusal.Browse("isn't on a SELECT statement of its own", "176"));
        }

        /// <summary>The query of a statement, without the parentheses around it.</summary>
        private static QueryExpression Unwrapped(SelectStatement node)
        {
            var query = node.QueryExpression;
            while (query is QueryParenthesisExpression parenthesis)
                query = parenthesis.QueryExpression;
            return query;
        }

        private void Statement(SelectStatement select, ModuleRefusal? refused)
        {
            ofStatements.Add(select.QueryExpression);
            if (refused is not null)
                Add(select.QueryExpression, refused);
        }

        private void Add(QueryExpression query, ModuleRefusal refused)
        {
            if (query.ForClause is BrowseForClause clause && (Found is not { } found || clause.StartOffset < found.Offset))
                Found = (refused, clause.StartOffset);
        }
    }
}
