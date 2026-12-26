using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What the statements of a source may do to an object they don't name as its definition does, because one of the two names holds a SQLCMD variable
/// that nothing sets: <c>ALTER VIEW [$(Schema)].stock</c> may change <c>dbo.stock</c>, and <c>ALTER VIEW dbo.stock</c> a view defined as
/// <c>[$(Schema)].stock</c> (<see cref="WrittenName"/>). Two names written alike are one object, which the passes that settle each definition know already.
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
    private readonly List<Redefinition> modules = [];
    private readonly List<NameChange> changes = [];

    /// <summary>Records a script's own statement that changes a procedure, function or view.</summary>
    /// <param name="change">The statement, by the name it writes.</param>
    public void Add(Redefinition change) => modules.Add(change);

    /// <summary>Records what a script's own statement may do to names.</summary>
    /// <param name="each">What it does to each.</param>
    public void AddRange(IEnumerable<NameChange> each) => changes.AddRange(each);

    /// <summary>
    /// For a procedure, a function or a view, the first statement that may change it though its name is written otherwise, or null when none may.
    /// </summary>
    /// <param name="deployed">The statements about modules of deployment scripts, query files and bodies.</param>
    public Func<Module, Redefinition?> Changes(IEnumerable<Redefinition> deployed)
    {
        // Each is asked of every module, so a source without a variable in a name, which is nearly every one, has none to ask of.
        List<(Redefinition Change, bool IsOwn)> all = [.. modules.Select(c => (c, true)), .. (deployed ?? throw new ArgumentNullException(nameof(deployed))).Select(c => (c, false))];
        var through = all.Where(c => WrittenName.HoldsVariable(c.Change.Name)).ToList();
        return module => (WrittenName.HoldsVariable(module.Name) ? all : through)
            .Where(c => IsOf(c.Change.Statement, module) && MayBeAnother(c.Change.Name, module.Name) && !(c.IsOwn && IsDroppedBefore(IsDrop(c.Change.Statement), c.Change.At, module.Span)))
            .Select(c => c.Change with { Name = module.Name, IsThroughVariable = true })
            .FirstOrDefault();
    }

    /// <summary>
    /// Each of <paramref name="found"/>, and what each statement may do to an object whose name it doesn't write: a synonym, a sequence, a type or an XML
    /// schema collection.
    /// </summary>
    /// <param name="found">The statements of bodies, query files and deployment scripts, each as it is written.</param>
    /// <param name="objects">Those objects, each with the set its name is in.</param>
    /// <param name="named">Every other object that a name written without a schema may mean.</param>
    /// <param name="schemas">The schemas of the modules, each of which such a name is looked for in before <c>dbo</c>.</param>
    public IEnumerable<NameChange> Of(IReadOnlyList<NameChange> found, IReadOnlyList<(NameSet Space, SchemaObject Object)> objects, IEnumerable<ObjectName> named, IReadOnlyCollection<string> schemas)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(named);
        ArgumentNullException.ThrowIfNull(schemas);
        var through = found.Concat(changes).Where(HoldsVariable).ToList();
        foreach (var change in found)
            yield return change;

        foreach (var (space, target) in objects)
        {
            // Of an object whose own name holds none, only a statement that does may be; every one of its name then counts beside it, a script's own DROP included.
            var holds = WrittenName.HoldsVariable(target.Name);
            if (!holds && !through.Exists(c => MayBe(c, space, target)))
                continue;

            // What a body, a query file or a deployment script does may run at any time; a script's own statements run in its order.
            List<NameChange> others = [.. found.Where(c => MayBe(c, space, target) && !IsWritten(c, target.Name))];
            List<NameChange> own = [.. changes.Where(c => MayBe(c, space, target) && !IsDroppedBefore(!c.Appears, c.At, target.Span))];
            if (others.Count == 0 && own.TrueForAll(c => IsWritten(c, target.Name)))
                continue;
            foreach (var change in others.Concat(own))
                yield return change with { Schema = target.Name.Schema, Name = target.Name.Name };
        }

        // One made in a module's own schema is what a name without a schema means there, in place of dbo's.
        var made = through.Where(c => c.Appears).ToList();
        if (made.Count == 0)
            yield break;
        var names = objects.Select(o => (o.Space, o.Object.Name)).Concat(named.Select(n => (Space: NameSet.Objects, Name: n))).ToHashSet();
        foreach (var (space, name) in names.Where(n => NameComparison.Folds(n.Name.Schema, "dbo")))
        {
            foreach (var schema in schemas.Where(s => !names.Contains((space, name with { Schema = s }))))
            {
                foreach (var change in made.Where(c => c.Space == space && WrittenName.MayBe(c.Name, name.Name) && (c.Schema is null || WrittenName.MayBe(c.Schema, schema))))
                    yield return change with { Schema = schema, Name = name.Name };
            }
        }

        static bool MayBe(NameChange change, NameSet space, SchemaObject target) =>
            change.Space == space && change.At != target.Span.Start
            && WrittenName.MayBe(change.Name, target.Name.Name) && (change.Schema is null || WrittenName.MayBe(change.Schema, target.Name.Schema));
    }

    /// <summary>Each trigger once for every table or view, other than the one it writes, that it may be on.</summary>
    /// <param name="triggers">The triggers, each on what it writes.</param>
    /// <param name="parents">The tables and views.</param>
    public static IEnumerable<Trigger> On(IEnumerable<Trigger> triggers, IReadOnlyCollection<ObjectName> parents)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        var through = parents.Where(WrittenName.HoldsVariable).ToList();
        return triggers.SelectMany(t => Others(t.Parent, parents, through).Select(p => t with { Parent = p }));
    }

    /// <summary>The foreign keys that change rows, with each also from and to every table that its own may be.</summary>
    /// <param name="keys">The keys, each as it is written.</param>
    /// <param name="tables">The tables.</param>
    public static IEnumerable<CascadingKey> Between(IEnumerable<CascadingKey> keys, IReadOnlyCollection<ObjectName> tables)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var through = tables.Where(WrittenName.HoldsVariable).ToList();
        return keys.SelectMany(k => Others(k.Referencing, tables, through).Prepend(k.Referencing)
            .SelectMany(from => Others(k.Referenced, tables, through).Prepend(k.Referenced).Select(to => k with { Referencing = from, Referenced = to })));
    }

    /// <summary>Those of <paramref name="all"/> that <paramref name="written"/> may mean though they are written otherwise.</summary>
    /// <param name="written">The name.</param>
    /// <param name="all">The names it may be.</param>
    /// <param name="through">Those that hold a variable, which alone may be a name that holds none.</param>
    private static IEnumerable<ObjectName> Others(ObjectName written, IEnumerable<ObjectName> all, IEnumerable<ObjectName> through) =>
        (WrittenName.HoldsVariable(written) ? all : through).Where(n => MayBeAnother(written, n));

    /// <summary>Whether two names written otherwise may be one object's, through a variable in either.</summary>
    private static bool MayBeAnother(ObjectName written, ObjectName name) => !written.Equals(name) && WrittenName.MayBe(written, true, name);

    private static bool HoldsVariable(NameChange change) =>
        SqlcmdVariableReference.IsIn(change.Name) || (change.Schema is { } schema && SqlcmdVariableReference.IsIn(schema));

    private static bool IsWritten(NameChange change, ObjectName name) =>
        NameComparison.Folds(change.Name, name.Name) && (change.Schema is null || NameComparison.Folds(change.Schema, name.Schema));

    /// <summary>Whether a script's own <c>DROP</c> runs before the definition that stands, in the same script.</summary>
    private static bool IsDroppedBefore(bool isDrop, SourceLocation at, SourceSpan definition) =>
        isDrop && at.File == definition.File && (at.Line, at.Column).CompareTo((definition.Start.Line, definition.Start.Column)) < 0;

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
