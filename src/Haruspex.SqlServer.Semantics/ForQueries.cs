using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The queries whose <c>FOR XML</c> or <c>FOR JSON</c> SQL Server checks at CREATE, and what it finds wrong with them (decision 0234).
/// </summary>
/// <remarks>
/// The document of a statement's own query is checked only when the statement runs, so the module is created; that of any other
/// query, a view's or inline function's own included, is a value or a relation, and is checked at CREATE. So is a statement's own with
/// <c>FOR XML …, TYPE</c>, that of a set operation too (observed: <c>An_auto_document_with_no_table_is_refused_at_create_unless_it_is_a_statement_s_own</c>,
/// <c>A_statement_s_own_document_is_checked_at_create_with_type</c>).
/// </remarks>
public static class ForQueries
{
    /// <summary>Those queries, in the order they start. A set operation is one of them only as a statement's own: elsewhere a clause on one of its queries refuses the module as the text is parsed, or is that query's alone (<see cref="SetOperationFor"/>), which is then here.</summary>
    /// <param name="definition">A module's statements, a view's or inline function's query, or a query file's statements.</param>
    /// <param name="own">
    /// Whether to give a statement's own document too, which the server checks as it compiles a query file and not as it creates a module (observed: <c>QueryFileRefusalObservationTests</c>).
    /// </param>
    public static IReadOnlyList<ForQuery> Of(TSqlFragment definition, bool own = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder(definition is StatementList, own);
        definition.Accept(finder);
        return finder.Found;
    }

    /// <summary>
    /// The built-in rowset functions that are all a query's <c>FROM</c> holds, empty where it has no <c>FROM</c>: none of them is a table to
    /// <c>AUTO</c>, which SQL Server then refuses, 6800 for XML and 13600 for JSON. Null where the <c>FROM</c> holds anything else.
    /// </summary>
    /// <param name="query">The query <c>AUTO</c> closes.</param>
    public static IReadOnlyList<string>? NoTables(QuerySpecification query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rowsets = new List<string>();
        return query.FromClause is null || query.FromClause.TableReferences.All(Rowset) ? rowsets : null;

        bool Rowset(TableReference source)
        {
            switch (source)
            {
                case JoinTableReference join:
                    return Rowset(join.FirstTableReference) && Rowset(join.SecondTableReference);
                case JoinParenthesisTableReference { Join: { } inside }:
                    return Rowset(inside);
                case OpenJsonTableReference:
                    rowsets.Add(RowsetFunctions.OpenJson.Name.ToUpperInvariant());
                    return true;
                case AIGenerateChunksTableReference:
                    rowsets.Add(RowsetFunctions.AiGenerateChunks.Name.ToUpperInvariant());
                    return true;
                case GlobalFunctionTableReference { Name.Value: var name } when BuiltInFunctions.Named(name, FunctionForm.Rowset) is { } function:
                    rowsets.Add(function.Name.ToUpperInvariant());
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>Whether <paramref name="clause"/> is <c>FOR XML AUTO</c> or <c>FOR JSON AUTO</c>.</summary>
    /// <param name="clause">A FOR clause.</param>
    public static bool IsAuto(ForClause clause) => clause switch
    {
        XmlForClause xml => xml.Options.Any(o => o.OptionKind == XmlForClauseOptions.Auto),
        JsonForClause json => json.Options.Any(o => o.OptionKind == JsonForClauseOptions.Auto),
        _ => false,
    };

    /// <param name="statements">Whether it reads statements; a view's or inline function's query is no statement of its own.</param>
    /// <param name="own">Whether it gives a statement's own document.</param>
    private sealed class Finder(bool statements, bool own) : TSqlFragmentVisitor
    {
        private readonly HashSet<QueryExpression> ofStatements = [];

        private readonly HashSet<QueryExpression> sent = [];

        private readonly HashSet<SelectStatement> ofCursors = [];

        private readonly Dictionary<QueryExpression, string> relations = [];

        /// <summary>Where the last statement with a <c>WITH XMLNAMESPACES</c> ends; none stands inside another.</summary>
        private int namespacesUntil;

        public List<ForQuery> Found { get; } = [];

        // A cursor's query and a SELECT INTO can't have the clause at all (DocumentForRows); the parser takes none in an INSERT.
        public override void Visit(CursorDefinition node)
        {
            if (node.Select is not null)
                ofCursors.Add(node.Select);
        }

        public override void Visit(StatementWithCtesAndXmlNamespaces node)
        {
            if (node.WithCtesAndXmlNamespaces?.XmlNamespaces is not null)
                namespacesUntil = node.StartOffset + node.FragmentLength;
        }

        public override void Visit(SelectStatement node)
        {
            if (!statements || node.QueryExpression is null)
                return;
            var checkedAtCreate = node.Into is null && !ofCursors.Contains(node)
                && (own || (node.QueryExpression.ForClause is XmlForClause xml && xml.Options.Any(o => o.OptionKind == XmlForClauseOptions.Type)));
            if (!checkedAtCreate)
                ofStatements.Add(node.QueryExpression);
            else if (node.QueryExpression.ForClause is not XmlForClause { Options: var options } || options.All(o => o.OptionKind != XmlForClauseOptions.Type))
                sent.Add(node.QueryExpression);
        }

        public override void Visit(QueryDerivedTable node) => relations[ForClauses.Unwrapped(node.QueryExpression)] = $"derived table {ModuleRefusal.Shown(node.Alias?.Value ?? "")}";

        public override void Visit(CommonTableExpression node) => relations[ForClauses.Unwrapped(node.QueryExpression)] = $"CTE {ModuleRefusal.Shown(node.ExpressionName.Value)}";

        public override void Visit(QueryExpression node)
        {
            if (node.ForClause is not (XmlForClause or JsonForClause) || ofStatements.Contains(node))
                return;
            var query = node;
            var combined = false;
            while (query is QueryParenthesisExpression or BinaryQueryExpression)
            {
                combined |= query is BinaryQueryExpression;
                query = query is BinaryQueryExpression set ? set.FirstQueryExpression : ((QueryParenthesisExpression)query).QueryExpression;
            }

            if (query is QuerySpecification specification)
                Found.Add(new ForQuery(node, specification, relations.GetValueOrDefault(node), combined, node.StartOffset < namespacesUntil, sent.Contains(node)));
        }
    }
}
