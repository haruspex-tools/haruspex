using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What may keep a script's own statement from running, from standing, or from running in the same database as one before it, met in the order
/// the script is written: so that a check it validates is trusted again only where the server certainly has it so (<see cref="Enforcement.CertainSince"/>;
/// observed: Dynamic_sql_disables_and_validates_a_check_as_the_same_statement_does).
/// </summary>
/// <param name="into">What the source declares, whose <see cref="SchemaDeclarations.Enforcement"/> gives the order.</param>
/// <param name="batches">Where each batch starts, in order; none for a text of one.</param>
/// <param name="own">The batches' own statements, which certainly run unless something stops them.</param>
internal sealed class ScriptProgress(SchemaDeclarations into, IReadOnlyList<int> batches, IReadOnlySet<object> own)
{
    /// <summary>The options that change neither whether a later statement runs nor when it is committed. Any other counts as one that does.</summary>
    private const SetOptions Harmless = SetOptions.QuotedIdentifier | SetOptions.ConcatNullYieldsNull | SetOptions.CursorCloseOnCommit | SetOptions.ArithAbort | SetOptions.ArithIgnore
        | SetOptions.NoCount | SetOptions.NumericRoundAbort | SetOptions.AnsiNullDfltOff | SetOptions.AnsiNullDfltOn | SetOptions.AnsiNulls | SetOptions.AnsiPadding
        | SetOptions.AnsiWarnings | SetOptions.ForcePlan | SetOptions.RemoteProcTransactions | SetOptions.XactAbort;

    private readonly int first = into.Enforcement.Count;

    // What is validated in a transaction still open: its order, and the order it would run since were the transaction committed.
    private readonly List<(int Order, int Since)> uncommitted = [];
    private int batch;
    private int sinceExit;
    private int sinceStop;
    private int sinceTransaction;
    private int open;
    private bool isImplicit;

    // Whether the batch may have ended since a transaction began, so that a COMMIT after that may not run.
    private bool mayHaveLeftOpen;

    private int Now => into.Enforcement.Count;

    private int Since => Math.Max(sinceExit, sinceStop);

    /// <summary>Goes past a statement that isn't in a module's body.</summary>
    /// <param name="statement">The statement, the next in the order written, at any depth.</param>
    public void Pass(TSqlStatement statement)
    {
        while (batch + 1 < batches.Count && batches[batch + 1] <= statement.StartOffset)
            (batch, sinceExit, mayHaveLeftOpen) = (batch + 1, 0, false);

        switch (statement)
        {
            case ReturnStatement or GoToStatement or ThrowStatement:
                sinceExit = Now;
                mayHaveLeftOpen |= open > 0;
                break;
            case UseStatement:
                sinceStop = Now;
                break;
            case PredicateSetStatement set when (set.Options & ~Harmless) != 0:
                // Under implicit transactions, each statement after a commit begins one again (ANSI_DEFAULTS turns them on too).
                sinceStop = Now;
                isImplicit |= set.IsOn && (set.Options & (SetOptions.ImplicitTransactions | SetOptions.AnsiDefaults)) != 0;
                break;
            case BeginTransactionStatement:
                (open, sinceTransaction) = (open + 1, Now);
                break;
            case CommitTransactionStatement:
                if (own.Contains(statement) && !mayHaveLeftOpen && open > 0 && --open == 0)
                    Commit();
                sinceTransaction = Now;
                break;
            case RollbackTransactionStatement:
                RollBack();
                break;
        }
    }

    /// <summary>Records the enforcement a statement validates by, once <see cref="Pass"/> has gone past the statement.</summary>
    /// <param name="validation">The enforcement.</param>
    public void Validate(Enforcement validation)
    {
        if (open > 0)
            uncommitted.Add((Now, Since));
        into.Enforcement.Add(validation with { CertainSince = isImplicit ? int.MaxValue : open > 0 ? Math.Max(Since, sinceTransaction) : Since });
    }

    /// <summary>What was validated in the transaction stands, where nothing after it may have kept the commit from running.</summary>
    private void Commit()
    {
        foreach (var (order, since) in uncommitted.Where(u => !isImplicit && Since <= u.Order))
            into.Enforcement[order] = into.Enforcement[order] with { CertainSince = since };
        uncommitted.Clear();
    }

    /// <summary>What the script validated before a <c>ROLLBACK</c>, which may undo it, restores nothing.</summary>
    private void RollBack()
    {
        for (var i = first; i < into.Enforcement.Count; i++)
        {
            if (into.Enforcement[i].Validates)
                into.Enforcement[i] = into.Enforcement[i] with { TopLevel = false };
        }
    }
}
