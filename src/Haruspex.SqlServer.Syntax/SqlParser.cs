using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// ScriptDom's parser, which refuses SQL that is too deep to read (<see cref="SqlDepth"/>) with an error of the number <see cref="TooDeep"/>, as it refuses SQL that isn't right. Every parse in haruspex of more than a name is made
/// with it, since the parser would overflow the stack itself (<c>SqlDepthTests</c> lists the files that make another).
/// </summary>
/// <param name="quotedIdentifier">Whether <c>"x"</c> is a name.</param>
public sealed class SqlParser(bool quotedIdentifier) : TSql170Parser(quotedIdentifier)
{
    /// <summary>The error's number. ScriptDom's own are 46001 and up.</summary>
    public const int TooDeep = 1;

    /// <inheritdoc/>
    public override TSqlFragment? Parse(IList<TSqlParserToken> tokens, out IList<ParseError> errors)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        errors = Refused(tokens);
        return errors.Count > 0 ? null : base.Parse(tokens, out errors);
    }

    /// <inheritdoc/>
    public override ScalarExpression? ParseExpression(TextReader input, out IList<ParseError> errors, int startOffset, int startLine, int startColumn)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = input.ReadToEnd();
        errors = Refused(text, startOffset, startLine, startColumn);
        return errors.Count > 0 ? null : base.ParseExpression(new StringReader(text), out errors, startOffset, startLine, startColumn);
    }

    /// <inheritdoc/>
    public override BooleanExpression? ParseBooleanExpression(TextReader input, out IList<ParseError> errors, int startOffset, int startLine, int startColumn)
    {
        ArgumentNullException.ThrowIfNull(input);
        var text = input.ReadToEnd();
        errors = Refused(text, startOffset, startLine, startColumn);
        return errors.Count > 0 ? null : base.ParseBooleanExpression(new StringReader(text), out errors, startOffset, startLine, startColumn);
    }

    private List<ParseError> Refused(string text, int offset, int line, int column) =>
        Refused(GetTokenStream(new StringReader(text), out _, offset, line, column) ?? []);

    private static List<ParseError> Refused(IList<TSqlParserToken> tokens) =>
        SqlDepth.Of(tokens) is { Past: { } past } depth ? [new ParseError(TooDeep, past.Offset, past.Line, past.Column, depth.Message)] : [];
}
