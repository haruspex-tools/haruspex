using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The temporary tables and cursors that a body has surely made when it reaches each of its statements, so that a use there is of its own and not its
/// caller's. A body that uses one it hasn't made uses its caller's, and one it has made may be gone again: dropped by the body, by a procedure it calls or by a
/// trigger a write fires, or undone by a rollback, and the name is then the caller's (observed, for a drop in each of the three). So the statements that may stand
/// between are a closed list, and any other ends what was made before it.
/// </summary>
internal sealed class OwnNames
{
    private readonly Dictionary<TSqlStatement, HashSet<string>> at = new(ReferenceEqualityComparer.Instance);

    /// <summary>Reads <paramref name="fragment"/>.</summary>
    /// <param name="fragment">A body's statements; anything else makes nothing.</param>
    /// <param name="before">What whoever runs the statements has made already (<see cref="ForText"/>).</param>
    public OwnNames(TSqlFragment fragment, IReadOnlySet<string>? before = null)
    {
        // A GOTO may jump over what makes a name, and SET NOEXEC ON or SET FMTONLY ON passes over it (observed: A_body_that_makes_a_temporary_table_may_still_read_its_callers).
        var skips = new SkipFinder();
        fragment.Accept(skips);
        if (!skips.Found && fragment is StatementList { Statements: var statements })
            Run(statements, [.. before ?? (HashSet<string>)[]]);
    }

    /// <summary>What SQL that is run from a string at <paramref name="statement"/> has from the body that runs it: its temporary tables, and its cursors that are surely <c>GLOBAL</c> (observed: 16916 for a local one).</summary>
    /// <param name="statement">The innermost statement that runs it.</param>
    public HashSet<string> ForText(TSqlStatement? statement) =>
        statement is not null && at.TryGetValue(statement, out var made)
            ? [.. made.Where(n => !n.StartsWith(Local, StringComparison.Ordinal) && !n.StartsWith(Unsaid, StringComparison.Ordinal))]
            : [];

    /// <summary>Whether the temporary table <paramref name="name"/> is the body's own at <paramref name="statement"/>.</summary>
    /// <param name="name">Its name, with its <c>#</c>. One in another case may be another table, so it isn't taken for it.</param>
    /// <param name="statement">The innermost statement that uses it.</param>
    public bool HasTable(string name, TSqlStatement? statement) => Has(name, statement);

    /// <summary>Whether the cursor <paramref name="name"/> is the body's own at <paramref name="statement"/>.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="isGlobal">Whether the use says <c>GLOBAL</c>, which passes over a local cursor (observed).</param>
    /// <param name="statement">The innermost statement that uses it.</param>
    public bool HasCursor(string name, bool isGlobal, TSqlStatement? statement) =>
        Has(Global + name, statement) || (!isGlobal && (Has(Local + name, statement) || Has(Unsaid + name, statement)));

    /// <summary>Where a cursor's declaration says it is known.</summary>
    /// <param name="definition">The declaration.</param>
    public static CursorScope ScopeOf(CursorDefinition? definition) =>
        definition?.Options.Any(o => o.OptionKind == CursorOptionKind.Local) == true ? CursorScope.Local
        : definition?.Options.Any(o => o.OptionKind == CursorOptionKind.Global) == true ? CursorScope.Global
        : CursorScope.Unsaid;

    // A name can hold any of these characters but not begin with one after a '#', so a table's and a cursor's never meet.
    private const string Local = "local ";
    private const string Global = "global ";
    private const string Unsaid = "cursor ";

    private bool Has(string key, TSqlStatement? statement) => statement is not null && at.TryGetValue(statement, out var made) && made.Contains(key);

    /// <summary>
    /// What is surely there after <paramref name="statements"/>, from what is before them, and what is there at every point among them, which is all a block that may
    /// be left early leaves.
    /// </summary>
    private (HashSet<string> After, HashSet<string> Throughout) Run(IEnumerable<TSqlStatement> statements, HashSet<string> before)
    {
        HashSet<string> now = [.. before];
        HashSet<string> throughout = [.. before];
        foreach (var statement in statements)
        {
            at[statement] = [.. now];

            // A cursor reads the tables that were there when it was declared. Where one has been dropped since, opening it fails (16943, observed: A_body_that_makes_a_temporary_table_may_still_read_its_callers).
            if (statement is DeclareCursorStatement { CursorDefinition.Select: { } declared })
                at[declared] = at[statement];
            else if (statement is SetVariableStatement { CursorDefinition.Select: { } given })
                at[given] = at[statement];
            var (after, inside) = Step(statement, now);
            throughout.IntersectWith(inside);
            throughout.IntersectWith(after);
            now = after;
        }

        return (now, throughout);
    }

    private (HashSet<string> After, HashSet<string> Throughout) Step(TSqlStatement statement, HashSet<string> before)
    {
        switch (statement)
        {
            case BeginEndBlockStatement block:
                return Run(block.StatementList.Statements, before);
            case IfStatement branch:
                var (afterThen, inThen) = Run([branch.ThenStatement], before);
                var (afterElse, inElse) = branch.ElseStatement is { } other ? Run([other], before) : (before, before);
                return ([.. afterThen.Intersect(afterElse)], [.. inThen.Intersect(inElse)]);
            case WhileStatement loop:
                // Each pass starts with what the one before left, so the first is read for that and the second for what each statement has.
                var (_, inOnce) = Run([loop.Statement], before);
                var (_, inAll) = Run([loop.Statement], inOnce);
                return (inAll, inAll);
            case TryCatchStatement attempt:
                var (afterTry, inTry) = Run(attempt.TryStatements.Statements, before);
                var (afterCatch, inCatch) = Run(attempt.CatchStatements.Statements, inTry);
                return ([.. afterTry.Intersect(afterCatch)], [.. inTry.Intersect(inCatch)]);

            case CreateTableStatement { SchemaObjectName: var made } when Binder.Temporary(made) is not null:
                return With(made.BaseIdentifier.Value);
            case SelectStatement { Into: { } into }:
                return Binder.Temporary(into) is not null ? With(into.BaseIdentifier.Value) : ([], []);
            case DropTableStatement drop when drop.Objects.All(o => o.BaseIdentifier.Value.StartsWith('#')):
                return Without(drop.Objects.Select(o => o.BaseIdentifier.Value));
            case DeclareCursorStatement { Name.Value: var cursor, CursorDefinition: var definition }:
                var scope = ScopeOf(definition) switch
                {
                    CursorScope.Local => Local,
                    CursorScope.Global => Global,
                    _ => Unsaid,
                };
                return With(scope + cursor);
            case DeallocateCursorStatement { Cursor.Name: { } gone }:
                return gone.Identifier is { Value: var closed } ? Without([Local + closed, Global + closed, Unsaid + closed]) : (before, before);

            case InsertStatement or UpdateStatement or DeleteStatement or MergeStatement:
                return WritesOnlyItsOwn((DataModificationStatement)statement) ? (before, before) : AfterOthers();
            case TruncateTableStatement { TableName: var name } when IsTemporary(name):
            case AlterTableStatement { SchemaObjectName: var altered } when IsTemporary(altered) && statement is not AlterTableSwitchStatement:
            case IndexStatement { OnName: var indexed } when IsTemporary(indexed):

            // On any other table it fires a database's trigger FOR UPDATE_STATISTICS, which can drop what the body made (observed, by the same test).
            case UpdateStatisticsStatement { SchemaObjectName: var counted } when IsTemporary(counted):
            case SetIdentityInsertStatement:
            case SelectStatement or DeclareVariableStatement or DeclareTableVariableStatement or SetVariableStatement or PredicateSetStatement or SetRowCountStatement
                or SetTransactionIsolationLevelStatement or SetTextSizeStatement or SetStatisticsStatement or SetCommandStatement
                or PrintStatement or RaiseErrorStatement or ThrowStatement or ReturnStatement or BreakStatement or ContinueStatement
                or BeginTransactionStatement or CommitTransactionStatement or SaveTransactionStatement
                or OpenCursorStatement or FetchCursorStatement or CloseCursorStatement:
                return (before, before);
            case WaitForStatement { Statement: null }:
                return (before, before);
            default:
                return AfterOthers();
        }

        (HashSet<string> After, HashSet<string> Throughout) With(string name) => ([.. before, name], before);

        (HashSet<string> After, HashSet<string> Throughout) Without(IEnumerable<string> names)
        {
            // One that the server's collation may take for a name dropped may be gone too.
            List<string> gone = [.. names];
            HashSet<string> left = [.. before.Where(n => !gone.Exists(g => NameComparison.Server.May(g, n)))];
            return (left, left);
        }

        // Nothing but its own body takes a local cursor away.
        (HashSet<string> After, HashSet<string> Throughout) AfterOthers()
        {
            HashSet<string> left = [.. before.Where(n => n.StartsWith(Local, StringComparison.Ordinal))];
            return (left, left);
        }
    }

    private static bool IsTemporary(SchemaObjectName? name) => name?.BaseIdentifier?.Value.StartsWith('#') == true;

    /// <summary>
    /// Whether a write changes only temporary tables and table variables by their own names, and runs nothing: a write to any other object may fire a trigger, and
    /// <c>INSERT … EXEC</c> calls a procedure. An alias or a CTE that hides what is written counts as another object.
    /// </summary>
    private static bool WritesOnlyItsOwn(DataModificationStatement statement)
    {
        var finder = new WriteFinder();
        statement.Accept(finder);
        return finder.IsOwn;
    }

    private sealed class WriteFinder : TSqlFragmentVisitor
    {
        private readonly List<string> written = [];
        private readonly List<string> given = [];
        private bool Others { get; set; }

        public bool IsOwn => !Others && !written.Any(w => given.Any(g => NameComparison.Server.May(g, w)));

        public override void Visit(DataModificationSpecification node)
        {
            Write(node.Target);
            if (node.OutputIntoClause is { IntoTable: var into })
                Write(into);
        }

        public override void Visit(ExecuteSpecification node) => Others = true;

        public override void Visit(CommonTableExpression node) => given.Add(node.ExpressionName.Value);

        public override void Visit(TableReferenceWithAlias node)
        {
            if (node.Alias is { Value: var alias })
                given.Add(alias);
        }

        private void Write(TableReference target)
        {
            if (target is NamedTableReference { SchemaObject: { } name } && IsTemporary(name))
                written.Add(name.BaseIdentifier.Value);
            else if (target is not VariableTableReference)
                Others = true;
        }
    }

    /// <summary>Finds what may pass over any statement of the body.</summary>
    private sealed class SkipFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(GoToStatement node) => Found = true;

        public override void Visit(PredicateSetStatement node) => Found |= (node.Options & (SetOptions.NoExec | SetOptions.FmtOnly | SetOptions.ParseOnly)) != 0;
    }
}
