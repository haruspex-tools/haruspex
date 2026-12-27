using Haruspex.Collections;
using Haruspex.Diagnostics;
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
    /// <param name="deployment">
    /// Whether it is a deployment script, whose statements only cast doubt on what the project defines, so that a batch may run any number of times:
    /// none, or as many as a variable says that the deployment gives (<see cref="DeploymentScripts.Unset"/>).
    /// </param>
    /// <param name="diagnostics">Where each error is added.</param>
    public static BatchSeparators? Read(string text, IList<TSqlParserToken> tokens, string file, bool deployment, ICollection<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var counted = new List<CountedBatch>();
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
            if (count is not null)
            {
                var times = line is [_] or [_, { TokenType: TSqlTokenType.SingleLineComment }] ? Times(count, deployment) : null;
                if (times is not { } read || (read.MayNotRun && !deployment))
                {
                    diagnostics.Add(new Diagnostic(SourceCodes.ParseError, Why(count, times is not null), new SourceLocation(file, count.Line, count.Column)));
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

            start = separator.Offset + separator.Text.Length;
        }

        return refused ? null : new BatchSeparators(blanked is null ? text : new string(blanked), [.. counted]);
    }

    /// <summary>What stands after the <c>GO</c> at <paramref name="at"/> on its line, but for white space.</summary>
    private static List<TSqlParserToken> Line(IList<TSqlParserToken> tokens, int at) =>
        [.. tokens.Skip(at + 1).TakeWhile(t => t.Line == tokens[at].Line && t.TokenType != TSqlTokenType.EndOfFile).Where(t => t.TokenType != TSqlTokenType.WhiteSpace)];

    /// <summary>How often a batch runs by its count; null for what is no whole number.</summary>
    private static (bool MayRepeat, bool MayNotRun)? Times(TSqlParserToken count, bool deployment)
    {
        if (deployment && count.Text.Equals(DeploymentScripts.Unset, StringComparison.OrdinalIgnoreCase))
            return (true, true);
        if (!count.Text.All(char.IsAsciiDigit))
            return null;
        var number = count.Text.TrimStart('0');
        return (number is not ("" or "1"), number.Length == 0);
    }

    private static string Why(TSqlParserToken count, bool isNone) => isNone
        ? $"GO {count.Text} runs the batch before it once by one version of sqlcmd and not at all by another, so the script isn't read. Delete the batch, or the {count.Text}."
        : count.TokenType == TSqlTokenType.SqlCommandIdentifier
        ? $"{count.Text} after GO is a SQLCMD variable that nothing in the script sets, so how often the batch runs isn't known, and the script isn't read. Set it with :setvar, or write the number."
        : $"What follows GO on its line, from {count.Text} on, isn't a count: only a whole number and a -- comment can. sqlcmd refuses the script, or reads it otherwise than the server's parser, so it isn't read.";
}
