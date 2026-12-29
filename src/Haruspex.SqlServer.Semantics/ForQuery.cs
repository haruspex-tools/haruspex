using Haruspex.Diagnostics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A query that <c>FOR XML</c> or <c>FOR JSON</c> closes, whose text SQL Server checks as it creates the module.</summary>
/// <param name="Syntax">The query the clause closes, as written.</param>
/// <param name="Query">It without parentheses, or the first query of a statement's own set operation (<paramref name="Combined"/>).</param>
/// <param name="Relation">The derived table or CTE it is, such as <c>derived table j</c>; null for any other place.</param>
/// <param name="Combined">Whether the clause closes a set operation, which only a statement's own can.</param>
/// <param name="Namespaces">Whether its statement has a <c>WITH XMLNAMESPACES</c>, which counts in every document of it.</param>
/// <param name="Sent">Whether it is what a statement of a query file sends as text, without <c>TYPE</c>, of which some is checked only as the rows come.</param>
public sealed record ForQuery(QueryExpression Syntax, QuerySpecification Query, string? Relation, bool Combined, bool Namespaces, bool Sent)
{
    /// <summary>The clause.</summary>
    public ForClause Clause => Syntax.ForClause;

    /// <summary>What a refusal calls the clause: <c>the FOR JSON of its derived table j</c>, or where its query is.</summary>
    /// <param name="at">Where the query starts.</param>
    public string Shown(SourceLocation at) =>
        $"the {(Clause is XmlForClause ? "FOR XML" : "FOR JSON")} of its {Relation ?? $"query at {at}"}";
}
