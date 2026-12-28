using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// What the parser says of SQL it doesn't take, without what a string or binary literal of it holds, since that may be a password
/// (docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md).
/// </summary>
/// <remarks>
/// The parser quotes the token it stopped at. A quote that is missing or left over turns the script inside out: from there on, what stands between two strings reads as
/// code, and what a string holds reads as words. So a word other than one of the language's own is quoted only where nothing before it can have done that, and where it can't be a string written without its quotes.
/// Elsewhere the message gives the parser's error number alone, and the place, which it has anyway, says where to look.
/// </remarks>
public static class SyntaxErrors
{
    // The parser's errors that are known here. Any other may quote more than the token it points at.
    private const int Expected = 46005, IncorrectSyntax = 46010, NotAHint = 46022, OpenString = 46030, OpenName = 46031, OpenComment = 46032, UnnamedArgument = 46089;

    /// <summary>What to say of each of the parser's errors.</summary>
    /// <param name="errors">The errors.</param>
    /// <param name="text">The text the parser was given.</param>
    /// <param name="start">The offset the parser was told the text starts at.</param>
    public static IEnumerable<(ParseError Error, string Message)> Shown(IList<ParseError> errors, string text, int start = 0)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
            return [];
        var tokens = new TSql170Parser(initialQuotedIdentifiers: true).GetTokenStream(new StringReader(text), out var unread) ?? [];
        return [.. errors.Select(e => (e, Shown(e, text, tokens, e.Offset - start, unread.Count == 0)))];
    }

    private static string Shown(ParseError error, string text, IList<TSqlParserToken> tokens, int offset, bool isWhole)
    {
        switch (error.Number)
        {
            case OpenString:
                return "Expected but did not find a closing quotation mark after the character string that starts here.";
            case OpenName:
                return "Expected but did not find a closing bracket or quotation mark after the name that starts here.";
            case OpenComment or UnnamedArgument:
                return error.Message;
        }

        var token = tokens.FirstOrDefault(t => t.Offset == offset);
        if (error.Number is Expected or IncorrectSyntax or NotAHint && token is not null)
        {
            if (error.Number == IncorrectSyntax && FragmentText.IsLiteral(token))
                return $"Incorrect syntax near {FragmentText.Shown(token)}.";
            if (IsSymbol(token) || IsReserved(token) || (isWhole && IsSurelyCode(tokens, token)))
                return error.Message;
        }

        // A character no token starts with, such as the \ of a sqlcmd command.
        if (offset >= 0 && offset < text.Length && !char.IsLetterOrDigit(text[offset]) && error.Message == $"Incorrect syntax near '{text[offset]}'.")
            return error.Message;
        return $"The parser refuses the SQL here (its error {error.Number}). What it stopped at isn't shown, since it may be part of a string.";
    }

    /// <summary>One or two characters of punctuation, which say nothing even when they are part of a string.</summary>
    private static bool IsSymbol(TSqlParserToken token) => token.Text is { Length: 1 or 2 } text && !text.Any(char.IsLetterOrDigit);

    /// <summary>A word the language reserves, such as <c>FROM</c>, which says as little of a string it may be part of.</summary>
    private static bool IsReserved(TSqlParserToken token) => token.TokenType != TSqlTokenType.Identifier && token.Text.All(c => char.IsAsciiLetter(c) || c == '_');

    /// <summary>
    /// Whether a word is surely code: no string or binary literal, no <c>"…"</c> and no bracketed name that holds a quotation mark is it or stands before it, so no quote or bracket can be missing or left over there, and it is neither
    /// after a <c>=</c> nor in an <c>EXEC</c>, where a word may be a string written without its quotes.
    /// </summary>
    private static bool IsSurelyCode(IList<TSqlParserToken> tokens, TSqlParserToken word)
    {
        var before = tokens.TakeWhile(t => t != word)
            .Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)).ToList();
        return !MayHoldAString(word) && !before.Any(MayHoldAString) && before is not [.., { TokenType: TSqlTokenType.EqualsSign }]
            && !before.AsEnumerable().Reverse().TakeWhile(t => t.TokenType != TSqlTokenType.Semicolon).Any(t => t.TokenType is TSqlTokenType.Exec or TSqlTokenType.Execute);
    }

    /// <summary>A literal, or a name that holds a quotation mark, as <c>[PASSWORD = 'secret', b = [c]</c> is one where a bracket is left over.</summary>
    private static bool MayHoldAString(TSqlParserToken token) =>
        FragmentText.IsLiteral(token) || (token.TokenType == TSqlTokenType.QuotedIdentifier && token.Text.AsSpan().IndexOfAny('\'', '"') >= 0);
}
