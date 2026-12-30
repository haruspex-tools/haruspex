using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What the server makes of the text between two separators where a client joins batches that a <c>GO;</c> parts: the client sends the line on as text, or drops
/// it, and sends all that stands between one plain <c>GO</c> and the next as one batch
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>A batch that doesn't parse is refused whole</b>, so nothing in it is deployed, and the ones who do deploy the script read a separator. That is so of nearly
/// every ending, since a name can't stand after it: <c>END</c>, a <c>WHERE</c>, a table's columns. It rests on ScriptDom taking whatever the server takes. That
/// was compared on 27 Dec 2026 over some 1,500 texts with <c>SET PARSEONLY ON</c>, and <c>JoinedBatchObservationTests</c> repeats the comparison for a statement of
/// each kind.
/// </para>
/// <para>
/// <b>A batch that parses</b> has <c>GO</c> as a name, since a <c>;</c> ends its statement. An alias of a table changes nothing, nor does the name of a
/// transaction that begins or is committed. After <c>RETURN</c> it is a column of nothing, which the server refuses. What else it may be changes what is made.
/// So does whatever follows a module's definition, which becomes part of its body, and what a <c>RETURN</c>, a <c>GOTO</c> or a <c>THROW</c> before it may skip.
/// </para>
/// </remarks>
internal static class JoinedBatches
{
    /// <summary>The first of <paramref name="separators"/> whose batch the server reads otherwise than in parts, and how it reads it, as a clause; null when none is.</summary>
    /// <param name="text">The script's text.</param>
    /// <param name="start">Where the joined batch starts.</param>
    /// <param name="end">Where it ends: the next separator, or the end of the text.</param>
    /// <param name="separators">Those between, in order.</param>
    /// <param name="isCounted">Whether the separator that ends it gives a count other than 1, which is then the count of every part.</param>
    public static (SentSeparator At, string How)? Misread(string text, int start, int end, IReadOnlyList<SentSeparator> separators, bool isCounted)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(separators);

        // ScriptDom would read a GO on a line of its own as a separator, so another name of its length stands for it.
        var joined = text[start..end].ToCharArray();
        foreach (var separator in separators)
        {
            if (separator.IsText)
                (joined[separator.Start - start], joined[separator.Start - start + 1]) = ('G', '_');
            else
                Array.Fill(joined, ' ', separator.Start - start, separator.End - separator.Start);
        }

        // The setting the batch starts with isn't asked for: a "…" is a name with one and a string with the other, and either may be the one that parses.
        return Misread(new string(joined), true) ?? Misread(new string(joined), false);

        (SentSeparator At, string How)? Misread(string sent, bool quotedIdentifier)
        {
            var script = new SqlParser(quotedIdentifier).Parse(new StringReader(sent), out var errors, start, 1, 1) as TSqlScript;
            if (errors.Count > 0 || script?.Batches is not [{ Statements: [var first, ..] statements }])
                return null;
            var isModule = first is ProcedureStatementBodyBase or TriggerStatementBody or ViewStatementBody;
            var names = new Names(first, isModule);
            script.Accept(names);
            var starts = separators.Select(s => s.Start).ToHashSet();
            var last = script.ScriptTokenStream.LastOrDefault(t => IsWritten(t) && !starts.Contains(t.Offset))?.Offset ?? start;
            foreach (var separator in separators)
            {
                var name = separator.IsText ? names.At.GetValueOrDefault(separator.Start, new Name("a name", ChangesWhat: true)) : default;
                if (name.IsRefused)
                    return null;
                var isJoined = last >= separator.End && (isModule || names.Exits.Any(e => e < separator.Start));
                var isWithin = !separator.IsText && statements.Any(s => s.StartOffset < separator.Start && separator.Start < s.StartOffset + s.FragmentLength);
                if (name.ChangesWhat || isJoined || isWithin || isCounted)
                    return (separator, How(name.What, isJoined || isWithin, isCounted));
            }

            return null;
        }
    }

    private static string How(string? name, bool isJoined, bool isCounted) =>
        string.Join(", and ", new[]
        {
            name is null ? null : $"reads GO as {name}",
            isJoined ? "takes what follows for more of what stands before" : null,
            isCounted && !isJoined ? "runs the batches on both sides as often as the count after them says" : null,
        }.Where(part => part is not null));

    private static bool IsWritten(TSqlParserToken token) => token.TokenType is not
        (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment or TSqlTokenType.Semicolon or TSqlTokenType.EndOfFile);

    /// <summary>What the server reads a <c>GO</c> as.</summary>
    /// <param name="What">In words.</param>
    /// <param name="ChangesWhat">Whether what is made differs for it.</param>
    /// <param name="IsRefused">Whether the server refuses the batch for it.</param>
    private readonly record struct Name(string? What, bool ChangesWhat = false, bool IsRefused = false);

    /// <summary>What each name in a joined batch that may be a <c>GO</c> is, by its offset, and where each <c>RETURN</c>, <c>GOTO</c> and <c>THROW</c> stands, which what follows may be skipped by (<see cref="ScriptProgress"/>).</summary>
    private sealed class Names(TSqlStatement first, bool isModule) : TSqlFragmentVisitor
    {
        public Dictionary<int, Name> At { get; } = [];

        public List<int> Exits { get; } = [];

        private readonly List<(int Start, int End)> inserts = [];
        private bool makesATable;

        public override void Visit(TableReferenceWithAlias node) => Add(node.Alias, new Name("the alias of the table before it"));

        public override void Visit(InsertStatement node) => inserts.Add((node.StartOffset, node.StartOffset + node.FragmentLength));

        public override void Visit(SelectStatement node) => makesATable |= node.Into is not null;

        // A column's name counts where a module or a new table has the column. An INSERT goes by position, and the result of a script's own SELECT is nobody's.
        public override void Visit(SelectScalarExpression node) => Add(
            node.ColumnName?.Identifier,
            new Name("the name of the column before it", ChangesWhat: (isModule || makesATable) && !inserts.Any(i => i.Start <= node.StartOffset && node.StartOffset < i.End)));

        public override void Visit(ExecuteParameter node) => Add(node.ParameterValue, new Name("an argument of the procedure called before it", ChangesWhat: true));

        // At the start of a batch it is a call of a procedure that isn't there: an error, after which the batch goes on.
        public override void Visit(ExecuteStatement node) =>
            Add((node.ExecuteSpecification?.ExecutableEntity as ExecutableProcedureReference)?.ProcedureReference, new Name("a procedure to call", ChangesWhat: node != first));

        public override void Visit(TransactionStatement node) => Add(node.Name, new Name("the name of a transaction", ChangesWhat: node is RollbackTransactionStatement));

        public override void Visit(ReturnStatement node)
        {
            Exits.Add(node.StartOffset);
            if (node.Expression is ColumnReferenceExpression)
                Add(node.Expression, new Name(null, IsRefused: true));
        }

        public override void Visit(GoToStatement node) => Exits.Add(node.StartOffset);

        public override void Visit(ThrowStatement node) => Exits.Add(node.StartOffset);

        private void Add(TSqlFragment? name, Name read)
        {
            if (name is not null)
                At[name.StartOffset] = read;
        }
    }
}
