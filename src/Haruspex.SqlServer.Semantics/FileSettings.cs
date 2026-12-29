using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What a query file sets that decides whether SQL Server compiles its text, and how it reads it.</summary>
public static class FileSettings
{
    /// <summary>
    /// Whether the server only parses the file, for a <c>SET PARSEONLY ON</c>: it then binds nothing, and the call succeeds and returns nothing. The <c>SET</c> takes effect as the
    /// batch is parsed, so the last one written counts, wherever it stands, even in a branch that never runs. <c>SET NOEXEC</c> and <c>SET FMTONLY</c> are no such options: they
    /// wait until they run, after the whole file is compiled (observed: <c>QueryFileRefusalObservationTests</c>).
    /// </summary>
    /// <param name="statements">A query file's statements.</param>
    public static bool IsOnlyParsed(StatementList statements)
    {
        ArgumentNullException.ThrowIfNull(statements);
        var finder = new Finder();
        statements.Accept(finder);
        return finder.Last is { IsOn: true };
    }

    /// <summary>
    /// Whether the file holds a <c>SET SHOWPLAN</c>, which the server refuses first (1067), or turns <c>QUOTED_IDENTIFIER</c> off, by itself or by <c>ANSI_DEFAULTS</c>, and has something
    /// in double quotes. That is a string to the server, wherever the <c>SET</c> stands before it, and a name to haruspex.
    /// </summary>
    /// <param name="statements">A query file's statements.</param>
    public static bool IsReadOtherwise(StatementList statements)
    {
        ArgumentNullException.ThrowIfNull(statements);
        var finder = new Finder();
        statements.Accept(finder);
        return finder.ShowsPlans || (finder.TurnsQuotedOff && Enumerable.Range(statements.FirstTokenIndex, statements.LastTokenIndex - statements.FirstTokenIndex + 1)
            .Any(i => statements.ScriptTokenStream[i].Text is ['"', ..]));
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public PredicateSetStatement? Last { get; private set; }

        public bool ShowsPlans { get; private set; }

        public bool TurnsQuotedOff { get; private set; }

        public override void Visit(PredicateSetStatement node)
        {
            if ((node.Options & SetOptions.ParseOnly) != 0 && (Last is null || Last.StartOffset < node.StartOffset))
                Last = node;
            ShowsPlans |= (node.Options & (SetOptions.ShowPlanAll | SetOptions.ShowPlanText | SetOptions.ShowPlanXml)) != 0;
            TurnsQuotedOff |= !node.IsOn && (node.Options & (SetOptions.QuotedIdentifier | SetOptions.AnsiDefaults)) != 0;
        }
    }
}
