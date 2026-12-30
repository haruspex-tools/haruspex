using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Whether an expression is written with a column anywhere in it.</summary>
internal static class ColumnMentions
{
    /// <summary>Whether <paramref name="expression"/> names a column, itself or in a subquery.</summary>
    public static bool In(ScalarExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var finder = new Finder();
        expression.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Found |= node.ColumnType == ColumnType.Regular;
    }
}
