using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What a query file sets that decides whether SQL Server compiles its text, or only parses it. A module can't hold it (1059).</summary>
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

    private sealed class Finder : TSqlFragmentVisitor
    {
        public PredicateSetStatement? Last { get; private set; }

        public override void Visit(PredicateSetStatement node)
        {
            if ((node.Options & SetOptions.ParseOnly) != 0 && (Last is null || Last.StartOffset < node.StartOffset))
                Last = node;
        }
    }
}
