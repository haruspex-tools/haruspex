using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>Source text of fragments, for messages (<see cref="OneLine"/>), and to compare one with another (<see cref="Normalised"/>).</summary>
public static class FragmentText
{
    /// <summary>
    /// The fragment's whole source text on one line, comments and runs of white space as one space, so that one text laid out on
    /// several lines, or held by another source (a folder's script, a DACPAC's copy of it), reads alike. Not ScriptDom's
    /// generator, which would rewrite it more fully but isn't safe to compile ahead of time.
    /// </summary>
    /// <remarks>Only to compare: it holds what the literals hold, so no message shows it (<c>FragmentTextTests</c> lists what reads it).</remarks>
    public static string Normalised(TSqlFragment fragment) => Joined(fragment, token => token.Text);

    /// <summary>
    /// The fragment's source text as a message shows it: on one line, comments and runs of white space as one space, <c>…</c> in place of what each string
    /// and binary literal holds, since that may be a password (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md), then shortened to 80
    /// characters. Never to compare, since two texts that differ may be shown alike.
    /// </summary>
    public static string OneLine(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var words = new WordFinder();
        fragment.Accept(words);
        var result = Joined(fragment, token =>
            words.Strings.Contains(token.Offset) ? "…"
            : token.TokenType == TSqlTokenType.AsciiStringOrQuotedIdentifier && words.Names.Contains(token.Offset) ? token.Text
            : Shown(token));
        return result.Length <= 80 ? result : result[..77] + "...";
    }

    /// <summary>
    /// A token as a message shows it: a string or binary literal without what it holds, and any other as it is written. A <c>"…"</c>, which is a string or a
    /// name by a setting the token doesn't say, is taken for a string.
    /// </summary>
    public static string Shown(TSqlParserToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.TokenType switch
        {
            TSqlTokenType.AsciiStringLiteral => "'…'",
            TSqlTokenType.UnicodeStringLiteral => "N'…'",
            TSqlTokenType.AsciiStringOrQuotedIdentifier => "\"…\"",
            TSqlTokenType.HexLiteral => "0x…",
            _ => token.Text,
        };
    }

    /// <summary>Whether a token is, or may be, a string or binary literal.</summary>
    internal static bool IsLiteral(TSqlParserToken token) =>
        token.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral or TSqlTokenType.AsciiStringOrQuotedIdentifier or TSqlTokenType.HexLiteral;

    private static string Joined(TSqlFragment fragment, Func<TSqlParserToken, string> written)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var text = new StringBuilder();
        for (var i = fragment.FirstTokenIndex; i <= fragment.LastTokenIndex; i++)
        {
            var token = fragment.ScriptTokenStream[i];
            if (token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
            {
                if (text.Length > 0 && text[^1] != ' ')
                    text.Append(' ');
                continue;
            }

            text.Append(written(token));
        }

        return text.ToString().Trim();
    }

    /// <summary>Where the words are that their tokens don't tell apart: a string written without quotes, as <c>EXEC dbo.p secret</c> gives one, and a name in quotation marks.</summary>
    private sealed class WordFinder : TSqlConcreteFragmentVisitor
    {
        public HashSet<int> Strings { get; } = [];

        public HashSet<int> Names { get; } = [];

        // Only an argument: the parser gives a function's DATEADD(day, …) a word of the same kind, which names a part of a date.
        public override void Visit(ExecuteParameter node)
        {
            if (node.ParameterValue is IdentifierLiteral word)
                Strings.Add(word.StartOffset);
        }

        public override void Visit(Identifier node)
        {
            if (node.QuoteType == QuoteType.DoubleQuote)
                Names.Add(node.StartOffset);
        }
    }
}
