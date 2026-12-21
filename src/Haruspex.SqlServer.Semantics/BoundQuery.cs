using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A query expression, bound: each query specification in it with its scope (<see cref="BoundSpecification"/>), set
/// operations and parentheses around them. Its derived tables, <c>APPLY</c> sides and argument lists are bound inside its
/// scopes' sources, so the whole is a tree.
/// </summary>
/// <remarks>A closed hierarchy: <see cref="BoundSpecification"/>, <see cref="BoundSetOperation"/>, <see cref="BoundParenthesis"/>.</remarks>
public abstract record BoundQuery
{
    private protected BoundQuery()
    {
    }

    /// <summary>The query expression as written.</summary>
    public abstract QueryExpression Syntax { get; }

    /// <summary>
    /// Its columns' names, one per column and null for a column without one, as SQL Server names them: an alias, <c>$action</c>,
    /// or a column reference's last part; a set operation's are its first query's. Null when a <c>SELECT *</c> can't be expanded
    /// (<see cref="Binder.Star"/>).
    /// </summary>
    public abstract EquatableArray<string?>? Names { get; }

    /// <summary>
    /// The names a relation over this query has before its column list: <see cref="Names"/>, but one column without a name for a
    /// query that ends in <c>FOR XML</c> or <c>FOR JSON</c>, whatever its select list holds (observed:
    /// Each_derived_table_cte_or_values_list_whose_columns_are_not_each_named_once_is_refused_at_create); null where a <c>FOR</c> clause closes a set
    /// operation, which SQL Server refuses there (1086), or stands inside parentheses, which isn't observed.
    /// </summary>
    public EquatableArray<string?>? RelationNames => Syntax switch
    {
        QuerySpecification { ForClause: not null } => [null],
        _ when HasFor(Syntax) => null,
        _ => Names,
    };

    private static bool HasFor(QueryExpression query) => query.ForClause is not null || query switch
    {
        BinaryQueryExpression binary => HasFor(binary.FirstQueryExpression) || HasFor(binary.SecondQueryExpression),
        QueryParenthesisExpression parenthesis => HasFor(parenthesis.QueryExpression),
        _ => false,
    };

    /// <summary>
    /// Whether this query reads <paramref name="relation"/> in a FROM: a source of one of its scopes, its derived tables' and
    /// <c>APPLY</c> sides' included. A recursive CTE's members are told apart so: those that read the CTE are its recursive
    /// members (SQL Server refuses a recursive reference anywhere else, such as a subquery).
    /// </summary>
    /// <param name="relation">The relation, as binding gave it.</param>
    public bool Reads(RelationSymbol relation) => this switch
    {
        BoundSpecification specification => specification.Scope.Sources.Any(s => s.Target is RelationTarget { Relation: var read }
            && (ReferenceEquals(read, relation) || (read is DerivedTable derived && derived.Query.Reads(relation)))),
        BoundSetOperation operation => operation.First.Reads(relation) || operation.Second.Reads(relation),
        BoundParenthesis parenthesis => parenthesis.Inner.Reads(relation),
    };

    /// <summary>
    /// The names of a relation over this query: <paramref name="columnList"/> when there is one, else <see cref="RelationNames"/>; null
    /// when they can't be listed, as SQL Server refuses a relation whose columns are not each named once (8155, 4506) or a
    /// column list of another length (8158). Two names count as one where the collation surely takes one for the other; where it
    /// only may, the relation exists only in a database that tells them apart, and is listed as that one reads it.
    /// </summary>
    /// <param name="columnList">The relation's own column list, empty when it has none.</param>
    /// <param name="compared">How the database compares names.</param>
    public EquatableArray<string>? Listed(IReadOnlyList<string> columnList, NameComparison compared)
    {
        ArgumentNullException.ThrowIfNull(columnList);
        ArgumentNullException.ThrowIfNull(compared);
        if (RelationNames is not { } names)
            return null;
        var listed = columnList.Count > 0 ? [.. columnList] : names;
        var twice = listed.Select((a, i) => a is not null && listed.Skip(i + 1).Any(b => b is not null && compared.Compare(a, b) == NameMatch.Same));
        if (listed.Count != names.Count || listed.Any(string.IsNullOrEmpty) || twice.Any(t => t))
            return null;
        return [.. listed.OfType<string>()];
    }
}
