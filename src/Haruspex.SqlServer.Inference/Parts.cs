using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>What an expression has in it that SQL Server doesn't take everywhere, each outside any subquery.</summary>
internal sealed class Parts : TSqlFragmentVisitor
{
    private Parts()
    {
    }

    /// <summary>The subqueries, outermost.</summary>
    public List<ScalarSubquery> Subqueries { get; } = [];

    /// <summary>The aggregates that aren't over a window.</summary>
    public List<FunctionCall> Aggregates { get; } = [];

    /// <summary>The columns read by name.</summary>
    public List<ColumnReferenceExpression> Columns { get; } = [];

    /// <summary>Whether a function has an <c>OVER</c>.</summary>
    public bool HasWindow { get; private set; }

    /// <summary>Whether a method is called on a value, as <c>x.value(…)</c>, or a function that belongs to a type or a schema that isn't known here to be a function's.</summary>
    public bool HasMethod { get; private set; }

    /// <summary>Whether a column is named by a keyword, such as <c>IDENTITYCOL</c>, which isn't followed.</summary>
    public bool OtherColumns { get; private set; }

    /// <summary>What <paramref name="expression"/> has.</summary>
    /// <param name="expression">An expression.</param>
    public static Parts Of(TSqlFragment expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var parts = new Parts();
        expression.Accept(parts);
        return parts;
    }

    /// <inheritdoc/>
    public override void ExplicitVisit(ScalarSubquery node) => Subqueries.Add(node);

    /// <inheritdoc/>
    public override void Visit(FunctionCall node)
    {
        HasWindow |= node?.OverClause is not null;
        HasMethod |= node?.CallTarget is ExpressionCallTarget or UserDefinedTypeCallTarget || (node?.CallTarget is MultiPartIdentifierCallTarget && XmlMethods.Named(node.FunctionName.Value) is not null);
        if (node is not null && Typer.IsAggregate(node))
            Aggregates.Add(node);
    }

    /// <inheritdoc/>
    public override void Visit(ColumnReferenceExpression node)
    {
        if (node?.ColumnType == ColumnType.Regular)
            Columns.Add(node);
        OtherColumns |= node?.ColumnType is not (ColumnType.Regular or ColumnType.Wildcard);
    }
}
