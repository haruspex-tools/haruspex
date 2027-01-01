using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What a name means among everything the project defines, and what it may mean where that isn't sure. It asks the same questions as the binder does
/// (<see cref="SchemaNames.Resolve"/>, <see cref="DatabaseModel.Replaced"/>), and where the binder stops at a doubt, it gives each object the name may be.
/// </summary>
/// <param name="model">The project's model.</param>
internal sealed class NameResolver(DatabaseModel model)
{
    /// <summary>The databases every server has, none of which is the project's.</summary>
    private static readonly HashSet<string> SystemDatabases = new(StringComparer.OrdinalIgnoreCase) { "master", "model", "msdb", "tempdb" };

    private readonly Dictionary<(WantedSet Set, string? Schema, string Name, string? Own), NameMeaning> known = [];

    // An object of any kind takes its name in its schema, so every kind is looked among, whatever the statement needs (observed:
    // An_exec_without_a_schema_runs_whatever_object_takes_the_name).
    private readonly List<SchemaObject> objects =
        [.. model.Tables, .. model.Readable, .. model.Procedures, .. model.Sequences, .. model.Triggers, .. model.TriggersThroughVariable.DistinctBy(t => t.Name),
            .. (model.Kept?.Others ?? []).DistinctBy(o => o.Name)];

    /// <summary>What a name of a table, a view, a procedure or any other of <c>sys.objects</c> means.</summary>
    /// <param name="parts">The name.</param>
    /// <param name="search">Where it is looked for without a schema.</param>
    /// <param name="mayBeOfAnotherKind">Whether it may be of a kind the model doesn't hold.</param>
    public NameMeaning Object(NameParts parts, SchemaSearch search, bool mayBeOfAnotherKind = false)
    {
        var meaning = parts.Server is not null || parts.Database is not null
            ? Elsewhere(parts, declares: true)
            : parts.Schema is { } schema && SystemViews.IsSystemSchema(schema, model.Names) ? new NameMeaning(MeaningKind.System) { IsSure = true }
            : Of(WantedSet.Objects, parts.Schema, parts.Name, search);
        return mayBeOfAnotherKind && meaning.Kind == MeaningKind.Missing ? meaning with { Kind = MeaningKind.KindNotHeld } : meaning;
    }

    /// <summary>
    /// A name without its database, where that is the variable a deployment gives this database's own name in. One with no schema keeps it: <c>$(DatabaseName)..hive</c> is
    /// looked for in the caller's schema and not the module's.
    /// </summary>
    /// <param name="parts">The name as written.</param>
    public NameParts Here(NameParts parts) =>
        parts is { Server: null, Database: { } database, Schema: not null } && IsHere(database) ? parts with { Database = null } : parts;

    /// <summary>Whether the name of a database surely is this one's: the variable that a deployment gives the name in.</summary>
    /// <param name="database">The name.</param>
    public bool IsHere(string database) =>
        model.Kept is { NamesItsDatabase: true } && !model.Databases.ContainsKey(database) && SqlcmdVariableReference.IsDatabaseName(database);

    /// <summary>A name's parts, as <see cref="Here"/> gives them; null for one without a last part.</summary>
    /// <param name="name">The name as written.</param>
    public NameParts? Written(SchemaObjectName name)
    {
        return Part(name.BaseIdentifier) is { } one ? Here(new NameParts(Part(name.ServerIdentifier), Part(name.DatabaseIdentifier), Part(name.SchemaIdentifier), one)) : null;

        static string? Part(Identifier? part) => part?.Value is { Length: > 0 } written ? written : null;
    }

    /// <summary>What a type's name means.</summary>
    /// <param name="parts">The name.</param>
    /// <param name="search">Where it is looked for without a schema.</param>
    public NameMeaning Type(NameParts parts, SchemaSearch search) => Of(WantedSet.Types, parts.Schema, parts.Name, search);

    /// <summary>
    /// What a type written <c>json</c>, or <c>vector</c> without a length, may mean of the project's (<see cref="SchemaRules.OwnNamesake"/>), never surely, since SQL Server 2025 has types of
    /// those names: one for each spelling the project has. None for any other type. A type of any schema counts, since a column's or a variable's is looked for in the schema of whoever
    /// runs the statement, in a module too (docs/decisions/0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md).
    /// </summary>
    /// <param name="type">The type as declared.</param>
    public IEnumerable<(NameParts Parts, NameMeaning Meaning)> OwnNamesakes(SqlType? type)
    {
        if (type is null || SchemaRules.OwnNamesake(model, type) is null)
            return [];
        return Held(WantedSet.Types).Select(t => t.Name.Name).Concat(model.NameChangesIn(NameSet.Types).Where(c => c.Appears).Select(c => c.Name).OfType<string>())
            .Where(name => model.IsCalled(name, type.Name)).Distinct(StringComparer.Ordinal)
            .Select(name => new NameParts(null, null, null, name))
            .Select(parts => (parts, Type(parts, SchemaSearch.Caller) with { IsSure = false }));
    }

    /// <summary>What an XML schema collection's name means.</summary>
    /// <param name="parts">The name.</param>
    /// <param name="search">Where it is looked for without a schema.</param>
    public NameMeaning XmlSchemaCollection(NameParts parts, SchemaSearch search) => Of(WantedSet.XmlSchemaCollections, parts.Schema, parts.Name, search);

    /// <summary>What an assembly's name means.</summary>
    /// <param name="name">The name.</param>
    public NameMeaning Assembly(string name) => OnePart(WantedSet.Assemblies, model.Assemblies.Select(a => a.Name), name);

    /// <summary>What the name of a trigger on the database or the server means.</summary>
    /// <param name="name">The name.</param>
    /// <param name="onServer">Whether it is on the server.</param>
    public NameMeaning DdlTrigger(string name, bool onServer) =>
        OnePart(onServer ? WantedSet.ServerTriggers : WantedSet.DatabaseTriggers, model.DdlTriggers.Where(t => t.OnServer == onServer).Select(t => t.Name), name);

    /// <summary>Every object of a schema, and whatever else the schema has.</summary>
    /// <param name="schema">The schema.</param>
    public NameMeaning WholeSchema(string schema) => new(MeaningKind.WholeSchema)
    {
        Objects = [.. objects.Where(o => model.Names.Compare(o.Name.Schema, schema) != NameMatch.Different)],
        Wanted = [new WantedName(WantedSet.Objects, schema, null)],
    };

    private NameMeaning OnePart(WantedSet set, IEnumerable<string> held, string name)
    {
        var may = held.Where(h => model.Names.Compare(h, name) != NameMatch.Different).ToList();
        return may.Count > 0
            ? new NameMeaning(MeaningKind.Defined) { OneParts = [.. may.Distinct(StringComparer.Ordinal).Select(m => new WantedName(set, null, m))], IsSure = may is [var only] && model.Names.Compare(only, name) == NameMatch.Same }
            : new NameMeaning(MeaningKind.Missing) { Wanted = [new WantedName(set, null, name)] };
    }

    /// <summary>
    /// A name with a database or a server. The source doesn't say what its own database is called, so one it doesn't declare may be this one (observed: the server
    /// takes a three-part name of the current database for a name of it), and a linked server may lead back here.
    /// </summary>
    /// <param name="parts">The name.</param>
    /// <param name="declares">Whether the project says what the database is, where it holds one of the name.</param>
    public NameMeaning Elsewhere(NameParts parts, bool declares)
    {
        var meaning = new NameMeaning(MeaningKind.Elsewhere) { Database = parts.Database, Server = parts.Server };
        if ((declares && parts.Server is null && parts.Database is { } declared && model.Databases.ContainsKey(declared))
            || (parts.Database is { } system && SystemDatabases.Contains(system))
            || (parts.Schema is { } schema && SystemViews.IsSystemSchema(schema, model.Names)))
        {
            return meaning with { IsSure = true };
        }

        var here = Of(WantedSet.Objects, parts.Schema, parts.Name, SchemaSearch.Caller);
        return meaning with { Objects = here.Objects, Wanted = here.Objects.Count > 0 && here.IsSure ? [] : here.Wanted, MayBeAny = here.MayBeAny };
    }

    private NameMeaning Of(WantedSet set, string? schema, string name, SchemaSearch search)
    {
        var key = (set, schema, name, schema is null ? search.Own : null);
        if (!known.TryGetValue(key, out var meaning))
            known[key] = meaning = schema is null ? WithoutSchema(set, name, search) : WithSchema(set, schema, name);
        return meaning;
    }

    private NameMeaning WithSchema(WantedSet set, string schema, string name)
    {
        // A SQLCMD variable that nothing sets: the deployment gives the part, which may be any.
        if (IsOpen(schema) || IsOpen(name))
        {
            List<SchemaObject> may = [.. Held(set).Where(o => (IsOpen(schema) || model.Names.Compare(o.Name.Schema, schema) != NameMatch.Different) && (IsOpen(name) || model.Names.Compare(o.Name.Name, name) != NameMatch.Different))];
            return new NameMeaning(may.Count > 0 ? MeaningKind.Defined : MeaningKind.Missing)
            {
                Objects = [.. may],
                Wanted = [new WantedName(set, IsOpen(schema) ? null : schema, IsOpen(name) ? null : name)],
            };
        }

        var matched = Held(set).Select(o => (Object: o, Match: (NameMatch)Math.Min((int)model.Names.Compare(o.Name.Schema, schema), (int)model.Names.Compare(o.Name.Name, name)))).Where(o => o.Match != NameMatch.Different).ToList();
        List<SchemaObject> same = [.. matched.Where(o => o.Match == NameMatch.Same).Select(o => o.Object)];
        var found = same.Count > 0 ? same : [.. matched.Select(o => o.Object)];
        var wanted = new WantedName(set, schema, name);
        if (same.Count == 1 && model.Replaced(Space(set), new ObjectName(schema, name)) is null)
            return new NameMeaning(MeaningKind.Defined) { Objects = [same[0]], IsSure = true };
        return Doubtful(set, found, c => c.MayName(schema, name, model.Names), [wanted]);
    }

    private NameMeaning WithoutSchema(WantedSet set, string name, SchemaSearch search)
    {
        if (IsOpen(name))
            return new NameMeaning(MeaningKind.Missing) { Wanted = [new WantedName(set, null, null)], MayBeAny = true };
        string?[] schemas = search.Own is not { } own ? [null] : NameComparison.Folds(own, "dbo") ? [own] : [own, "dbo"];
        IReadOnlyList<WantedName> wanted = [.. schemas.Select(s => new WantedName(set, s, name))];
        switch (SchemaNames.Resolve(Held(set), name, search, model.NameChangesIn(Space(set)), model.Names))
        {
            case OneObject { Named: var one }:
                return new NameMeaning(MeaningKind.Defined) { Objects = [one], IsSure = true, Searched = [.. Searched(one)] };
            case SeveralObjects { Candidates: var several }:
                return new NameMeaning(MeaningKind.Defined) { Objects = [.. several], Searched = [.. schemas] };
            case UnsureObjects { Candidates: var unsure }:
                return new NameMeaning(MeaningKind.Defined) { Objects = [.. unsure], Searched = [.. schemas], Wanted = [.. wanted] };
            case ChangedName { Found: var found }:
                // Taken away from the module's schema, the name is dbo's.
                var later = Held(set).Where(o => search.Own is not null && NameComparison.Folds(o.Name.Schema, "dbo") && model.Names.Compare(o.Name.Name, name) != NameMatch.Different);
                return Doubtful(set, [.. found.Concat(later).Distinct()], MayBe, wanted) with { Searched = [.. schemas] };
            default:
                return Doubtful(set, [], MayBe, wanted);
        }

        bool MayBe(NameChange change) => search.Own is null ? change.MayName(name, model.Names) : schemas.OfType<string>().Any(s => change.MayName(s, name, model.Names));

        // Found in the first schema, it isn't looked for in the next.
        string?[] Searched(SchemaObject one) => search.Own is { } first && model.Names.Compare(one.Name.Schema, first) == NameMatch.Same ? [first] : schemas;
    }

    /// <summary>
    /// A name that may not mean what it finds: each object it finds, each that a statement may move, rename or give by a synonym to it, however many statements
    /// that takes, and the names that would satisfy it.
    /// </summary>
    private NameMeaning Doubtful(WantedSet set, List<SchemaObject> found, Func<NameChange, bool> mayBe, IReadOnlyList<WantedName> wanted)
    {
        List<SchemaObject> may = [.. found];
        var mayBeAny = false;
        var followed = new HashSet<ObjectName>();
        var left = new Queue<Func<NameChange, bool>>([mayBe]);
        List<NameChange> changes = [.. model.NameChangesIn(Space(set)).Where(c => c.Appears)];
        while (left.TryDequeue(out var isIt))
        {
            foreach (var change in changes.Where(isIt))
            {
                if (change.From is not { } old)
                {
                    // What is moved or renamed isn't written as a literal.
                    mayBeAny |= change.Move is not null;
                    continue;
                }

                if (!followed.Add(change.FromAnySchema ? old with { Schema = "" } : old))
                    continue;
                may.AddRange(Held(set).Where(o => model.Names.Compare(o.Name.Name, old.Name) != NameMatch.Different && (change.FromAnySchema || model.Names.Compare(o.Name.Schema, old.Schema) != NameMatch.Different)));
                left.Enqueue(change.FromAnySchema ? c => c.MayName(old.Name, model.Names) : c => c.MayName(old.Schema, old.Name, model.Names));
            }
        }

        may = [.. may.Distinct()];
        return new NameMeaning(may.Count > 0 ? MeaningKind.Defined : MeaningKind.Missing) { Objects = [.. may], Wanted = [.. wanted], MayBeAny = mayBeAny };
    }

    /// <summary>Whether a part of a name holds a SQLCMD variable, as written or as a deployment script's is read.</summary>
    /// <param name="part">The part.</param>
    public static bool IsOpen(string part) => part.Contains("$(", StringComparison.Ordinal) || part.Contains(SqlcmdVariableReference.Unset, StringComparison.Ordinal);

    private static NameSet Space(WantedSet set) => set switch
    {
        WantedSet.Types => NameSet.Types,
        WantedSet.XmlSchemaCollections => NameSet.XmlSchemaCollections,
        _ => NameSet.Objects,
    };

    private IEnumerable<SchemaObject> Held(WantedSet set) => set switch
    {
        WantedSet.Types => model.UserTypes,
        WantedSet.XmlSchemaCollections => model.XmlSchemaCollections,
        _ => objects,
    };
}
