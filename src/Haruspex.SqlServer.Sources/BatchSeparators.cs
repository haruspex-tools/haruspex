using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What a script says after each <c>GO</c>, which is the client's to read and never the server's: how many times the batch before it runs. The one
/// reader of a separator's line, for a folder's or a project's scripts and for a deployment's
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>What the clients do</b> (observed on 26 Dec 2026 with the ODBC sqlcmd 18, the Go sqlcmd and SqlPackage 170.5.96; no test runs one). A
/// whole number, with or without a <c>--</c> comment after it, is a count: all three run the batch that often, and stop at no error a pass raises. With
/// <c>GO 0</c> the ODBC sqlcmd and SqlPackage run the batch no times, and the Go sqlcmd runs it once. Of anything else the ODBC sqlcmd refuses the whole
/// script, where the Go one runs the batch once or twice.
/// </para>
/// <para>
/// <b><c>GO;</c></b> is a separator to a project's build. sqlcmd and, in a deployment script, SqlPackage send the line on, and the batches on either side with it as one. For
/// <c>GO ;</c> the Go sqlcmd drops the line and joins the batches, and the ODBC one refuses the script (observed on 27 Dec 2026). So it is read as a separator but where
/// the server would make something else of the joined text (<see cref="JoinedBatches"/>). A project's build reads a statement on the line too, as the next batch's first.
/// </para>
/// <para>
/// ScriptDom knows no count, and reads a name after <c>GO</c> as a call of a procedure in the next batch. So the count is turned into spaces in
/// the text it parses, which keeps every position the script's own.
/// </para>
/// </remarks>
/// <param name="Text">The script's text, as long as it was, with a space for each character of a count.</param>
/// <param name="Counted">The batches whose count isn't 1, in order.</param>
internal sealed record BatchSeparators(string Text, EquatableArray<CountedBatch> Counted)
{
    /// <summary>
    /// The separators of a script; null when haruspex can't say how often a batch runs, with an error added to <paramref name="diagnostics"/> at
    /// each that is so.
    /// </summary>
    /// <param name="text">The script's text, as sqlcmd has it once its variables are replaced.</param>
    /// <param name="tokens">Its tokens.</param>
    /// <param name="file">Its path, which every location names.</param>
    /// <param name="use">What sends it to the server.</param>
    /// <param name="diagnostics">Where each error is added.</param>
    public static BatchSeparators? Read(string text, IList<TSqlParserToken> tokens, string file, ScriptUse use, ICollection<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var deployment = use == ScriptUse.Deployment;
        var counted = new List<CountedBatch>();
        var sent = new List<SentSeparator>();
        char[]? blanked = null;
        var refused = false;
        var start = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].TokenType != TSqlTokenType.Go)
                continue;
            var separator = tokens[i];
            var line = Line(tokens, i);
            var count = line.FirstOrDefault(t => t.TokenType is not (TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment));
            var end = line is [.., var last] ? last.Offset + last.Text.Length : separator.Offset + separator.Text.Length;
            if (count?.TokenType == TSqlTokenType.Semicolon && Separates(line, tokens, i, use))
            {
                // To a client that joins the batches the next one starts where this one did.
                if (use != ScriptUse.Project)
                {
                    sent.Add(new SentSeparator(separator.Offset, end, count.Line, count.Column, tokens[i + 1] == count));
                    continue;
                }
            }
            else if (count is not null && !(use == ScriptUse.Project && IsKeyword(count)))
            {
                var times = line is [_] or [_, { TokenType: TSqlTokenType.SingleLineComment }] ? Times(count, deployment) : null;
                if (times is not { } read || (read.MayNotRun && !deployment))
                {
                    diagnostics.Add(new Diagnostic(SourceCodes.ParseError, Why(count, times is not null, use), new SourceLocation(file, count.Line, count.Column)));
                    refused = true;
                }
                else
                {
                    blanked ??= text.ToCharArray();
                    Array.Fill(blanked, ' ', count.Offset, count.Text.Length);
                    if (read.MayRepeat || read.MayNotRun)
                        counted.Add(new CountedBatch(start, separator.Offset, read.MayRepeat, read.MayNotRun));
                }
            }

            Join(separator.Offset, counted is [.., var ended] && ended.End == separator.Offset);
            start = use == ScriptUse.Project ? separator.Offset + separator.Text.Length : end;
        }

        Join(text.Length, isCounted: false);
        return refused ? null : new BatchSeparators(blanked is null ? text : new string(blanked), [.. counted]);

        void Join(int end, bool isCounted)
        {
            if (sent.Count > 0 && JoinedBatches.Misread(text, start, end, sent, isCounted) is ({ } at, var how))
            {
                diagnostics.Add(new Diagnostic(SourceCodes.ParseError, Why(at, how, deployment), new SourceLocation(file, at.Line, at.Column)));
                refused = true;
            }

            sent.Clear();
        }
    }

    /// <summary>
    /// Whether a <c>GO</c> with a <c>;</c> first on its line, but for comments, is a separator to what sends the script, where the joined text isn't read otherwise: with only <c>;</c> and
    /// comments there. In a project's script a statement may follow. Unless the <c>;</c> is next to it, a deployment's build refuses it, and with a comment before it the clients weren't tried.
    /// </summary>
    private static bool Separates(List<TSqlParserToken> line, IList<TSqlParserToken> tokens, int at, ScriptUse use)
    {
        var after = line.FirstOrDefault(t => t.TokenType is not (TSqlTokenType.Semicolon or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment));
        return use == ScriptUse.Project ? after is null || IsKeyword(after)
            : after is null && (tokens[at + 1].TokenType == TSqlTokenType.Semicolon
                || (use == ScriptUse.Folder && Enumerable.Range(1, at).Select(back => tokens[at - back]).TakeWhile(t => t.Line == tokens[at].Line).All(t => t.TokenType == TSqlTokenType.WhiteSpace)));
    }

    /// <summary>Whether a token is a word of the language, as a statement starts with, and not a name.</summary>
    private static bool IsKeyword(TSqlParserToken token) =>
        token.TokenType is not (TSqlTokenType.Identifier or TSqlTokenType.UnicodeStringLiteral) && char.IsAsciiLetter(token.Text[0]);

    /// <summary>What stands after the <c>GO</c> at <paramref name="at"/> on its line, but for white space.</summary>
    private static List<TSqlParserToken> Line(IList<TSqlParserToken> tokens, int at) =>
        [.. tokens.Skip(at + 1).TakeWhile(t => t.Line == tokens[at].Line && t.TokenType != TSqlTokenType.EndOfFile).Where(t => t.TokenType != TSqlTokenType.WhiteSpace)];

    /// <summary>How often a batch runs by its count; null for what is no whole number.</summary>
    private static (bool MayRepeat, bool MayNotRun)? Times(TSqlParserToken count, bool deployment)
    {
        if (deployment && count.Text.Equals(SqlcmdVariableReference.Unset, StringComparison.OrdinalIgnoreCase))
            return (true, true);
        if (!count.Text.All(char.IsAsciiDigit))
            return null;
        var number = count.Text.TrimStart('0');
        return (number is not ("" or "1"), number.Length == 0);
    }

    private static string Why(SentSeparator at, string how, bool deployment) =>
        $"A project's build reads GO as a separator here, but {(at.IsText ? $"{(deployment ? "SqlPackage" : "sqlcmd")} sends a GO; on to the server" : "one version of sqlcmd drops the line for its ;")}, which then {how}. So the script isn't read. Delete the ;.";

    private static string Why(TSqlParserToken count, bool isNone, ScriptUse use) => isNone
        ? $"GO {count.Text} runs the batch before it once by one version of sqlcmd and not at all by another, so the script isn't read. Delete the batch, or the {count.Text}."
        : count.TokenType == TSqlTokenType.SqlCommandIdentifier
        ? $"{count.Text} after GO is a SQLCMD variable that nothing in the script sets, so how often the batch runs isn't known, and the script isn't read. Set it with :setvar, or write the number."
        : use == ScriptUse.Project
        ? $"What follows GO on its line, from {FragmentText.Shown(count)} on, is neither a count nor a statement that starts with a keyword, so the script isn't read. Write a count alone, and anything else on the next line."
        : $"What follows GO on its line, from {FragmentText.Shown(count)} on, isn't a count: only a whole number and a -- comment can. sqlcmd refuses the script, or reads it otherwise than the server's parser, so it isn't read.";
}
