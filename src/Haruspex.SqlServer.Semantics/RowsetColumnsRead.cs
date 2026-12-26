using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which columns of an <c>OPENJSON</c> its statement may read. <c>OPENJSON</c> without <c>WITH</c> returns an element whole only in its column
/// <c>value</c>, and a column <c>AS JSON</c> only in itself, so a statement that never reads that column (<c>EXISTS (SELECT NULL FROM
/// OPENJSON(@p))</c>, <c>SELECT COUNT(*)</c>) keeps nothing whole (observed in
/// <c>An_openjson_whose_value_is_never_read_returns_nothing_of_a_key</c>). Whatever isn't sure not to read a column is taken to read it.
/// </summary>
public sealed class RowsetColumnsRead
{
    private readonly TSqlFragment scope;
    private readonly QuerySpecification? owner;
    private readonly string? alias;
    private readonly bool tested;
    private readonly bool pivoted;

    /// <summary>The columns <paramref name="statement"/> may read of <paramref name="source"/>.</summary>
    /// <param name="statement">The statement <paramref name="source"/> is in.</param>
    /// <param name="source">The <c>OPENJSON</c>.</param>
    public RowsetColumnsRead(TSqlStatement statement, OpenJsonTableReference source)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(source);
        var place = new Place(source);
        statement.Accept(place);

        // Its columns can be named only in the query whose FROM it is in, and in what is nested there. An UPDATE, a DELETE or a MERGE is no such
        // query, so there the whole statement is searched.
        (owner, tested, pivoted) = (place.Owner, place.Tested, place.Pivoted);
        scope = owner ?? (TSqlFragment)statement;
        alias = source.Alias?.Value;
    }

    /// <summary>Whether the statement may read <paramref name="column"/>: by its name, by a <c>*</c> that takes it in, or by a pivot, which groups by it.</summary>
    public bool May(string column)
    {
        if (pivoted)
            return true;
        var names = new Names(this, column);
        scope.Accept(names);
        return names.Found;
    }

    /// <summary>Whether a name qualified by <paramref name="qualifier"/> may be one of the source's.</summary>
    private bool MayBeOf(string? qualifier) => qualifier is null || alias is null || NameComparison.Server.May(qualifier, alias);

    /// <summary>Finds the innermost query whose <c>FROM</c> holds the source, whether it is directly an <c>EXISTS</c>'s, and whether a pivot reads it.</summary>
    private sealed class Place(OpenJsonTableReference source) : TSqlFragmentVisitor
    {
        private readonly Stack<QuerySpecification> queries = new();
        private readonly HashSet<QueryExpression> existence = new(ReferenceEqualityComparer.Instance);
        private int pivots;

        public QuerySpecification? Owner { get; private set; }

        public bool Tested { get; private set; }

        public bool Pivoted { get; private set; }

        public override void Visit(ExistsPredicate node)
        {
            if (node.Subquery?.QueryExpression is { } query)
                existence.Add(query);
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            queries.Push(node);
            base.ExplicitVisit(node);
            queries.Pop();
        }

        public override void ExplicitVisit(PivotedTableReference node)
        {
            pivots++;
            base.ExplicitVisit(node);
            pivots--;
        }

        public override void ExplicitVisit(UnpivotedTableReference node)
        {
            pivots++;
            base.ExplicitVisit(node);
            pivots--;
        }

        public override void Visit(OpenJsonTableReference node)
        {
            if (!ReferenceEquals(node, source))
                return;
            Pivoted = pivots > 0;
            if (queries.TryPeek(out var query))
                (Owner, Tested) = (query, existence.Contains(query));
        }
    }

    /// <summary>Finds what may read one column, but for a place that returns nothing of its value.</summary>
    private sealed class Names(RowsetColumnsRead read, string column) : TSqlFragmentVisitor
    {
        private readonly HashSet<TSqlFragment> passed = new(ReferenceEqualityComparer.Instance);

        public bool Found { get; private set; }

        public override void Visit(QuerySpecification node)
        {
            // EXISTS asks only whether there is a row, so what its own query lists is never read.
            if (!read.tested || !ReferenceEquals(node, read.owner))
                return;
            foreach (var element in node.SelectElements)
            {
                if (element is SelectStarExpression)
                    passed.Add(element);
                else if (element is SelectScalarExpression { Expression: ColumnReferenceExpression listed })
                    passed.Add(listed);
            }
        }

        // Whether it is NULL, or JSON, says nothing else of the value.
        public override void Visit(BooleanIsNullExpression node) => Pass(node.Expression);

        public override void Visit(FunctionCall node)
        {
            if (node.CallTarget is not null || node.Parameters.Count == 0)
                return;
            var aggregate = BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Aggregate);
            if (BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsJson)
                Pass(node.Parameters[0]);
            else if ((aggregate == AggregateFunctions.Count || aggregate == AggregateFunctions.CountBig) && node.Parameters[0] is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard })
                Pass(node.Parameters[0]);
        }

        private void Pass(ScalarExpression? expression)
        {
            while (expression is ParenthesisExpression parenthesis)
                expression = parenthesis.Expression;
            if (expression is ColumnReferenceExpression named)
                passed.Add(named);
        }

        // A * with no qualifier is of its own query's FROM.
        public override void Visit(SelectStarExpression node)
        {
            if (!passed.Contains(node))
                Found |= node.Qualifier is { Identifiers: [.., var qualifier] } ? read.MayBeOf(qualifier.Value) : read.owner?.SelectElements.Contains(node) == true;
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (passed.Contains(node))
                return;

            // CHECKSUM(*) and its like read every column.
            if (node.ColumnType == ColumnType.Wildcard)
                Found = true;
            else if (node.MultiPartIdentifier is { } name)
                Named(name);
        }

        // A method of a column's value: x.doc.modify(…).
        public override void Visit(MultiPartIdentifierCallTarget node) => Named(node.MultiPartIdentifier);

        private void Named(MultiPartIdentifier name)
        {
            if (name.Identifiers is [.., var last] && NameComparison.Server.May(last.Value, column))
                Found |= read.MayBeOf(name.Identifiers.Count > 1 ? name.Identifiers[^2].Value : null);
        }
    }
}
