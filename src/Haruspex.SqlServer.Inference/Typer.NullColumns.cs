using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What the server takes for the NULL literal (BareNull), where a value is typed: a rule for a NULL written holds for each. Whether a column is one
// depends on the scope it is read in, and what the server folds is asked of an expression alone, so the columns that are found are kept.
internal sealed partial class Typer
{
    /// <summary>
    /// Whether <paramref name="expression"/> is the NULL literal to the server: written, or a column that is only NULL, or made of such. The columns
    /// are those <see cref="FindNullColumns"/> found, which <see cref="Selected"/> does before it reads an expression.
    /// </summary>
    private bool IsNullLiteral(ScalarExpression? expression) => NullLiteralOrNot(expression) is true;

    private bool? NullLiteralOrNot(ScalarExpression? expression) => Inference.BareNull.Is(expression, NullLiteralOrNot, IsNullColumn);

    /// <summary>Whether <paramref name="expression"/> is <c>NULL</c> as written, or a column that is only NULL, which folds as one (observed:
    /// <c>A_column_that_is_only_null_is_typed_as_the_null_literal_is</c>).</summary>
    private bool IsNullOrNullColumn(ScalarExpression expression) => Strip(expression) is NullLiteral or ColumnReferenceExpression && IsNullLiteral(Strip(expression));

    private bool? IsNullColumn(ColumnReferenceExpression column) => summaries.NullColumns.Contains(column);

    /// <summary>Finds the columns in <paramref name="expression"/> that are only NULL. A subquery's own are found as its query is read.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it is read in.</param>
    private void FindNullColumns(ScalarExpression expression, ReadScope scope)
    {
        if (summaries.HoldsNullColumns)
            expression.Accept(new NullColumnFinder(c => IsNullColumn(binder.Resolve(c, scope.Bound), scope), summaries));
    }

    /// <summary>
    /// Whether a column is only NULL, so has no type: one of a derived table, a CTE, a <c>VALUES</c> list, a <c>PIVOT</c> or an <c>UNPIVOT</c> may
    /// be. A recursive CTE's has its anchor's type, and any other source's column a type of its own.
    /// </summary>
    private static bool IsNullColumn(Resolution column, ReadScope scope) =>
        column is RelationColumn { Relation: DerivedTable or CommonTable { IsRecursive: false } or ValuesTable or PivotTable or UnpivotTable, Ordinal: >= 0 and var ordinal } read
        && scope.Of(read.Source).NullLiterals is { } nulls && ordinal < nulls.Count && nulls[ordinal];

    private sealed class NullColumnFinder(Func<ColumnReferenceExpression, bool> isNull, Summaries summaries) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(ScalarSubquery node)
        {
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType == ColumnType.Regular && !summaries.NullColumns.Contains(node) && isNull(node))
                summaries.NullColumns.Add(node);
        }
    }
}
