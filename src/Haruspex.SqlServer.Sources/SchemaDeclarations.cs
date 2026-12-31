using System.Diagnostics.CodeAnalysis;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What a folder's scripts declare, as each <see cref="ScriptReader"/> reads it, before the passes that settle what is in
/// effect: every definition, every statement that changes one later, and every statement that may disable a constraint.
/// </summary>
/// <remarks>
/// It is the reading's one mutable state, written by the script readers in file order and read once, by
/// <see cref="ToModel"/>. A folder doesn't say the order its scripts run in, so nothing is applied across scripts while
/// reading: each script adds what its own order leaves (<see cref="Settle{T}"/>), a change is recorded beside the definition it
/// changes, and the passes decide what the model says of each.
/// </remarks>
internal sealed class SchemaDeclarations
{
    /// <summary>
    /// How the database compares names, which decides which object a statement that writes another spelling may be about
    /// (<see cref="ObjectsMeant"/>): set before anything is read, from the collations the source or the config file names.
    /// </summary>
    public NameComparison Names { get; init; } = NameComparison.Of(null, null);

    /// <summary>What keeps the statements as they were parsed; null where nobody asked for them.</summary>
    public StatementKeeper? Keeper { get; init; }

    /// <summary>The texts read, for a name that may be either of two declared ones.</summary>
    public Spellings Spellings => field ??= new Spellings(Names);

    /// <summary>Problems found while reading: parse errors and objects defined twice.</summary>
    public List<Diagnostic> Diagnostics { get; } = [];

    /// <summary>The tables, by name, each as its <c>CREATE TABLE</c> declares it.</summary>
    public Dictionary<ObjectName, Table> Tables { get; } = [];

    /// <summary>The first statement that changes a table in a way the model does not apply, by table.</summary>
    public Dictionary<ObjectName, Redefinition> TableChanges { get; } = [];

    /// <summary>
    /// Every <c>ALTER TABLE … DROP PERIOD FOR SYSTEM_TIME</c>, in the order read: a change only to a table with a hidden column,
    /// which it makes visible (<c>WeakeningStatements</c>).
    /// </summary>
    public List<Redefinition> PeriodDrops { get; } = [];

    /// <summary>The primary keys and unique constraints <c>ALTER TABLE … ADD CONSTRAINT</c> adds, in the order read.</summary>
    public List<AddedKey> AddedKeys { get; } = [];

    /// <summary>
    /// The key index each <c>CREATE FULLTEXT INDEX</c> names, by table, in the order read. A drop is passed over: a table has one
    /// full-text index at most, so a source that drops one and creates another creates it twice, and both are kept
    /// (<see cref="Table.FullTextKeys"/>); one dropped and never created again leaves the search an error (7601), not a value.
    /// </summary>
    public List<(ObjectName Table, FullTextKey Key)> FullTextKeys { get; } = [];

    /// <summary>The alias and CLR types.</summary>
    public Dictionary<ObjectName, UserType> UserTypes { get; } = [];

    /// <summary>The procedures, each from its <c>CREATE</c> or <c>CREATE OR ALTER</c>.</summary>
    public Dictionary<ObjectName, Procedure> Procedures { get; } = [];

    /// <summary>Each script's change to each procedure, in the order read (<see cref="Change{T}"/>).</summary>
    public Dictionary<ObjectName, List<Change<Procedure>>> ProcedureChanges { get; } = [];

    /// <summary>
    /// Every <c>CREATE OR ALTER</c> of a procedure or a function, in the order read: it replaces one whose name is the same under the
    /// database's collation, though written another way (<see cref="DefinitionsInEffect.Modules"/>).
    /// </summary>
    public List<Redefinition> CreatedOrAltered { get; } = [];

    /// <summary>Every definition of a number other than 1 of a numbered procedure, wherever it is, in the order read (<see cref="SettleNumbers"/>).</summary>
    public List<OtherNumber> OtherNumbers { get; } = [];

    /// <summary>The functions, each from its <c>CREATE</c> or <c>CREATE OR ALTER</c>.</summary>
    public Dictionary<ObjectName, Function> Functions { get; } = [];

    /// <summary>Each script's change to each function, in the order read (<see cref="Change{T}"/>).</summary>
    public Dictionary<ObjectName, List<Change<Function>>> FunctionChanges { get; } = [];

    /// <summary>Each script's definition of each view, in the order read.</summary>
    public Dictionary<ObjectName, List<ViewDefinition>> Views { get; } = [];

    /// <summary>
    /// The synonyms, each as its script leaves it (a synonym dropped and created again is its last <c>CREATE</c>); a second
    /// definition of one name is reported (<see cref="Define{T}"/>).
    /// </summary>
    public Dictionary<ObjectName, Synonym> Synonyms { get; } = [];

    /// <summary>
    /// Every <c>CREATE SYNONYM</c> that isn't a batch's own statement, read wherever it is: under <c>IF</c>, in a block or in a body,
    /// or in a deployment script. Whether it runs isn't knowable, so it may (<see cref="SettleSynonyms"/>).
    /// </summary>
    public List<Synonym> ConditionalSynonyms { get; } = [];

    /// <summary>Every definition of every DML trigger, in the order read.</summary>
    public List<Trigger> Triggers { get; } = [];

    /// <summary>Every definition of every trigger on the database or the server, in the order read.</summary>
    public List<DdlTrigger> DdlTriggers { get; } = [];

    /// <summary>The foreign keys with an action, in the order read.</summary>
    public List<CascadingKey> CascadingKeys { get; } = [];

    /// <summary>Every <c>ALTER TABLE … NOCHECK CONSTRAINT</c> and <c>… WITH CHECK CHECK CONSTRAINT</c>, wherever it is, in the order read.</summary>
    public List<Enforcement> Enforcement { get; } = [];

    /// <summary>What the procedures and triggers read, wherever each is created, may do to the transaction of a script that runs them.</summary>
    public ModuleTransactions ModuleTransactions { get; } = new();

    /// <summary>Every <c>ALTER TABLE … ALTER COLUMN … ADD MASKED</c> and <c>… DROP MASKED</c>, wherever it is, in the order read.</summary>
    public List<MaskChange> MaskChanges { get; } = [];

    /// <summary>Every <c>sp_rename</c> that may rename a column, in the order read.</summary>
    public List<ColumnRename> ColumnRenames { get; } = [];

    /// <summary>
    /// Every change to a table a body writes without a schema: the executing user's default schema decides which table it is, so it may
    /// be any of that name (<see cref="ToModel"/>). Each is also in <see cref="TableChanges"/> under <c>dbo</c>.
    /// </summary>
    public List<Redefinition> AnySchemaTableChanges { get; } = [];

    /// <summary>
    /// The table changes that may be of a table whose name is written otherwise, since a SQLCMD variable nothing sets is part of either name
    /// (<see cref="WrittenName"/>): whether the name has its schema, and the tables that stand all the same, since the script creates them after it.
    /// </summary>
    public List<(Redefinition Change, bool Qualified, IReadOnlySet<ObjectName> Standing)> VariableTableChanges { get; } = [];

    /// <summary>Every statement that may make a name appear or take one away after the definitions, in the order read (<see cref="NameChange"/>).</summary>
    public List<NameChange> NameChanges { get; } = [];

    /// <summary>Every object a script renames or moves before it creates another of the name, in the order read.</summary>
    public List<SetAside> SetAside { get; } = [];

    /// <summary>
    /// Every name any statement makes or takes away, wherever it is, a definition's own among them, in the order read
    /// (<see cref="Replacements"/>).
    /// </summary>
    public List<NameChange> NamesWritten { get; } = [];

    /// <summary>Every <c>sp_rename</c> whose arguments aren't all literals, so that it may take any name away.</summary>
    public List<SourceLocation> NamesNotRead { get; } = [];

    /// <summary>
    /// Each table or view that a statement fails without, with the first such statement (<see cref="Sources.NeededTables"/>): one of them that the source
    /// doesn't define is in the database all the same. By the names as written, since two that differ in case are two tables where case counts.
    /// </summary>
    public Dictionary<(string Schema, string Name), NameChange> NeededTables { get; } = [];

    /// <summary>What the scripts' own statements may do to an object whose name is written otherwise, through a SQLCMD variable nothing sets.</summary>
    public VariableNames VariableNames { get; } = new();

    /// <summary>Every <c>ALTER INDEX … DISABLE</c>, <c>ALTER TABLE … DROP CONSTRAINT</c> and <c>DROP INDEX</c>, wherever it is.</summary>
    public List<KeyDisable> KeyDisables { get; } = [];

    /// <summary>What may have SQL Server scan a table for one of its keys (<see cref="KeyScans"/>).</summary>
    public KeyScans KeyScans { get; } = new();

    /// <summary>The names scripts take away or change a part of, outside any module (<see cref="ScriptCreations.TakenAway"/>).</summary>
    public List<string> TakenAway { get; } = [];

    /// <summary>The names scripts give what no other record holds (<see cref="ScriptCreations.OtherNames"/>).</summary>
    public List<ObjectName> OtherNames { get; } = [];

    /// <summary>The tables a statement gives a unique key after their definition (<see cref="DatabaseModel.GivenKeys"/>).</summary>
    public List<ObjectName> GivenKeys { get; } = [];

    /// <summary>The schemas a script drops and doesn't create after (<see cref="ScriptCreations.DroppedSchemas"/>).</summary>
    public List<string> DroppedSchemas { get; } = [];

    /// <summary>
    /// The first statement of a pre- or post-deployment script that creates, alters or drops each procedure, function or view: a
    /// deployment runs it after the model is deployed, so the definition the model holds is not the one the database is left with.
    /// </summary>
    public Dictionary<ObjectName, Redefinition> Deployed { get; } = [];

    /// <summary>The deployment scripts that couldn't be read in full, each with the names in it that are doubted.</summary>
    public List<UnreadDeployment> UnreadDeployments { get; } = [];

    /// <summary>Every extended property the scripts or packages set, update or drop, in the order read (<see cref="DatabaseModel.ExtendedProperties"/>).</summary>
    public List<ExtendedProperty> ExtendedProperties { get; } = [];

    /// <summary>The XML schema collections, each as its <c>CREATE XML SCHEMA COLLECTION</c> declares it.</summary>
    public Dictionary<ObjectName, XmlSchemaCollection> XmlSchemaCollections { get; } = [];

    /// <summary>The sequences, each with the type its <c>CREATE SEQUENCE</c> declares.</summary>
    public Dictionary<ObjectName, Sequence> Sequences { get; } = [];

    /// <summary>The schemas created, in the order read (<see cref="SchemaCreations"/>).</summary>
    public List<CreatedSchema> Schemas { get; } = [];

    /// <summary>The name of each constraint an <c>ALTER TABLE … ADD</c> adds, in its table's schema, in the order read.</summary>
    public List<ObjectName> AddedConstraints { get; } = [];

    /// <summary>The assemblies, each as its <c>CREATE ASSEMBLY</c> creates it, by name without case, as the server matches it.</summary>
    public Dictionary<string, ClrAssembly> Assemblies { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The names of the assemblies an <c>ALTER ASSEMBLY</c> changes, in the order read: what an assembly then is depends on the order
    /// the scripts run in and on bytes they may not hold, so none of them is said to be unchanged.
    /// </summary>
    public List<string> AlteredAssemblies { get; } = [];

    /// <summary>
    /// Every <c>ALTER XML SCHEMA COLLECTION … ADD</c>, in the order read: the collection it adds to and the schema's text, null when
    /// it is not a literal. Each must run after the collection is created, so each adds to it whatever order the scripts run in.
    /// </summary>
    public List<(ObjectName Collection, string? Schema, bool IsNational)> XmlSchemaAdditions { get; } = [];

    /// <summary>
    /// Whether nothing is declared: no definition, no change to one, no name made or taken away, nothing that may disable a constraint,
    /// and no error. A script that only drops a type under another spelling counts, since without it the type's first definition would be
    /// claimed (<see cref="Replacements"/>). Every record above counts, so a property added there must be added here too
    /// (<c>SchemaDeclarationsTests</c> lists them); a warning alone leaves the declarations empty, since it changes nothing that is read. So
    /// do <see cref="TakenAway"/>, <see cref="OtherNames"/>, <see cref="DroppedSchemas"/>, <see cref="CreatedOrAltered"/>, <see cref="KeyScans"/>,
    /// <see cref="NeededTables"/>, <see cref="VariableNames"/>, <see cref="Doubted"/> and <see cref="ModuleTransactions"/>, which only cast doubt on what the others hold.
    /// </summary>
    public bool IsEmpty =>
        !Diagnostics.Any(d => d.IsError)
        && Tables.Count == 0 && TableChanges.Count == 0 && PeriodDrops.Count == 0 && AddedKeys.Count == 0 && FullTextKeys.Count == 0 && UserTypes.Count == 0
        && Procedures.Count == 0 && ProcedureChanges.Count == 0 && OtherNumbers.Count == 0 && Functions.Count == 0 && FunctionChanges.Count == 0
        && Views.Count == 0 && Synonyms.Count == 0 && ConditionalSynonyms.Count == 0 && Triggers.Count == 0 && DdlTriggers.Count == 0
        && CascadingKeys.Count == 0 && Enforcement.Count == 0 && MaskChanges.Count == 0 && KeyDisables.Count == 0
        && ColumnRenames.Count == 0 && AnySchemaTableChanges.Count == 0 && VariableTableChanges.Count == 0 && NameChanges.Count == 0 && SetAside.Count == 0 && NamesWritten.Count == 0 && NamesNotRead.Count == 0
        && Deployed.Count == 0 && UnreadDeployments.Count == 0 && ExtendedProperties.Count == 0
        && XmlSchemaCollections.Count == 0 && XmlSchemaAdditions.Count == 0 && Sequences.Count == 0 && Schemas.Count == 0 && AddedConstraints.Count == 0
        && Assemblies.Count == 0 && AlteredAssemblies.Count == 0;

    /// <summary>Adds a definition, or reports a second one of the same name, keeping the first.</summary>
    public void Define<T>(Dictionary<ObjectName, T> into, ObjectName name, T definition, SourceLocation at)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (!into.TryAdd(name, definition))
            Diagnostics.Add(Twice(name, at, into.Keys.First(k => k.Equals(name)), (into[name] as SchemaObject)?.Span.Start));
    }

    /// <summary>
    /// Adds an assembly; a second of the same name leaves neither one's definition held, since which the database has depends on
    /// the order the scripts run in, and a second <c>CREATE ASSEMBLY</c> of it fails on the server.
    /// </summary>
    public void Define(ClrAssembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (!Assemblies.TryAdd(assembly.Name, assembly))
            Assemblies[assembly.Name] = Assemblies[assembly.Name] with { Definition = null };
    }

    /// <summary>What each script defines in a transaction, or after something that may leave one open, in the order read.</summary>
    public List<DoubtedDefinition> Doubted { get; } = [];

    /// <summary>Records what a script says of the transaction that a definition is in.</summary>
    /// <param name="space">The set of names it is in; null for an assembly.</param>
    /// <param name="name">What it defines.</param>
    /// <param name="within">What the script says; null where it is in none.</param>
    public void Doubt(NameSet? space, ObjectName name, DefinitionRuns? within)
    {
        if (within is not null)
            Doubted.Add(new DoubtedDefinition(space, name, within));
    }

    /// <summary>
    /// Whether what a script leaves in a transaction may be rolled back: where it doesn't surely commit it, or runs something that may undo that. Asked once every script is
    /// read, since any of them may define what runs.
    /// </summary>
    /// <param name="within">What the script says of the transaction; null where there is none.</param>
    public bool MayBeUndone(DefinitionRuns? within) => within is not null && (!within.IsCommitted || ModuleTransactions.MayUndo(within.Runs));

    /// <summary>
    /// HAR1002 for <paramref name="name"/>, defined at <paramref name="at"/> after <paramref name="first"/>. Where the two are
    /// spelt differently (<c>dbo.Item</c>, <c>dbo.ITEM</c>) they differ only in case, which a database that compares names by
    /// case takes as two objects: the message names both and where each is, as HAR1022 does for every other namespace
    /// (<see cref="CaseVariants"/>).
    /// </summary>
    /// <param name="name">The name as the second definition writes it.</param>
    /// <param name="at">Where the second definition is.</param>
    /// <param name="first">The name as the first definition writes it.</param>
    /// <param name="firstAt">Where the first definition is, when known.</param>
    internal static Diagnostic Twice(ObjectName name, SourceLocation at, ObjectName first, SourceLocation? firstAt) =>
        string.Equals(first.ToString(), name.ToString(), StringComparison.Ordinal)
            ? new Diagnostic(SourceCodes.DefinedTwice, $"{name} is defined more than once.", at)
            : new Diagnostic(
                SourceCodes.DefinedTwice,
                $"{name} is defined more than once: {first}{(firstAt is null ? "" : $" ({firstAt})")} and {name} ({at}), {CaseVariants.Alike}.",
                at);

    /// <summary>
    /// What one script leaves of each procedure or function it names: a definition it makes is defined (a second, from another
    /// script, is reported), with the doubt it leaves as a change; a definition it only alters, or none, is a change.
    /// </summary>
    public void Settle<T>(IEnumerable<ScriptOutcome<T>> outcomes, Dictionary<ObjectName, T> created, Dictionary<ObjectName, List<Change<T>>> changes)
        where T : Module
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var outcome in outcomes)
        {
            if (outcome.Standing is not null)
                Doubt(NameSet.Objects, outcome.Name, outcome.Within);
            if (outcome is { Standing: { } made, Established: true, At: { } at })
            {
                Define(created, outcome.Name, made, at);
                if (outcome.Why is { } doubt)
                    Changes(changes, outcome.Name).Add(new Change<T>(doubt, null));
            }
            else if (outcome.Why is { } why)
            {
                Changes(changes, outcome.Name).Add(new Change<T>(why, outcome.Standing));
            }
        }
    }

    /// <summary>
    /// What one script leaves of each view it names: the definition that stands, with the doubt it leaves. A view the script
    /// drops last is not followed, as no drop of a view is elsewhere.
    /// </summary>
    public void Settle(IEnumerable<ScriptOutcome<ViewDefinition>> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        foreach (var outcome in outcomes)
        {
            if (outcome.Standing is not { } standing)
                continue;
            Doubt(NameSet.Objects, outcome.Name, outcome.Within);
            var definition = outcome.Why is { } doubt && (outcome.Established || doubt.InAnotherCaseThan is not null) ? standing with { View = standing.View with { Redefinition = doubt } } : standing;
            if (!Views.TryGetValue(outcome.Name, out var definitions))
                Views[outcome.Name] = definitions = [];
            definitions.Add(definition);
        }
    }

    /// <summary>
    /// The synonyms the model holds, once every script is read; the first call reports what it finds, so it is made before a
    /// read gathers its diagnostics. A synonym is the definition its batches leave. A <c>CREATE SYNONYM</c> that may run
    /// (<see cref="ConditionalSynonyms"/>) and names another target leaves which target stands unknown: it is reported as a second
    /// definition (HAR1002, which stops the run), as a <c>CREATE</c> after a drop that may not run is, and the synonym is left out.
    /// One that only such statements create, all of them with one target, is that target: if none runs there is no synonym, and a
    /// read through it fails rather than reads another object
    /// (<c>docs/decisions/0112-a-script-is-parsed-as-the-server-parses-each-batch.md</c>).
    /// </summary>
    public IReadOnlyList<Synonym> SettleSynonyms()
    {
        if (synonymsInEffect is { } settled)
            return settled;

        var result = new List<Synonym>();
        var conditional = ConditionalSynonyms.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var synonym in Synonyms.Values)
        {
            var others = conditional.Remove(synonym.Name, out var created) ? created : [];
            if (Reported(synonym, others))
                result.Add(synonym);
        }

        foreach (var created in conditional.Values)
        {
            if (Reported(created[0], created.Skip(1)))
                result.Add(created[0]);
        }

        return synonymsInEffect = result;
    }

    /// <summary>
    /// Reports each definition of a number other than 1 of a numbered procedure (HAR1025), once every script is read, since any of
    /// them may define number 1. Called once, for the database whose procedures are described: those of another database it refers
    /// to are never called by name here, so nothing is said of them.
    /// </summary>
    public void SettleNumbers()
    {
        if (OtherNumbers.Count == 0)
            return;
        var defined = ProceduresInEffect().Select(p => p.Name).ToHashSet();
        foreach (var other in OtherNumbers)
        {
            var lacking = defined.Contains(other.Name) ? "" : $" The source doesn't define number 1, so nothing is known of {other.Name}, and it has no function.";
            Diagnostics.Add(new Diagnostic(
                SourceCodes.NumberNotRead,
                $"{other.Name};{other.Number} isn't read: haruspex reads only number 1 of a numbered procedure, the one a call of {other.Name} runs. Give it a name of its own.{lacking}",
                other.At));
        }
    }

    /// <summary>
    /// The procedures as the scripts leave them, each marked as numbered where another number of its group was passed over: what is
    /// set on the group's name is then on every number of it (<see cref="Procedure.Numbered"/>).
    /// </summary>
    private IEnumerable<Procedure> ProceduresInEffect()
    {
        var numbered = OtherNumbers.Select(o => o.Name).ToHashSet();
        return DefinitionsInEffect.Modules(Procedures, ProcedureChanges, (procedure, why) => procedure with { Redefinition = why }, alterAloneStands: true, CreatedOrAltered.Where(c => c.Statement == RedefiningStatement.CreateOrAlterProcedure), Meant())
            .Select(p => numbered.Contains(p.Name) ? p with { Numbered = true } : p);
    }

    /// <summary>The synonyms <see cref="SettleSynonyms"/> settled, or null before it is called.</summary>
    private List<Synonym>? synonymsInEffect;

    /// <summary>
    /// Whether every one of <paramref name="others"/> stands for what <paramref name="standing"/> does; each that doesn't is reported
    /// where it is.
    /// </summary>
    private bool Reported(Synonym standing, IEnumerable<Synonym> others)
    {
        var agree = true;
        foreach (var other in others.Where(o => !SameTarget(o.For, standing.For)))
        {
            Diagnostics.Add(new Diagnostic(
                SourceCodes.DefinedTwice,
                $"{other.Name} may be created again here, for {other.For} rather than {standing.For}, by a statement that may not run, so which definition stands isn't known.",
                other.Span.Start));
            agree = false;
        }

        return agree;
    }

    /// <summary>Whether two synonyms stand for the same name, compared part by part as SQL Server compares names, ignoring case.</summary>
    private static bool SameTarget(SynonymTarget one, SynonymTarget other) =>
        string.Equals(one.Server, other.Server, StringComparison.OrdinalIgnoreCase)
        && string.Equals(one.Database, other.Database, StringComparison.OrdinalIgnoreCase)
        && string.Equals(one.Schema, other.Schema, StringComparison.OrdinalIgnoreCase)
        && string.Equals(one.Name, other.Name, StringComparison.OrdinalIgnoreCase);

    private static List<Change<T>> Changes<T>(Dictionary<ObjectName, List<Change<T>>> changes, ObjectName name)
        where T : Module
    {
        if (!changes.TryGetValue(name, out var list))
            changes[name] = list = [];
        return list;
    }

    /// <summary>
    /// Each table with what other statements say of it: its masks changed, the keys added to it, the constraints and keys no longer
    /// trusted, the key of each full-text index (<see cref="FullTextKeys"/>), and what may have it scanned for a key (<see cref="KeyScans"/>). Every such
    /// statement names its table, so each table is asked of only those that write a name that may be its own, in any schema, and not of every one in the source.
    /// </summary>
    private IEnumerable<Table> TablesInEffect(ObjectsMeant meant)
    {
        var (enforcement, disables) = RenamedConstraints();
        var masks = meant.ByName(MaskChanges, m => m.Table);
        var added = meant.ByName([.. AddedKeys.Where(k => !ModuleTransactions.MayUndo(k, Names))], k => k.Table);
        var enforced = meant.ByName(enforcement, e => e.Table);
        var disabled = meant.ByName(disables, d => d.Table);
        var fullText = meant.ByName(FullTextKeys, k => k.Table);
        var scanned = KeyScans.Settle(meant, Tables.Keys, [.. TableChanges.Keys], Views.Keys);
        foreach (var table in Tables.Values)
        {
            var name = table.Name.Name;
            var trusted = scanned(ConstraintTrust.Trusted(AddedKey.Into(MaskChange.Applied(table, masks(name), meant, MayBeUndone), added(name), meant), enforced(name), disabled(name), meant, ModuleTransactions));
            List<FullTextKey> keys = [.. fullText(name).Where(k => k.Table == table.Name).Select(k => k.Key)];
            yield return keys.Count == 0 ? trusted : trusted with { FullTextKeys = [.. trusted.FullTextKeys, .. keys] };
        }
    }

    /// <summary>
    /// The level type of what a package's column or index property is on, from everything read: a package may set one on what
    /// another package of the database defines (<see cref="Dacpacs.PackageProperties.Settle"/>). Null when nothing defines it.
    /// </summary>
    private string? ColumnOwner(ObjectName owner) =>
        Tables.ContainsKey(owner) ? "TABLE"
        : Views.ContainsKey(owner) ? "VIEW"
        : Functions.GetValueOrDefault(owner) is InlineFunction or TableFunction ? "FUNCTION"
        : null;

    /// <summary>The level type of what a package's parameter property is on, from everything read; null when nothing defines it.</summary>
    private string? ParameterOwner(ObjectName owner) =>
        Procedures.ContainsKey(owner) ? "PROCEDURE" : Functions.ContainsKey(owner) ? "FUNCTION" : null;

    /// <summary>
    /// Reads the application's query files for what they may change, as deployment scripts are: each may run at any time, so a
    /// <c>NOCHECK</c>, a bulk load, a name made or taken away, or a module or trigger created in one counts
    /// (<see cref="WeakeningStatements.ReadQuery"/>). Called once every script of the project is read, before its synonyms or its
    /// model are settled.
    /// </summary>
    /// <param name="queries">The query files; none when null.</param>
    public void ReadQueries(IEnumerable<QueryFile>? queries)
    {
        foreach (var query in queries ?? [])
        {
            Spellings.Add(query.Path, query.Text);
            WeakeningStatements.ReadQuery(query, this);
        }
    }

    /// <summary>The model: each object's definition in effect, as the passes settle it, in the model's own order.</summary>
    /// <param name="settings">The database's settings, when the source records them (<see cref="DatabaseModel.Settings"/>).</param>
    /// <param name="unread">What the source refers to but couldn't read (<see cref="DatabaseModel.Unread"/>).</param>
    /// <param name="databases">The other databases the source holds the schema of (<see cref="DatabaseModel.Databases"/>).</param>
    /// <param name="keysNotEnforced">
    /// Whether the database is built for a platform other than SQL Server or Azure SQL Database, so that no table's key holds,
    /// whatever its scripts declare (<see cref="TargetPlatform.WithoutKeys"/>).
    /// </param>
    public DatabaseModel ToModel(DatabaseSettings? settings = null, IEnumerable<UnreadPart>? unread = null, IReadOnlyDictionary<string, DatabaseModel>? databases = null, bool keysNotEnforced = false)
    {
        var meant = Meant();
        var deployed = DefinitionsInEffect.Deployed(Deployed, UnreadDeployments, meant);
        var changed = TablesChangedAnywhere(meant);
        var replaced = new Replacements(Names, NamesWritten, NamesNotRead);
        foreach (var name in Declared())
            replaced.Ask(NameSet.Objects, name.Name, name.Span.Start);
        foreach (var type in UserTypes.Values)
            replaced.Ask(NameSet.Types, type.Name, type.Span.Start);
        foreach (var collection in XmlSchemaCollections.Values)
            replaced.Ask(NameSet.XmlSchemaCollections, collection.Name, collection.Span.Start);
        foreach (var table in Tables.Keys)
        {
            if (replaced.Object(table) is { } why)
                changed.TryAdd(table, why);
        }

        // What a script may roll back: the first such transaction of each, by name.
        var undone = Doubted.Where(d => MayBeUndone(d.Runs)).ToList();
        var undoneObjects = undone.Where(d => d.Space == NameSet.Objects)
            .GroupBy(d => d.Name).ToDictionary(g => g.Key, g => new Redefinition(g.Key, RedefiningStatement.Transaction, g.First().Runs.Began) { Timing = RedefinitionTiming.SameScript });
        foreach (var table in Tables.Keys)
        {
            if (undoneObjects.TryGetValue(table, out var why))
                changed.TryAdd(table, why);
        }

        // A type, a synonym, a sequence or an XML schema collection keeps no change of its own, so what its name means is what is in doubt.
        var undoneNames = undone.Where(d => d.Space is NameSet.Types or NameSet.XmlSchemaCollections || (d.Space == NameSet.Objects && (Synonyms.ContainsKey(d.Name) || Sequences.ContainsKey(d.Name))))
            .Select(d => new NameChange(d.Space ?? NameSet.Objects, d.Name.Schema, d.Name.Name, Appears: false, "BEGIN TRANSACTION", d.Runs.Began) { Move = RedefiningStatement.Transaction, Timing = RedefinitionTiming.SameScript });

        List<NameChange> names = [.. NamesChanged([.. NameChanges, .. undoneNames, .. SetAside.Where(s => s.IsDoubted(NamesWritten, Names)).Select(s => s.Taken), .. replaced.Changes])];
        var lacking = Lacking(meant);
        List<ObjectName> made = [.. Made(names).Union(lacking.Select(l => new ObjectName(l.Schema ?? "dbo", l.Name ?? "")))];
        var named = VariableNames.Changes(Deployed.Values, Names);
        var moved = new Moves(names, Names);
        foreach (var table in Tables.Keys)
        {
            if ((moved.Of(table) ?? VariableNames.InAnotherCase(table, Names)) is { } why)
                changed.TryAdd(table, why);
        }

        var namesMade = NamesMade();
        var (doubted, doubts) = SpellingDoubts(changed, namesMade);
        Redefinition? Left(Module module) => undoneObjects.GetValueOrDefault(module.Name) ?? doubted.GetValueOrDefault(module.Name) ?? deployed(module.Name) ?? VariableNames.InAnotherCase(module.Name, Names) ?? named(module) ?? replaced.Object(module.Name) ?? moved.Of(module.Name);
        Redefinition? Renamed(View view) => ColumnRenames.FirstOrDefault(r => r.May(view.Name, ColumnRename.Columns(view), meant))?.Of(view.Name);
        var taken = meant.ByName([.. TakenAway.Distinct(StringComparer.Ordinal)], t => t.Length == 0 ? null : new ObjectName("dbo", t));
        bool IsTaken(string name) => taken(name).Any(t => t.Length == 0 || MayBe(t, name));
        T AsLeft<T>(T named)
            where T : SchemaObject => SchemaDeclarations.AsLeft(named, IsTaken, undone.Any(d => d.Name == named.Name));
        return new(
            [.. TablesInEffect(meant).Select(t => keysNotEnforced ? TargetPlatform.WithoutKeys(t) : t).Select(AsLeft)],
            UserTypes.Values.Select(AsLeft),
            ProceduresInEffect()
                .Select(p => p with { Redefinition = Timed(p, p.Redefinition ?? Left(p) ?? moved.Of(p)) }),
            DefinitionsInEffect.Modules(Functions, FunctionChanges, (function, why) => function with { Redefinition = why }, alterAloneStands: false, CreatedOrAltered.Where(c => c.Statement == RedefiningStatement.CreateOrAlterFunction), meant)
                .Select(f => f with { Redefinition = Timed(f, f.Redefinition ?? Left(f)) }).Select(AsLeft),
            DefinitionsInEffect.Views(Views, meant).Select(v => v with { Redefinition = Timed(v, v.Redefinition ?? Left(v) ?? Renamed(v)) }).Select(AsLeft),
            SettleSynonyms(),
            Triggers,
            VariableNames.Between(CascadingKeys, [.. Tables.Keys, .. made], Names),
            [.. changed.Values.Concat(DefinitionsInEffect.TablesChangedAfter(Tables, changed, PeriodDrops, UnreadDeployments, meant))
                .Select(change => Timed(Tables.GetValueOrDefault(change.Name), change))])
        {
            Settings = settings,
            DefaultCollation = settings?.Collation,
            CatalogCollation = settings?.CatalogCollation,
            Unread = [.. unread ?? []],
            Databases = databases ?? new Dictionary<string, DatabaseModel>(),
            ExtendedProperties = [.. ExtendedProperties.Select(p => Dacpacs.PackageProperties.Settle(p, ColumnOwner, ParameterOwner))],
            XmlSchemaCollections = [.. XmlSchemaCollections.Values.Select(c => WithAdditions(c, meant))],
            Sequences = [.. Sequences.Values.Select(AsLeft)],
            Schemas = [.. Schemas.Where(s => !DroppedSchemas.Any(d => MayBe(d, s.Name)))],
            OtherNames = [.. AddedConstraints, .. OtherNames],
            GivenKeys = GivenKeys,
            Assemblies = [.. Assemblies.Values.Select(a => undone.Any(d => d.Space is null && MayBe(d.Name.Name, a.Name)) || AlteredAssemblies.Any(n => MayBe(n, a.Name)) || IsReplaced(a) ? a with { Definition = null } : a)],
            DdlTriggers = DdlTriggers,
            NameChanges = [.. names, .. Mistaken(lacking, meant), .. doubts],
            TriggersThroughVariable = [.. VariableNames.On(Triggers, [.. Tables.Keys, .. Views.Keys, .. made], Names)],
            NamesMade = namesMade,
            Kept = Keeper?.Kept,
            UnreadScripts = [.. UnreadDeployments.Select(u => u.Script)],
        };
    }

    /// <summary>
    /// What isn't known because a name is written that may be either of two (<see cref="Sources.Spellings"/>): each table, added to <paramref name="changed"/>, each module, and the names
    /// themselves. <paramref name="made"/> are looked at too (<see cref="NamesMade"/>). An object counts where its own name, or that of one of its columns or parameters, is one of the two.
    /// </summary>
    private (Dictionary<ObjectName, Redefinition> Modules, List<NameChange> Names) SpellingDoubts(Dictionary<ObjectName, Redefinition> changed, List<(NameSet Space, ObjectName Name, SourceLocation At)> made)
    {
        if (Names.IgnoresCase)
            return ([], []);
        var objects = Spellings.Objects([.. Declared().Select(o => o.Name).Concat(MadeIn(NameSet.Objects)).Distinct()]);
        foreach (var declared in Tables.Values)
            Add(objects, declared.Name, declared.Columns);
        foreach (var (name, parameters) in Procedures.Values.Select(p => (p.Name, p.Parameters)).Concat(Functions.Values.Select(f => (f.Name, f.Parameters))))
        {
            if (Spellings.Parts(name, [.. parameters.Select(p => p.Name)]) is { } respelling)
                objects.TryAdd(name, respelling);
        }

        var types = Spellings.Objects([.. UserTypes.Keys.Concat(MadeIn(NameSet.Types)).Distinct()]);
        foreach (var type in UserTypes.Values.OfType<TableType>())
            Add(types, type.Name, type.Columns);
        var collections = Spellings.Objects([.. XmlSchemaCollections.Keys.Concat(MadeIn(NameSet.XmlSchemaCollections)).Distinct()]);
        foreach (var (table, change) in objects.Where(o => Tables.ContainsKey(o.Key)))
            changed[table] = change;
        return (objects, [.. Changes(NameSet.Objects, objects), .. Changes(NameSet.Types, types), .. Changes(NameSet.XmlSchemaCollections, collections)]);

        void Add(Dictionary<ObjectName, Redefinition> into, ObjectName owner, IEnumerable<Column> columns)
        {
            if (Spellings.Parts(owner, [.. columns.Select(c => c.Name)]) is { } respelling)
                into.TryAdd(owner, respelling);
        }

        IEnumerable<ObjectName> MadeIn(NameSet space) => made.Where(m => m.Space == space).Select(m => m.Name);

        static IEnumerable<NameChange> Changes(NameSet space, Dictionary<ObjectName, Redefinition> found) =>
            found.Select(f => new NameChange(space, f.Key.Schema, f.Key.Name, true, "", f.Value.At) { Respelling = f.Value.Respelling });
    }

    /// <summary>
    /// Every name a statement gives an object, wherever it is: under a condition, in a string that is run, by <c>SELECT … INTO</c>. One the source doesn't declare may be the other of two
    /// that may meet all the same. Written without a schema in a body, it may be of any. None where the collation ignores case, since no two meet there.
    /// </summary>
    private List<(NameSet Space, ObjectName Name, SourceLocation At)> NamesMade()
    {
        if (Names.IgnoresCase)
            return [];
        List<string> schemas = [.. Declared().Concat(UserTypes.Values).Concat(XmlSchemaCollections.Values).Select(o => o.Name.Schema).Append("dbo").Distinct(StringComparer.Ordinal)];
        return
        [
            .. NamesWritten.Where(c => c is { Appears: true, Name: not null })
                .SelectMany(c => (c.Schema is { } schema ? [schema] : schemas).Select(s => (c.Space, new ObjectName(s, c.Name ?? ""), c.At))).DistinctBy(m => (m.Space, m.Item2)),
        ];
    }

    /// <summary>The change, known to be in the script that defines <paramref name="defined"/> where it is.</summary>
    [return: NotNullIfNotNull(nameof(change))]
    private static Redefinition? Timed(SchemaObject? defined, Redefinition? change) =>
        change is { Timing: RedefinitionTiming.AnotherScript } && defined?.Span.Start.File == change.At.File ? change with { Timing = RedefinitionTiming.SameScript } : change;

    /// <summary>Every change of a name, with those that a script's own statements make together, or make through a variable (<see cref="Sources.VariableNames"/>).</summary>
    /// <param name="found">Those that count by themselves.</param>
    private IEnumerable<NameChange> NamesChanged(IReadOnlyList<NameChange> found) => VariableNames.Of(
        found,
        [
            .. Tables.Values.Select(t => (NameSet.Objects, (SchemaObject)t)),
            .. Procedures.Values.Select(p => (NameSet.Objects, (SchemaObject)p)),
            .. Functions.Values.Select(f => (NameSet.Objects, (SchemaObject)f)),
            .. DefinitionsInEffect.Views(Views, Meant()).Select(v => (NameSet.Objects, (SchemaObject)v)),
            .. SettleSynonyms().Select(s => (NameSet.Objects, (SchemaObject)s)),
            .. Sequences.Values.Select(s => (NameSet.Objects, (SchemaObject)s)),
            .. UserTypes.Values.Select(t => (NameSet.Types, (SchemaObject)t)),
            .. XmlSchemaCollections.Values.Select(c => (NameSet.XmlSchemaCollections, (SchemaObject)c)),
        ],
        // One that is only dropped is none (DefinitionsInEffect).
        [.. ProceduresInEffect().Select(p => p.Name), .. FunctionChanges.Where(c => c.Value[0].Altered is not null).Select(c => c.Key)],
        [.. ModuleSchemas()],
        UnreadDeployments,
        Names);

    /// <summary>The schemas of the modules, each of which a name without one is looked for in first.</summary>
    private IEnumerable<string> ModuleSchemas() =>
        new[] { Procedures.Keys, Functions.Keys, Views.Keys, Triggers.Select(t => t.Name) }.SelectMany(n => n).Select(n => n.Schema).Distinct(StringComparer.Ordinal);

    /// <summary>The tables and views that a statement needs and the source defines no table, view or synonym for, in the order read.</summary>
    private List<NameChange> Lacking(ObjectsMeant meant)
    {
        var defined = meant.ByName([.. Tables.Keys, .. Views.Keys, .. Synonyms.Keys, .. ConditionalSynonyms.Select(s => s.Name)], n => n);
        return [.. NeededTables.Where(n => !defined(n.Key.Name).Any(d => IsOne(new ObjectName(n.Key.Schema, n.Key.Name), d))).Select(n => n.Value)];
    }

    /// <summary>Whether two names are one object's, as the database's collation has them (<see cref="WrittenName.Is"/>).</summary>
    private bool IsOne(ObjectName a, ObjectName b) => WrittenName.Is(a.Schema, b.Schema, Names) && WrittenName.Is(a.Name, b.Name, Names);

    /// <summary>
    /// Those of <paramref name="lacking"/> that a name without a schema would be taken for another object than: any that isn't in <c>dbo</c>, since that is the last schema looked
    /// in. One of <c>dbo</c> itself is what such a name is taken for, unless the source defines an object of the name in another schema.
    /// </summary>
    private IEnumerable<NameChange> Mistaken(IEnumerable<NameChange> lacking, ObjectsMeant meant)
    {
        var defined = meant.ByName([.. Tables.Keys, .. Views.Keys, .. Synonyms.Keys, .. Functions.Keys], n => n);
        return lacking.Where(n => !NameComparison.Folds(n.Schema ?? "dbo", "dbo") || defined(n.Name ?? "").Any(d => MayBe(n.Name ?? "", d.Name)));
    }

    /// <summary>The names that a statement gives an object and the source defines no table or view of, which a trigger or a key through a variable may be on too.</summary>
    private List<ObjectName> Made(IEnumerable<NameChange> names) =>
        [
            .. names.Where(c => c is { Appears: true, Space: NameSet.Objects, Name: not null })
                .SelectMany(c => ModuleSchemas().Append("dbo").Append(c.Schema).OfType<string>().Where(s => c.Schema is null || s == c.Schema).Select(s => new ObjectName(s, c.Name ?? "")))
                .Distinct().Where(n => !Tables.ContainsKey(n) && !Views.ContainsKey(n)),
        ];

    /// <summary>The object, marked as one that may not stand where a script may take it away or rename it or a part of it.</summary>
    private static T AsLeft<T>(T named, Func<string, bool> isTaken, bool isUndone)
        where T : SchemaObject =>
        named.MayNotStand is null && isUndone ? named with { MayNotStand = "a transaction that may be rolled back" }
        : named.MayNotStand is null && isTaken(named.Name.Name) ? named with { MayNotStand = "a statement that drops, moves or renames it" } : named;

    /// <summary>Every object whose name is in the one set a schema's tables, views, synonyms, functions, procedures and sequences share.</summary>
    private IEnumerable<SchemaObject> Declared() =>
        [.. Tables.Values, .. Views.Values.Select(v => v[0].View), .. Synonyms.Values, .. ConditionalSynonyms, .. Functions.Values, .. Procedures.Values, .. Sequences.Values];

    /// <summary>
    /// Whether an assembly may have been dropped and made again by another spelling of its name. Two defined under one spelling have no
    /// definition either (<see cref="Define(ClrAssembly)"/>).
    /// </summary>
    private bool IsReplaced(ClrAssembly assembly) =>
        Assemblies.Keys.Any(n => n != assembly.Name && Names.May(n, assembly.Name))
        && NamesWritten.Any(c => c is { Appears: false, Statement: "DROP ASSEMBLY", Name: { } dropped } && MayBe(dropped, assembly.Name));

    /// <summary>Which of the objects read a statement may be about, from the name it writes.</summary>
    private ObjectsMeant Meant() => new(Names, [.. Tables.Keys, .. Views.Keys, .. Synonyms.Keys, .. Functions.Keys, .. Procedures.Keys]);

    /// <summary>Whether a name written may be a declared one: ignoring case, as every name here is found, or as the database's collation or a SQLCMD variable in either may make them one.</summary>
    private bool MayBe(string written, string declared) => NameComparison.Folds(written, declared) || WrittenName.MayBe(written, declared, Names);

    /// <summary>
    /// The first change of each table: one that names it, one whose name for it the database may take for the table's, or one a body
    /// writes without a schema (<see cref="AnySchemaTableChanges"/>), which may be of a table of that name in any schema; or the rename of a
    /// column of it (<see cref="ColumnRenames"/>).
    /// </summary>
    private Dictionary<ObjectName, Redefinition> TablesChangedAnywhere(ObjectsMeant meant)
    {
        var changed = new Dictionary<ObjectName, Redefinition>(TableChanges);
        if (TableChanges.Count > 0)
        {
            var otherwise = meant.Otherwise(TableChanges.Where(c => !meant.Declares(c.Key)).Select(c => (c.Key, c.Value)));
            foreach (var table in Tables.Keys)
            {
                if (otherwise(table) is { } change)
                    changed.TryAdd(table, change with { Name = table });
            }
        }

        foreach (var change in AnySchemaTableChanges)
        {
            foreach (var table in Tables.Keys.Where(t => meant.May(change.Name, false, t)))
                changed.TryAdd(table, change with { Name = table });
        }

        // A table defined through a variable may be the one a change names, whatever name that is.
        var throughVariable = Tables.Keys.Where(WrittenName.HoldsVariable).ToList();
        foreach (var (change, qualified, standing) in VariableTableChanges)
        {
            foreach (var table in (WrittenName.HoldsVariable(change.Name) ? Tables.Keys : (IEnumerable<ObjectName>)throughVariable).Where(t => !standing.Contains(t) && meant.May(change.Name, qualified, t)))
                changed.TryAdd(table, change with { Name = table, IsThroughVariable = true });
        }

        foreach (var table in throughVariable.Where(t => !changed.ContainsKey(t)))
        {
            if (TableChanges.Values.FirstOrDefault(c => !WrittenName.HoldsVariable(c.Name) && meant.May(c.Name, true, table)) is { } change)
                changed[table] = change with { Name = table, IsThroughVariable = true };
        }

        foreach (var table in Tables.Values)
        {
            if (ColumnRenames.FirstOrDefault(r => r.May(table.Name, table.Columns.Select(c => c.Name), meant)) is { } renamed)
                changed.TryAdd(table.Name, renamed.Of(table.Name));
        }

        return changed;
    }

    /// <summary>
    /// The disables, with a check or a key that <c>sp_rename</c> may rename counted as one that may be disabled: a later
    /// <c>NOCHECK CONSTRAINT</c> or <c>ALTER INDEX … DISABLE</c> may name it by its new name, which no table declares
    /// (<see cref="NamesWritten"/>, which holds a script's own renames too).
    /// </summary>
    private (List<Enforcement> Enforcement, List<KeyDisable> Disables) RenamedConstraints()
    {
        // One that may rename any object leaves nothing claimed of any table, its checks and keys included.
        var renamed = NamesWritten.Where(c => c is { Space: NameSet.Objects, Appears: false, Move: RedefiningStatement.Rename, Name: not null }).ToList();
        if (renamed.Count == 0)
            return (Enforcement, KeyDisables);
        List<Enforcement> enforcement = [.. Enforcement];
        List<KeyDisable> disables = [.. KeyDisables];
        foreach (var change in renamed)
        {
            foreach (var table in Tables.Values.Where(t => change.Schema is null || MayBe(change.Schema, t.Name.Schema)))
            {
                foreach (var check in table.Checks.Select(c => c.Name).OfType<string>().Where(n => change.Name is { } old && MayBe(old, n)))
                    enforcement.Add(new Enforcement(table.Name, true, false, [check], change.At, enforcement.Count, false, null));
                foreach (var key in table.UniqueKeys.Where(k => k.Name is { } named && change.Name is { } old && MayBe(old, named)))
                    disables.Add(new KeyDisable(table.Name, true, key.Name, change.At));
            }
        }

        return (enforcement, disables);
    }

    /// <summary>
    /// A collection with the schemas <c>ALTER XML SCHEMA COLLECTION … ADD</c> adds to it after its own, and the declarations of them
    /// all, compiled together; none known when any of its schemas is not a literal. An addition to a collection the source doesn't
    /// define adds to nothing the model holds.
    /// </summary>
    private XmlSchemaCollection WithAdditions(XmlSchemaCollection collection, ObjectsMeant meant)
    {
        // One that writes another name the database may take for this collection's may add to it, so what it holds isn't known.
        // In another case it adds to a second collection, which may have stood before the script, where case counts, and may do where that isn't known.
        var additions = XmlSchemaAdditions.Where(a => a.Collection.Equals(collection.Name) && Names.Compare(a.Collection.Schema, collection.Name.Schema) != NameMatch.Different
            && Names.Compare(a.Collection.Name, collection.Name.Name) != NameMatch.Different).ToList();
        var added = additions.Select(a => meant.Surely(a.Collection, collection.Name) ? a.Schema : null)
            .Concat(XmlSchemaAdditions.Where(a => !XmlSchemaCollections.ContainsKey(a.Collection) && Names.May(a.Collection.Name, collection.Name.Name) && Names.May(a.Collection.Schema, collection.Name.Schema)).Select(_ => (string?)null))
            .ToList();
        var whole = added.Count == 0 ? collection
            : collection.Schemas.Count == 0 || added.Any(a => a is null) ? collection with { Schemas = [] }
            : collection with { Schemas = [.. collection.Schemas, .. added.OfType<string>()], WithoutN = [.. collection.WithoutN, .. additions.Where(a => !a.IsNational).Select(a => a.Schema).OfType<string>()] };
        return whole with { Declarations = XmlSchemaReader.Read(whole.Schemas), Documents = XmlSchemaCanonicalForm.Digests(whole.Schemas) };
    }
}
