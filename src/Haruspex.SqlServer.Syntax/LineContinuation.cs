using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// Gives string and binary literals the value SQL Server gives them where one is continued on the next line: a backslash directly
/// before a line feed, or a carriage return and a line feed, is removed with the line break; before any other carriage return the
/// backslash alone is removed. ScriptDom keeps them all. A name in brackets or quotation marks keeps its backslash (observed:
/// <c>LineContinuationObservationTests</c>, every mix of five such characters).
/// </summary>
/// <remarks>
/// The tree is put right once, where text is parsed (<see cref="ServerReading"/>), so that whatever reads a literal reads the server's
/// value: its length, a CHECK's values, a JSON document or path, a description, a string written as a column's name.
/// </remarks>
internal static partial class LineContinuation
{
    /// <summary>Puts right every literal of <paramref name="fragment"/>, in place.</summary>
    /// <param name="fragment">What a parser gave.</param>
    public static void Join(TSqlFragment fragment) => fragment.Accept(new Joining());

    [GeneratedRegex(@"\\(?:\r?\n|(?=\r))", RegexOptions.CultureInvariant)]
    private static partial Regex Continued();

    private sealed class Joining : TSqlFragmentVisitor
    {
        public override void Visit(StringLiteral node) => Join(node);

        public override void Visit(BinaryLiteral node) => Join(node);

        // One pass, as the server's: what a removal brings together is not read again.
        private static void Join(Literal literal)
        {
            if (literal.Value.Contains('\\', StringComparison.Ordinal))
                literal.Value = Continued().Replace(literal.Value, "");
        }
    }
}
