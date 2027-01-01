using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What the statements of a source may do to an object they don't name as its definition does, because one of the two names holds a SQLCMD variable
/// that nothing sets: <c>ALTER VIEW [$(Schema)].stock</c> may change <c>dbo.stock</c>, and <c>ALTER VIEW dbo.stock</c> a view defined as
/// <c>[$(Schema)].stock</c> (<see cref="WrittenName"/>). Two names written alike are one object, which the passes that settle each definition know already, but for
/// what a string that a script runs does to it, and an object of another kind that takes its name.
/// </summary>
/// <remarks>
/// <para>
/// <b>What counts</b> (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>). An <c>ALTER</c>, a <c>CREATE OR ALTER</c> and a <c>DROP</c>. A
/// <c>CREATE</c> alone doesn't: where the object is there it is refused (2714). Nor does a <c>DROP</c> that its script runs before the object's own
/// <c>CREATE</c>, whatever it drops. A trigger counts on each table or view it may be on, and a <c>DROP TRIGGER</c> never, which would only take a doubt away.
/// </para>
/// <para>
/// A procedure, a function and a view get a <see cref="Redefinition"/>. A synonym, a sequence, a type and an XML schema collection have none, so each statement becomes a
/// <see cref="NameChange"/> of the object's own name, as one in a body is. Tables are settled with the rest of what changes them (<see cref="SchemaDeclarations.VariableTableChanges"/>).
/// </para>
/// </remarks>
internal sealed class VariableNames
{
    private readonly List<(Redefinition Change, bool IsString)> modules = [];
    private readonly List<NameChange> changes = [];

    // By a name that is equal in any case: each spelling once, the first statement that writes it. A project may make a stub in a string for each of thousands of objects.
    private readonly Dictionary<ObjectName, List<Redefinition>> madeInStrings = [];
    private readonly Dictionary<ObjectName, List<ObjectName>> defined = [];

    /// <summary>Records a script's own statement that changes a procedure, function or view.</summary>
    /// <param name="change">The statement, by the name it writes.</param>
    /// <param name="isString">
    /// Whether a string that the script runs holds it. Such a statement defines nothing, so it counts for the module it names too, unless the script
    /// runs it before that module's definition, as it does one that makes a stub, or it is a <c>CREATE</c>, which is one or is refused. One that makes
    /// an object of the name in another case counts wherever it is (<see cref="InAnotherCase"/>).
    /// </param>
    public void Add(Redefinition change, bool isString = false)
    {
        if (isString && (IsCreate(change.Statement) || IsCreateOrAlter(change.Statement)))
            AddSpelling(madeInStrings, change.Name, change, c => c.Name);
        if (!isString || !IsCreate(change.Statement))
            modules.Add((change, isString));
    }

    /// <summary>Records the name that a script's own <c>CREATE</c>, <c>ALTER</c> or <c>CREATE OR ALTER</c> of a procedure, function or view writes.</summary>
    /// <param name="name">The name, as it is written.</param>
    public void Define(ObjectName name) => AddSpelling(defined, name, name, n => n);

    /// <summary>
    /// For an object, the first string's statement that makes a procedure, function or view of its name in another case, unless the collation is known to ignore case; null when
    /// none does. Where case counts it is a second object, though every lookup here finds the first by its name
    /// (observed: A_string_run_where_no_object_of_a_name_is_found_makes_a_second_one_in_another_case_where_case_counts).
    /// </summary>
    /// <remarks>
    /// An object that the source only alters is no exception. The server refuses the <c>ALTER</c> where no object of its name stands, but one may have stood before the script,
    /// which then shows nothing of it (observed:
    /// An_altered_object_that_already_stands_is_a_second_one_beside_one_in_another_case_that_a_string_makes_where_case_counts).
    /// Every definition's name is compared, since the model has the last one's alone: after a <c>CREATE</c> of one, an <c>ALTER</c> may be of the string's.
    /// </remarks>
    /// <param name="name">The object's name, as the definition that stands writes it.</param>
    /// <param name="names">How the database compares names.</param>
    public Redefinition? InAnotherCase(ObjectName name, NameComparison names)
    {
        foreach (var change in madeInStrings.GetValueOrDefault(name) ?? [])
        {
            foreach (var other in (defined.GetValueOrDefault(name) ?? []).Prepend(name))
            {
                if (!IsSame(change.Name.Schema, other.Schema) || !IsSame(change.Name.Name, other.Name))
                    return change with { InAnotherCaseThan = other };
            }
        }

        return null;

        bool IsSame(string written, string own) => names.Compare(written, own) == NameMatch.Same;
    }

    /// <summary>Records what a script's own statement may do to names.</summary>
    /// <param name="each">What it does to each.</param>
    public void AddRange(IEnumerable<NameChange> each) => changes.AddRange(each);

    /// <summary>
    /// For a procedure, a function or a view, the first statement that may change it though its name is written otherwise, or null when none may.
    /// </summary>
    /// <param name="deployed">The statements about modules of deployment scripts, query files and bodies.</param>
    /// <param name="names">How the database compares names.</param>
    public Func<Module, Redefinition?> Changes(IEnumerable<Redefinition> deployed, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(deployed);

        // Each is asked of every module, so a source without a variable in a name or a string that changes one, which is nearly every one, has none to ask of.
        List<(Redefinition Change, bool IsOwn, bool IsString)> all = [.. modules.Select(c => (c.Change, true, c.IsString)), .. deployed.Select(c => (c, false, false))];
        var asked = all.Where(c => c.IsString || WrittenName.HoldsVariable(c.Change.Name)).ToList();
        return module => (WrittenName.HoldsVariable(module.Name) ? all : asked)
            .Where(c => IsOf(c.Change.Statement, module) && MayChange(c.Change, c.IsOwn, c.IsString, module))
            .Select(c => c.Change with { Name = module.Name, IsThroughVariable = !c.Change.Name.Equals(module.Name) })
            .FirstOrDefault();

        bool MayChange(Redefinition change, bool isOwn, bool isString, Module module) => isString
            ? MayMean(change.Name, module.Name, names) && !IsBefore(change.At, module.Span)
            : MayBeAnother(change.Name, module.Name, names) && !(isOwn && IsDrop(change.Statement) && IsBefore(change.At, module.Span));
    }

    /// <summary>
    /// Each of <paramref name="found"/>, and what each statement may do to an object that no other rule doubts for it: one whose name it writes otherwise, or one that a script's own
    /// statements replace with an object of another kind.
    /// </summary>
    /// <remarks>
    /// Tables, views, synonyms, procedures, functions and sequences share one set of names, so a <c>DROP VIEW</c> and a <c>CREATE SYNONYM</c> of its name leave the name another object
    /// (observed: A_name_that_a_script_gives_to_an_object_of_another_kind_reads_that_object). A script's own statements count for an object only together, one that takes its name away
    /// and one that makes it again, and only where the script doesn't run them before the object's definition. A name written without a schema needs one alone
    /// (<see cref="WithoutSchema"/>).
    /// </remarks>
    /// <param name="found">The statements of bodies, query files and deployment scripts, each as it is written.</param>
    /// <param name="objects">The objects, each with the set its name is in, those in doubt already too: a write through the name follows what it may be.</param>
    /// <param name="named">Every other name that the model has an object of: those of modules that are only altered.</param>
    /// <param name="schemas">The schemas of the modules, each of which such a name is looked for in before <c>dbo</c>.</param>
    /// <param name="unread">The scripts and strings that can't be read.</param>
    /// <param name="comparison">How the database compares names.</param>
    public IEnumerable<NameChange> Of(IReadOnlyList<NameChange> found, IReadOnlyList<(NameSet Space, SchemaObject Object)> objects, IEnumerable<ObjectName> named, IReadOnlyCollection<string> schemas, IReadOnlyList<UnreadDeployment> unread, NameComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(named);
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(unread);

        // A deployment script's are read with a name of its own for each variable. Found by the variable, each may be of any object here.
        found = [.. found.Select(AsReferences)];
        foreach (var change in found)
            yield return change;

        var foundThrough = found.Where(HoldsVariable).ToList();
        var ownThrough = changes.Where(HoldsVariable).ToList();
        var foundPlain = Plain(found, comparison);
        var ownPlain = Plain(changes, comparison);
        foreach (var (space, target) in objects)
        {
            // An object whose own name holds a variable may be the one that any statement names; another, only what its name or a variable is written in.
            var holds = WrittenName.HoldsVariable(target.Name);
            var its = (holds ? found : foundThrough.Concat(foundPlain(target.Name.Name))).Where(c => MayBe(c, space, target) && !IsSetAside(c, target)).ToList();
            List<NameChange> own = [.. (holds ? changes : ownThrough.Concat(ownPlain(target.Name.Name))).Where(c => MayBe(c, space, target) && !IsBefore(c.At, target.Span))];
            if (unread.Select(u => u.NameChangesOf(space, target, comparison)).FirstOrDefault(c => c.Count > 0) is { } unknown)
            {
                foreach (var change in unknown)
                    yield return change;
            }

            // One that can't be read and may take away a table or a module leaves its name to what another statement makes of it
            // (observed: A_string_that_can_t_be_read_may_take_away_a_name_that_another_gives_to_a_view).
            else if (its.Concat(own).Any(c => c.Appears) && unread.FirstOrDefault(u => u.MayName(target.Name, comparison)) is { } taking)
            {
                var taken = taking.TakenAway(space, target.Name);
                its.Add(taken);
                yield return taken;
            }

            foreach (var change in its.Where(c => !c.MayName(target.Name.Schema, target.Name.Name, comparison)))
                yield return On(change, target.Name);
            if (own.Count == 0 || !its.Concat(own).Any(c => c.Appears) || its.Concat(own).All(c => c.Appears))
                continue;
            foreach (var change in own)
                yield return On(change, target.Name);
        }

        var names = objects.Select(o => (o.Space, o.Object.Name)).Concat(named.Select(n => (Space: NameSet.Objects, Name: n))).ToHashSet();
        foreach (var change in WithoutSchema([.. found, .. changes], objects, names, schemas, unread, comparison))
            yield return change;

        bool MayBe(NameChange change, NameSet space, SchemaObject target) => change.At != target.Span.Start && MayBeOf(change, space, target.Name, comparison) && !IsOfAnotherKind(change, target);

        // Through a variable, a deployment script's DROP SYNONYM may name every synonym, and no table.
        static bool IsOfAnotherKind(NameChange change, SchemaObject target) =>
            change is { Timing: RedefinitionTiming.Deployment } && HoldsVariable(change)
            && ((change.Statement == "DROP SYNONYM" && target is not Synonym) || (change.Statement == "DROP SEQUENCE" && target is not Sequence));

        // A script's own rename or transfer through a variable, before the object's definition, leaves the name to it.
        bool IsSetAside(NameChange change, SchemaObject target) =>
            change is { Move: not null, Timing: RedefinitionTiming.AnotherScript } && IsBefore(change.At, target.Span) && !change.MayName(target.Name.Schema, target.Name.Name, comparison);
    }

    /// <summary>
    /// What changes which object a name written without a schema means. A module's own schema is searched before <c>dbo</c>, so an object made there is what the name then means, in
    /// place of <c>dbo</c>'s, and one taken away there leaves the name to <c>dbo</c>'s. Either needs no other statement
    /// (observed: A_name_without_a_schema_reads_what_a_script_leaves_in_the_modules_own_schema).
    /// </summary>
    /// <param name="all">Every statement that makes a name or takes one away.</param>
    /// <param name="objects">The objects, each with the set its name is in.</param>
    /// <param name="names">The names of every object, those in doubt too.</param>
    /// <param name="schemas">The schemas of the modules.</param>
    /// <param name="unread">The scripts and strings that can't be read.</param>
    /// <param name="comparison">How the database compares names.</param>
    private static IEnumerable<NameChange> WithoutSchema(
        IReadOnlyList<NameChange> all, IReadOnlyList<(NameSet Space, SchemaObject Object)> objects, HashSet<(NameSet Space, ObjectName Name)> names, IReadOnlyCollection<string> schemas, IReadOnlyList<UnreadDeployment> unread, NameComparison comparison)
    {
        var plain = Plain(all, comparison);
        var through = all.Where(HoldsVariable).ToList();

        // Made where the source defines no object of the name.
        foreach (var made in all.Where(c => c is { Appears: true, Schema: { } schema, Name: { } name } && !HoldsVariable(c) && !names.Contains((c.Space, new ObjectName(schema, name)))))
            yield return made;

        var madeThrough = through.Where(c => c is { Appears: true, Name: not null }).ToList();
        foreach (var (space, name) in madeThrough.Count == 0 ? [] : names.Where(n => NameComparison.Folds(n.Name.Schema, "dbo")))
        {
            foreach (var schema in schemas.Where(s => !names.Contains((space, name with { Schema = s }))))
            {
                foreach (var change in madeThrough.Where(c => MayBeOf(c, space, name with { Schema = schema }, comparison)))
                    yield return On(change, name with { Schema = schema });
            }
        }

        // Taken away from a module's schema, where dbo has one of the name, or a statement may make one there.
        foreach (var (space, target) in objects.Where(o => !NameComparison.Folds(o.Object.Name.Schema, "dbo")))
        {
            var its = (SqlcmdVariableReference.IsIn(target.Name.Name) ? all : plain(target.Name.Name).Concat(through)).Where(c => MayBeOf(c, space, target.Name, comparison)).ToList();
            var dbo = target.Name with { Schema = "dbo" };
            if ((its.FirstOrDefault(c => !c.Appears && !IsBefore(c.At, target.Span)) ?? unread.FirstOrDefault(u => u.MayName(target.Name, comparison))?.TakenAway(space, target.Name)) is not { } taken
                || !(names.Contains((space, dbo)) || plain(dbo.Name).Concat(through).Any(c => c.Appears && MayBeOf(c, space, dbo, comparison))))
            {
                continue;
            }

            yield return On(taken, target.Name);
        }
    }

    /// <summary>
    /// A change with each variable that nothing sets written as a reference to it (<see cref="SqlcmdVariableReference.AsReference"/>). A rename or a transfer stays as it is: a deployment script
    /// with one through a variable isn't read, and every object is in doubt for that (<see cref="DeploymentScripts"/>).
    /// </summary>
    private static NameChange AsReferences(NameChange change)
    {
        return change.Move is null && (Holds(change.Schema) || Holds(change.Name) || Holds(change.From?.Schema) || Holds(change.From?.Name))
            ? change with
            {
                Schema = change.Schema is { } schema ? SqlcmdVariableReference.AsReference(schema) : null,
                Name = change.Name is { } name ? SqlcmdVariableReference.AsReference(name) : null,
                From = change.From is { } old ? old with { Schema = SqlcmdVariableReference.AsReference(old.Schema), Name = SqlcmdVariableReference.AsReference(old.Name) } : null,
            }
            : change;

        static bool Holds(string? name) => name is not null && SqlcmdVariableReference.HoldsUnset(name);
    }

    /// <summary>A change as one of the object <paramref name="name"/>, which it may be of.</summary>
    private static NameChange On(NameChange change, ObjectName name) =>
        change with { Schema = name.Schema, Name = name.Name, IsThroughVariable = HoldsVariable(change) || WrittenName.HoldsVariable(name) };

    /// <summary>Those of <paramref name="all"/> without a variable, by a name that theirs may be.</summary>
    private static Func<string, IEnumerable<NameChange>> Plain(IEnumerable<NameChange> all, NameComparison names)
    {
        var byName = new NameMap<NameChange>(names);
        foreach (var change in all.Where(c => !HoldsVariable(c)))
            byName.Add(change.Name ?? "", change);
        return name => byName.MayBe(name).Select(e => e.Value);
    }

    /// <summary>Whether a change may be of an object: one whose name isn't written as a literal may be of any.</summary>
    private static bool MayBeOf(NameChange change, NameSet space, ObjectName name, NameComparison names) =>
        change.Space == space && (change.Name is null || WrittenName.MayBe(change.Name, name.Name, names)) && (change.Schema is null || WrittenName.MayBe(change.Schema, name.Schema, names));

    /// <summary>Each trigger once for every table or view, other than the one it writes, that it may be on.</summary>
    /// <param name="triggers">The triggers, each on what it writes.</param>
    /// <param name="parents">The tables and views.</param>
    /// <param name="names">How the database compares names.</param>
    public static IEnumerable<Trigger> On(IEnumerable<Trigger> triggers, IReadOnlyCollection<ObjectName> parents, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        var through = parents.Where(WrittenName.HoldsVariable).ToList();
        return triggers.SelectMany(t => Others(t.Parent, parents, through, names).Select(p => t with { Parent = p }));
    }

    /// <summary>The foreign keys that change rows, with each also from and to every table that its own may be.</summary>
    /// <param name="keys">The keys, each as it is written.</param>
    /// <param name="tables">The tables.</param>
    /// <param name="names">How the database compares names.</param>
    public static IEnumerable<CascadingKey> Between(IEnumerable<CascadingKey> keys, IReadOnlyCollection<ObjectName> tables, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var through = tables.Where(WrittenName.HoldsVariable).ToList();
        return keys.SelectMany(k => Each(k.Referencing).SelectMany(from => Each(k.Referenced).Select(to => k with { Referencing = from, Referenced = to })));

        // A name written without a schema by a caller is each table's of that name, and none of its own.
        IEnumerable<ObjectName> Each(ObjectName name) => name.Schema == WrittenName.AnySchema ? Others(name, tables, through, names) : Others(name, tables, through, names).Prepend(name);
    }

    /// <summary>Those of <paramref name="all"/> that <paramref name="written"/> may mean though they are written otherwise.</summary>
    /// <param name="written">The name.</param>
    /// <param name="all">The names it may be.</param>
    /// <param name="through">Those that hold a variable, which alone may be a name that holds none.</param>
    /// <param name="names">How the database compares names.</param>
    private static IEnumerable<ObjectName> Others(ObjectName written, IEnumerable<ObjectName> all, IEnumerable<ObjectName> through, NameComparison names) =>
        (WrittenName.HoldsVariable(written) ? all : through).Where(n => MayBeAnother(written, n, names));

    /// <summary>Whether two names written otherwise may be one object's, through a variable in either.</summary>
    private static bool MayBeAnother(ObjectName written, ObjectName name, NameComparison names) => !written.Equals(name) && MayMean(written, name, names);

    private static bool MayMean(ObjectName written, ObjectName name, NameComparison names) =>
        WrittenName.MayBe(written.Name, name.Name, names) && WrittenName.MayBe(written.Schema, name.Schema, names);

    /// <summary>Whether a change's name holds a variable, or isn't written as a literal, so that it is asked of every object.</summary>
    private static bool HoldsVariable(NameChange change) =>
        change.Name is not { } name || SqlcmdVariableReference.IsIn(name) || (change.Schema is { } schema && SqlcmdVariableReference.IsIn(schema));

    /// <summary>Whether a script's own statement runs before the definition that stands, in the same script.</summary>
    private static bool IsBefore(SourceLocation at, SourceSpan definition) =>
        at.File == definition.File && (at.Line, at.Column).CompareTo((definition.Start.Line, definition.Start.Column)) < 0;

    /// <summary>Adds what writes <paramref name="name"/>, unless another there writes it in the same case.</summary>
    private static void AddSpelling<T>(Dictionary<ObjectName, List<T>> into, ObjectName name, T item, Func<T, ObjectName> nameOf)
    {
        if (!into.TryGetValue(name, out var spellings))
            into[name] = spellings = [];
        if (!spellings.Select(nameOf).Any(n => n.Schema == name.Schema && n.Name == name.Name))
            spellings.Add(item);
    }

    private static bool IsCreate(RedefiningStatement statement) =>
        statement is RedefiningStatement.CreateProcedure or RedefiningStatement.CreateFunction or RedefiningStatement.CreateView;

    private static bool IsCreateOrAlter(RedefiningStatement statement) =>
        statement is RedefiningStatement.CreateOrAlterProcedure or RedefiningStatement.CreateOrAlterFunction or RedefiningStatement.CreateOrAlterView;

    private static bool IsDrop(RedefiningStatement statement) =>
        statement is RedefiningStatement.DropProcedure or RedefiningStatement.DropFunction or RedefiningStatement.DropView;

    private static bool IsOf(RedefiningStatement statement, Module module) => module switch
    {
        Procedure => statement is RedefiningStatement.AlterProcedure or RedefiningStatement.CreateOrAlterProcedure or RedefiningStatement.CreateProcedure or RedefiningStatement.DropProcedure,
        Function => statement is RedefiningStatement.AlterFunction or RedefiningStatement.CreateOrAlterFunction or RedefiningStatement.CreateFunction or RedefiningStatement.DropFunction,
        View => statement is RedefiningStatement.AlterView or RedefiningStatement.CreateOrAlterView or RedefiningStatement.CreateView or RedefiningStatement.DropView,
        _ => false,
    };
}
