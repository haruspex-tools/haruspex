using Haruspex.Diagnostics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Parses a script as the server parses it as sqlcmd sends it, batch by batch, each with the <c>QUOTED_IDENTIFIER</c> in force where
/// it starts, which decides whether <c>"x"</c> is a name or a string.
/// </summary>
/// <remarks>
/// <para>
/// <b>What the server does</b> (observed: <c>A_quoted_identifier_set_outside_a_body_takes_effect_where_it_is_parsed</c>). A
/// <c>SET QUOTED_IDENTIFIER</c> takes effect where it is parsed, not where it runs: from there on in its own batch and in every
/// batch after, under an <c>IF</c> that is false too. <c>SET ANSI_DEFAULTS</c> sets it as well. In a procedure's or trigger's
/// body it does nothing: the body is parsed with the setting in force where it is created, and the session keeps it. (A function
/// or a view can't hold a <c>SET</c>.)
/// </para>
/// <para>
/// <b>What ScriptDom does.</b> It follows a <c>SET QUOTED_IDENTIFIER</c> to the end of its batch, but starts each batch again
/// with the setting it was given, doesn't follow <c>SET ANSI_DEFAULTS</c>, and follows a <c>SET</c> in a body as if it were
/// outside one. So each batch is parsed with the setting the server has where it starts, worked out here from the script's
/// tokens. A run of batches that start with the same setting is parsed in one go, from its own text alone, so that a batch that
/// needs another setting doesn't fail the parse, and a script whose every batch changes the setting, as SSMS writes one, costs no more than
/// its length. ScriptDom is told the offset, line and column the run starts at, which its first token has, so every position is
/// the script's own. Where ScriptDom would still differ from the server within a batch (a
/// <c>"…"</c> after a <c>SET ANSI_DEFAULTS</c> that changed the setting, or after a <c>SET</c> in a body), the script isn't
/// read, with a parse error that says why.
/// </para>
/// </remarks>
internal static class ScriptParser
{
    /// <summary>A place in a script: its offset from 0, and its line and column from 1, as ScriptDom counts them.</summary>
    private readonly record struct Place(int Offset, int Line, int Column)
    {
        public static Place First { get; } = new(0, 1, 1);
    }

    /// <summary>
    /// The script parsed batch by batch as the server parses it; null when it doesn't parse, with each error added to
    /// <paramref name="diagnostics"/>.
    /// </summary>
    /// <param name="text">The script's text, as the server receives it.</param>
    /// <param name="file">Its path, which every location names.</param>
    /// <param name="quotedIdentifier">Whether <c>QUOTED_IDENTIFIER</c> is on where it starts.</param>
    /// <param name="use">What sends it to the server.</param>
    /// <param name="diagnostics">Where each error is added.</param>
    public static ParsedScript? Parse(string text, string file, bool quotedIdentifier, ScriptUse use, ICollection<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(diagnostics);

        // Each "…" is one token whichever the setting, so one pass over the tokens finds where each batch starts and the setting
        // there. A text that doesn't even split into tokens fails as one parse, whose errors say where.
        var tokens = new TSql170Parser(quotedIdentifier).GetTokenStream(new StringReader(text), out var tokenErrors);
        if (tokenErrors.Count > 0)
            return Parsed(text, file, quotedIdentifier, Place.First, diagnostics) is { } whole ? new ParsedScript(whole, []) : null;

        if (BatchSeparators.Read(text, tokens, file, use, diagnostics) is not { } separators)
            return null;

        var runs = new List<(Place Start, int End, bool QuotedIdentifier)>();
        var setting = quotedIdentifier;
        foreach (var (start, end, batch) in Batches(tokens, text.Length))
        {
            if (Followed(batch, setting, file, diagnostics) is not { } after)
                return null;
            if (after != setting && separators.Counted.Any(c => c.End == end) && ReadAgain(batch) is { } quoted)
            {
                diagnostics.Add(new Diagnostic(
                    SourceCodes.ParseError,
                    $"The server reads {FragmentText.Shown(quoted)} as {(setting ? "a name" : "a string")} the first time the batch runs and as {(setting ? "a string" : "a name")} the next, since a SET after it changes QUOTED_IDENTIFIER and the batch's GO has a count; so the script isn't read. Put the SET in a batch of its own.",
                    new SourceLocation(file, quoted.Line, quoted.Column)));
                return null;
            }

            if (runs.Count > 0 && runs[^1].QuotedIdentifier == setting)
                runs[^1] = runs[^1] with { End = end };
            else
                runs.Add((start, end, setting));
            setting = after;
        }

        if (runs.Count <= 1)
            return Parsed(separators.Text, file, quotedIdentifier, Place.First, diagnostics) is { } one ? new ParsedScript(one, separators.Counted) : null;

        var script = new TSqlScript();
        var parsed = true;
        foreach (var (start, end, quoted) in runs)
        {
            if (Parsed(separators.Text[start.Offset..end], file, quoted, start, diagnostics) is { } parsedRun)
            {
                foreach (var batch in parsedRun.Batches)
                    script.Batches.Add(batch);
            }
            else
            {
                parsed = false;
            }
        }

        return parsed ? new ParsedScript(script, separators.Counted) : null;
    }

    /// <summary>
    /// The text parsed whole with one setting, as ScriptDom parses it, with every position in it counted from <paramref name="start"/>, where
    /// it starts in its file; null with its errors when it doesn't parse.
    /// </summary>
    private static TSqlScript? Parsed(string text, string file, bool quotedIdentifier, Place start, ICollection<Diagnostic> diagnostics)
    {
        var fragment = new TSql170Parser(quotedIdentifier).Parse(new StringReader(text), out var errors, start.Offset, start.Line, start.Column);

        // A parse error is a position the parser gives, not a fragment: the one place a location is made from a line and column.
        foreach (var (error, message) in SyntaxErrors.Shown(errors, text, start.Offset))
            diagnostics.Add(new Diagnostic(SourceCodes.ParseError, message, new SourceLocation(file, error.Line, error.Column)));
        return errors.Count == 0 ? ServerReading.AsServer(fragment as TSqlScript) : null;
    }

    /// <summary>
    /// The batches of a script as sqlcmd splits it at <c>GO</c>: where each starts and ends in the text, and its tokens. What
    /// follows <c>GO</c> on its line, a count, a <c>;</c> or a comment, is part of the separator (<see cref="BatchSeparators"/>); a statement there starts the next batch.
    /// </summary>
    private static IEnumerable<(Place Start, int End, List<TSqlParserToken> Tokens)> Batches(IList<TSqlParserToken> tokens, int length)
    {
        var start = Place.First;
        var ended = 0;
        var batch = new List<TSqlParserToken>();
        var separatorLine = -1;
        foreach (var token in tokens)
        {
            // Where a batch starts is where the first token after its separator does, whatever the separator's line held.
            if (token.Offset == ended)
                start = new Place(token.Offset, token.Line, token.Column);
            if (token.TokenType == TSqlTokenType.EndOfFile)
            {
                break;
            }
            else if (token.TokenType == TSqlTokenType.Go)
            {
                yield return (start, token.Offset, batch);
                ended = token.Offset + token.Text.Length;
                separatorLine = token.Line;
                batch = [];
            }
            else if (token.Line == separatorLine && token.TokenType is TSqlTokenType.Integer or TSqlTokenType.Semicolon or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
            {
                ended = token.Offset + token.Text.Length;
            }
            else
            {
                if (token.TokenType != TSqlTokenType.WhiteSpace)
                    separatorLine = -1;
                batch.Add(token);
            }
        }

        yield return (start, length, batch);
    }

    /// <summary>
    /// The setting the server has after a batch that starts with <paramref name="setting"/>; null, with a parse error, when ScriptDom
    /// would read a <c>"…"</c> in it otherwise than the server does.
    /// </summary>
    private static bool? Followed(List<TSqlParserToken> batch, bool setting, string file, ICollection<Diagnostic> diagnostics)
    {
        var body = IsBody(batch);
        var server = setting;
        var scriptDom = setting;
        for (var i = 0; i < batch.Count; i++)
        {
            var token = batch[i];
            if (Set(batch, i) is ({ } options, var on))
            {
                if (options.Contains("QUOTED_IDENTIFIER"))
                    scriptDom = on;
                if (!body && (options.Contains("QUOTED_IDENTIFIER") || options.Contains("ANSI_DEFAULTS")))
                    server = on;
            }
            else if (token.TokenType == TSqlTokenType.AsciiStringOrQuotedIdentifier && scriptDom != server)
            {
                var why = body ? "a SET in a module's body, which the server ignores and its parser doesn't" : "SET ANSI_DEFAULTS, which its parser doesn't follow";
                diagnostics.Add(new Diagnostic(
                    SourceCodes.ParseError,
                    $"The server reads {FragmentText.Shown(token)} as {(server ? "a name" : "a string")} where haruspex's parser would read it as {(server ? "a string" : "a name")}, after {why}; so the script isn't read.",
                    new SourceLocation(file, token.Line, token.Column)));
                return null;
            }
        }

        return server;
    }

    /// <summary>
    /// The first <c>"…"</c> of a batch that stands before the first <c>SET</c> of <c>QUOTED_IDENTIFIER</c> in it, so that a batch run again after that
    /// <c>SET</c> reads it otherwise (observed: A_batch_run_twice_reads_a_quoted_name_as_the_first_pass_left_the_setting); null when none does.
    /// </summary>
    private static TSqlParserToken? ReadAgain(List<TSqlParserToken> batch)
    {
        for (var i = 0; i < batch.Count; i++)
        {
            if (batch[i].TokenType == TSqlTokenType.AsciiStringOrQuotedIdentifier)
                return batch[i];
            if (Set(batch, i) is ({ } options, _) && (options.Contains("QUOTED_IDENTIFIER") || options.Contains("ANSI_DEFAULTS")))
                return null;
        }

        return null;
    }

    /// <summary>
    /// The options a <c>SET</c> at <paramref name="at"/> names, upper case, and whether it turns them on; null when the token there
    /// doesn't start a <c>SET</c> of options to <c>ON</c> or <c>OFF</c>. <c>ALTER DATABASE … SET QUOTED_IDENTIFIER OFF</c> is no
    /// such <c>SET</c>: it changes the database's default, which every connection that sets the option overrides, as sqlcmd and the
    /// client libraries do when they connect (observed with sqlcmd: the next batch and a procedure created in it read <c>"x"</c>
    /// as a name).
    /// </summary>
    private static (HashSet<string>? Options, bool On) Set(List<TSqlParserToken> batch, int at)
    {
        if (batch[at].TokenType != TSqlTokenType.Set || AltersADatabase(batch, at))
            return (null, false);
        var options = new HashSet<string>(StringComparer.Ordinal);
        var expectOption = true;
        foreach (var token in Significant(batch, at + 1))
        {
            switch (token.TokenType)
            {
                case TSqlTokenType.Identifier when expectOption:
                    options.Add(token.Text.ToUpperInvariant());
                    expectOption = false;
                    break;
                case TSqlTokenType.Comma when !expectOption:
                    expectOption = true;
                    break;
                case TSqlTokenType.On or TSqlTokenType.Off when !expectOption:
                    return (options, token.TokenType == TSqlTokenType.On);
                default:
                    return (null, false);
            }
        }

        return (null, false);
    }

    /// <summary>Whether the <c>SET</c> at <paramref name="at"/> follows <c>ALTER DATABASE</c> and the database's name.</summary>
    private static bool AltersADatabase(List<TSqlParserToken> batch, int at)
    {
        // Back from the SET, one token at a time: a batch may hold thousands of them.
        var before = Enumerable.Range(1, at).Select(back => batch[at - back].TokenType).Where(IsSignificant).Take(3).ToList();
        return before is [_, TSqlTokenType.Database, TSqlTokenType.Alter];
    }

    /// <summary>
    /// Whether the batch is a procedure's, function's or trigger's definition, whose body runs to the batch's end: it starts with
    /// <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER</c> of one.
    /// </summary>
    private static bool IsBody(List<TSqlParserToken> batch)
    {
        var first = Significant(batch, 0).Take(4).Select(t => t.TokenType).ToList();
        var kind = first switch
        {
            [TSqlTokenType.Create, TSqlTokenType.Or, TSqlTokenType.Alter, var k, ..] => k,
            [TSqlTokenType.Create or TSqlTokenType.Alter, var k, ..] => k,
            _ => TSqlTokenType.None,
        };
        return kind is TSqlTokenType.Proc or TSqlTokenType.Procedure or TSqlTokenType.Function or TSqlTokenType.Trigger;
    }

    /// <summary>The tokens from <paramref name="from"/> on that aren't white space or a comment.</summary>
    private static IEnumerable<TSqlParserToken> Significant(List<TSqlParserToken> batch, int from) =>
        batch.Skip(from).Where(t => IsSignificant(t.TokenType));

    private static bool IsSignificant(TSqlTokenType type) =>
        type is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment);
}
