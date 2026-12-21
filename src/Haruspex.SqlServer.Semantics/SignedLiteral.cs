using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A minus before a string or binary literal, or an ODBC date, timestamp or GUID literal, which SQL Server refuses as it parses the text, over a missing table too (403, observed:
/// <c>RefusedOperatorObservationTests</c>). Before any other value of the type it is an operator that doesn't take its operand
/// (8117), found as the module is bound.
/// </summary>
public static class SignedLiteral
{
    /// <summary>The first in <paramref name="definition"/>, reached or not, and where it ends; null where there is none.</summary>
    /// <param name="definition">A module's statements, a query, or an expression.</param>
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

        public override void Visit(UnaryExpression node)
        {
            var end = node.StartOffset + node.FragmentLength;
            if (node.UnaryExpressionType == UnaryExpressionType.Negative && Literal(node.Expression) is { } type && !BeforeAProduct(node) && (Found is not { } found || end < found.Offset))
                Found = (ModuleRefusal.SignedLiteral(FragmentText.OneLine(node), type), end);
        }

        /// <summary>The type of the literal the sign is before, in parentheses and after a plus or not; null for anything else, a literal with a <c>COLLATE</c> included.</summary>
        private static string? Literal(ScalarExpression expression) => expression switch
        {
            ParenthesisExpression { Expression: var inner } => Literal(inner),
            UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: var inner } => Literal(inner),
            StringLiteral { Collation: null } text => text.IsNational ? "nvarchar" : "varchar",
            BinaryLiteral { Collation: null } => "varbinary",

            // {t '…'} is a datetime too, but the server refuses its sign as the module is bound (8117, observed).
            OdbcLiteral { OdbcLiteralType: OdbcLiteralType.Date or OdbcLiteralType.Timestamp } => "datetime",
            OdbcLiteral { OdbcLiteralType: OdbcLiteralType.Guid } => "uniqueidentifier",
            _ => null,
        };

        /// <summary>Whether <c>*</c>, <c>/</c> or <c>%</c> comes next: the server reads <c>-'2' * 3</c> as <c>-('2' * 3)</c>, a sign of a number.</summary>
        private static bool BeforeAProduct(UnaryExpression node) =>
            node.ScriptTokenStream?.Skip(node.LastTokenIndex + 1).FirstOrDefault(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
                is { TokenType: TSqlTokenType.Star or TSqlTokenType.Divide or TSqlTokenType.PercentSign };
    }
}
