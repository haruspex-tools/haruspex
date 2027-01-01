using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// A script of the source, or an element of a package, whose statements are read together: its batches run one after another in one session, so a later one has the temporary tables of an earlier.
/// </summary>
/// <param name="Kept">Its statements, without those that define a module.</param>
/// <param name="All">The same statements, in one list.</param>
/// <param name="Names">What they name.</param>
internal sealed record Script(EquatableArray<KeptStatement> Kept, StatementList All, WrittenNames Names)
{
    /// <summary>Its path, as a location names it.</summary>
    public string File => Kept[0].Span.File;

    /// <summary>Whether it is a deployment script.</summary>
    public bool IsDeployed => Kept[0].IsDeployed;

    /// <summary>Whether it is an element of a package, which is no script.</summary>
    public bool IsElement => Kept[0].IsElement;

    /// <summary>For each of its statements, whether it may run in another database, since a <c>USE</c> before or in it names one; empty where none may.</summary>
    public EquatableArray<bool> Away { get; init; } = [];

    /// <summary>Whether what is at a place in it may run in another database.</summary>
    /// <param name="at">The place.</param>
    public bool IsAway(SourceLocation at)
    {
        // The last statement that begins at the place or before it.
        var (from, to) = (0, Away.Count);
        while (from < to)
        {
            var middle = (from + to) / 2;
            var start = Kept[middle].Span.Start;
            if ((start.Line, start.Column).CompareTo((at.Line, at.Column)) <= 0)
                from = middle + 1;
            else
                to = middle;
        }

        return from > 0 && Away[from - 1];
    }

    /// <summary>Reads each script of a source.</summary>
    /// <param name="kept">What was kept of the source.</param>
    /// <param name="names">What names mean in it.</param>
    public static IEnumerable<Script> In(KeptSource kept, ModelNames names)
    {
        List<EquatableArray<KeptStatement>> scripts = [.. kept.Statements.GroupBy(s => (s.Span.File, s.IsDeployed, s.Statements.ScriptTokenStream)).Select(s => (EquatableArray<KeptStatement>)[.. s])];
        List<string> leaving = [.. scripts.Where(s => s[0].IsDeployed && s.Any(k => Uses(k).Any(u => !IsOwn(u, names)))).Select(s => s[0].Span.File)];
        foreach (var each in scripts)
        {
            var all = ListOf(each.Select(s => s.Statements.Statements[0]));
            yield return new Script(each, all, names.In(all, new NamePlace(each[0].Span, SchemaSearch.Caller)))
            {
                // Deployment scripts run in one session and may include each other, so one that leaves the database may leave it for the rest.
                Away = each[0].IsDeployed && leaving.Count > 0 ? AwayIn(each, leaving.Any(l => l != each[0].Span.File), names) : [],
            };
        }
    }

    private static EquatableArray<bool> AwayIn(EquatableArray<KeptStatement> each, bool isAway, ModelNames names)
    {
        var found = new List<bool>();
        foreach (var kept in each)
        {
            var uses = Uses(kept);
            if (kept.Statements.Statements[0] is UseStatement use)
                isAway = !IsOwn(use, names);

            // One under an IF may not run, so it may leave the database and never surely comes back.
            else
                isAway |= uses.Any(u => !IsOwn(u, names));
            found.Add(isAway);
        }

        return [.. found];
    }

    private static IReadOnlyList<UseStatement> Uses(KeptStatement kept) => [.. Statements.In(kept.Statements).OfType<UseStatement>()];

    private static bool IsOwn(UseStatement use, ModelNames names) => names.IsThisDatabase(use.DatabaseName.Value);

    /// <summary>The statements that are its own, and those that are only what an object is.</summary>
    /// <remarks>
    /// <c>CREATE TABLE</c>, <c>ALTER TABLE … ADD</c> and <c>CREATE INDEX</c> say what an object is, whenever the script is run, so what they name is the object's. Under an <c>IF</c>, and in a deployment
    /// script, whose statements may or may not leave what they say, one is a thing the script does too.
    /// </remarks>
    public (IReadOnlyList<KeptStatement> Own, IReadOnlyList<KeptStatement> Declaring) Apart()
    {
        if (IsDeployed)
            return (Kept, []);
        var declaring = Kept.Where(Declares).ToList();
        return ([.. Kept.Except(declaring)], declaring);
    }

    /// <summary>Statements in a list of their own.</summary>
    /// <param name="statements">At least one.</param>
    public static StatementList ListOf(IEnumerable<TSqlStatement> statements)
    {
        var list = new StatementList();
        foreach (var statement in statements)
            list.Statements.Add(statement);
        list.ScriptTokenStream = list.Statements[0].ScriptTokenStream;
        list.FirstTokenIndex = list.Statements[0].FirstTokenIndex;
        list.LastTokenIndex = list.Statements[^1].LastTokenIndex;
        return list;
    }

    private bool Declares(KeptStatement kept) => IsDeclaration(kept.Statements.Statements[0])
        && !Names.Names.Any(n => n.Use == NameUse.Writes && n.Statement == kept.Span.Start && (n.Meaning.Kind is MeaningKind.Elsewhere or MeaningKind.TemporaryTable || n.Parts.Name.StartsWith('#')));

    /// <summary>Whether a statement does nothing but say what an object is.</summary>
    /// <param name="statement">The statement.</param>
    public static bool IsDeclaration(TSqlStatement statement) => statement is CreateTableStatement { SelectStatement: null } or AlterTableAddTableElementStatement
        or CreateIndexStatement or CreateXmlIndexStatement or CreateSelectiveXmlIndexStatement or CreateColumnStoreIndexStatement or CreateSpatialIndexStatement
        or CreateTypeStatement or CreateSequenceStatement or CreateSynonymStatement or CreateXmlSchemaCollectionStatement or CreateAssemblyStatement
        or CreateQueueStatement or CreateRuleStatement or CreateDefaultStatement or CreateAggregateStatement or CreateSecurityPolicyStatement;
}
