using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// Builds <see cref="ObjectGraph"/>. It reads every body first, since what one means may be in another: the temporary tables and cursors a body shares with those it calls,
/// and the objects that only a statement in a body makes.
/// </summary>
/// <param name="model">The project's model.</param>
internal sealed class GraphBuilder(DatabaseModel model)
{
    private readonly ModelNames names = new(model);
    private readonly NodeList nodes = new();
    private readonly EdgeList edges = new();
    private readonly List<ReadBody> bodies = [];

    // What bodies make and share by name, and which bodies do.
    private readonly List<(MeaningKind Kind, string Name, string By)> shared = [];

    // What only a statement in a body makes. Its schema is null where the statement gives none, since the caller's isn't known.
    private readonly List<(WantedSet Set, string? Schema, string Name, string Id)> made = [];

    /// <summary>The graph.</summary>
    public DependencyGraph Build()
    {
        Objects();
        foreach (var trigger in model.Triggers.Concat(model.TriggersThroughVariable))
            Parent(trigger);
        foreach (var body in bodies)
        {
            foreach (var name in body.Names.Names)
                Named(body, name);
        }

        foreach (var body in bodies)
        {
            foreach (var name in body.Names.Names)
                Use(body, name);
            foreach (var use in body.Names.Unfollowed)
                edges.Unresolved(body.Id, use.At, use.Statement, Reason(use.Reason), use.Reason == UnfollowedReason.ReadsElsewhere ? GraphScope.Outside : GraphScope.Any, []);
        }

        return new DependencyGraph(ObjectGraph.Engine, [.. nodes.All], edges.Edges(nodes), edges.Entries, [.. Unread()])
        {
            NameCollation = model.CatalogCollation ?? model.DefaultCollation,
        };
    }

    // ---- The objects, and the bodies of those that have one ----

    private void Objects()
    {
        foreach (var table in model.Tables)
        {
            Define(table, "table");
            if (model.FindTableRedefinition(table.Name) is not null)
                Entry(NodeIds.Of(table), table.Span, UnresolvedReasons.DefinedTwice);
        }

        foreach (var view in model.Views)
        {
            Define(view, "view");
            if (view.Query is { } query)
                Read(view, query, view.Redefinition);
            else
                NotHeld(view, view.IsEncrypted ? UnresolvedReasons.Encrypted : UnresolvedReasons.NoBody, view.Redefinition);
        }

        foreach (var function in model.Functions)
        {
            Define(function, "function");
            switch (function)
            {
                case InlineFunction inline:
                    Read(function, inline.Query, function.Redefinition);
                    break;
                case TableFunction { Body: var body }:
                    Body(function, body, function.Redefinition);
                    break;
                case ScalarFunction { Body: var body }:
                    Body(function, body, function.Redefinition);
                    break;
            }
        }

        foreach (var procedure in model.Procedures)
        {
            Define(procedure, "procedure");
            Body(procedure, procedure.Body, procedure.Redefinition);
            if (procedure.Numbered)
                Entry(NodeIds.Of(procedure), procedure.Span, UnresolvedReasons.ProcedureNumber);
        }

        // One whose name or table a variable gives is there once for each table it may be on.
        List<Trigger> triggers = [.. model.Triggers, .. model.TriggersThroughVariable.DistinctBy(t => (t.Name, t.Span))];
        var isOnce = triggers.GroupBy(NodeIds.Of, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count() == 1, StringComparer.Ordinal);
        foreach (var trigger in triggers)
        {
            Define(trigger, "trigger");
            Body(NodeIds.Of(trigger), trigger.Span, trigger.Body, SchemaSearch.Within(trigger), isOnce[NodeIds.Of(trigger)], inDmlTrigger: true);
        }

        foreach (var synonym in model.Synonyms)
            Define(synonym, "synonym");
        foreach (var sequence in model.Sequences)
            Define(sequence, "sequence");
        foreach (var type in model.UserTypes)
        {
            Define(type, "type");
            if (type is ClrType clr)
                Clr(NodeIds.Of(type), type.Span, clr.Assembly, stands: true);
        }

        foreach (var collection in model.XmlSchemaCollections)
            Define(collection, "xml-schema-collection");
        foreach (var assembly in model.Assemblies)
            nodes.Define(NodeIds.Of(WantedSet.Assemblies, assembly.Name), assembly.Name, "assembly", assembly.Span);
        foreach (var same in model.DdlTriggers.GroupBy(t => NodeIds.Of(t.OnServer ? WantedSet.ServerTriggers : WantedSet.DatabaseTriggers, t.Name), StringComparer.Ordinal))
        {
            foreach (var trigger in same)
            {
                nodes.Define(same.Key, trigger.Name, "ddl-trigger", trigger.Span);

                // It is in no schema, so what it names without one is looked for as a caller's is: in every schema.
                Body(same.Key, trigger.Span, trigger.Body, SchemaSearch.Caller, same.Count() == 1, inDmlTrigger: false);
            }
        }
    }

    private void Define(SchemaObject named, string kind) => nodes.Define(NodeIds.Of(named), named.Name.ToString(), kind, named.Span);

    private void Body(SchemaObject module, ModuleBody body, Redefinition? redefinition)
    {
        Changed(module, redefinition);
        Body(NodeIds.Of(module), module.Span, body, SchemaSearch.Within(module), redefinition is null, inDmlTrigger: false);
    }

    private void Body(string id, SourceSpan span, ModuleBody body, SchemaSearch search, bool stands, bool inDmlTrigger)
    {
        switch (body)
        {
            case SqlBody { Statements: var statements }:
                bodies.Add(new ReadBody(id, stands, names.In(statements, new NamePlace(span, search, inDmlTrigger))));
                break;
            case EncryptedBody:
                Entry(id, span, UnresolvedReasons.Encrypted);
                break;
            case ClrBody { Assembly: var assembly }:
                Clr(id, span, assembly, stands);
                break;
            default:
                Entry(id, span, UnresolvedReasons.NoBody);
                break;
        }
    }

    /// <summary>That a module's or a type's code is in an assembly, which the source may not name.</summary>
    private void Clr(string id, SourceSpan span, string? assembly, bool stands)
    {
        Entry(id, span, UnresolvedReasons.ClrBody);
        if (assembly is null)
            return;
        var written = new NameParts(null, null, null, assembly);
        bodies.Add(new ReadBody(id, stands, new WrittenNames([new WrittenName(written, NameUse.References, WriteOperations.None, names.Assembly(assembly), span.Start, span.Start)], [])));
    }

    private void Read(SchemaObject module, SelectStatement query, Redefinition? redefinition)
    {
        Changed(module, redefinition);
        bodies.Add(new ReadBody(NodeIds.Of(module), redefinition is null, names.In(query, new NamePlace(module.Span, SchemaSearch.Within(module)))));
    }

    private void NotHeld(SchemaObject module, string reason, Redefinition? redefinition)
    {
        Changed(module, redefinition);
        Entry(NodeIds.Of(module), module.Span, reason);
    }

    private void Changed(SchemaObject module, Redefinition? redefinition)
    {
        if (redefinition is not null)
            Entry(NodeIds.Of(module), module.Span, UnresolvedReasons.DefinedTwice);
    }

    /// <summary>That an object may do anything, for a reason that is of the whole of it.</summary>
    private void Entry(string id, SourceSpan span, string reason) => edges.Unresolved(id, span.Start, span.Start, reason, GraphScope.Any, []);

    /// <summary>The table or view a trigger is on, which its definition names.</summary>
    private void Parent(Trigger trigger)
    {
        var on = new WrittenName(new NameParts(null, null, trigger.Parent.Schema, trigger.Parent.Name), NameUse.References, WriteOperations.None, names.Named(trigger.Parent), trigger.Span.Start, trigger.Span.Start);
        bodies.Add(new ReadBody(NodeIds.Of(trigger), !model.TriggersThroughVariable.Contains(trigger), new WrittenNames([on], [])));
    }

    // ---- What the names of every body say before any is followed ----

    private void Named(ReadBody body, WrittenName name)
    {
        var (meaning, parts) = (name.Meaning, name.Parts);
        switch (meaning.Kind)
        {
            case MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure when name.Makes:
            case MeaningKind.Cursor when name.Makes && meaning.Cursor != CursorScope.Local:
                shared.Add((meaning.Kind, parts.Name, body.Id));
                break;
            case MeaningKind.System:
                nodes.Name(new GraphNode(Written(parts), NodeIds.Written(parts)) { Origin = "system" });
                break;
            case MeaningKind.Elsewhere:
                nodes.Name(new GraphNode(Written(parts), NodeIds.Written(parts)) { Kind = KindElsewhere(parts), Database = parts.Database, Server = parts.Server });
                break;
            case MeaningKind.Missing or MeaningKind.KindNotHeld when name.Made is { } kind && meaning.Wanted is [{ Set: var set, Name: not null }, ..]:
                var id = NodeIds.Of(set, IsOnePart(set) ? parts.Name : NodeIds.Written(parts));
                made.Add((set, parts.Schema, parts.Name, id));
                nodes.Name(new GraphNode(id, IsOnePart(set) ? parts.Name : NodeIds.Written(parts)) { Kind = Kind(kind), Origin = "statement" });
                break;
        }
    }

    private static string Written(NameParts parts) => NodeIds.Of(WantedSet.Objects, NodeIds.Written(parts));

    private static bool IsOnePart(WantedSet set) => set is WantedSet.Assemblies or WantedSet.DatabaseTriggers or WantedSet.ServerTriggers;

    /// <summary>The kind of an object of another database, where the project has the database.</summary>
    private string? KindElsewhere(NameParts parts)
    {
        if (parts is not { Server: null, Database: { } database, Schema: { } schema } || model.Databases.GetValueOrDefault(database) is not { } other)
            return null;
        var name = new ObjectName(schema, parts.Name);
        return other.FindTable(name) is not null ? "table"
            : other.FindProcedure(name) is not null ? "procedure"
            : other.FindReadable(name) switch
            {
                View => "view",
                Function => "function",
                Synonym => "synonym",
                _ => null,
            };
    }

    // ---- What each name gives ----

    private void Use(ReadBody body, WrittenName name)
    {
        var meaning = name.Meaning;
        switch (meaning.Kind)
        {
            case MeaningKind.ChangedRows:
                // Rows of the table the trigger is on, which it already names.
                return;
            case MeaningKind.System:
                edges.Add(body, name, Written(name.Parts), isSure: meaning.IsSure);
                return;
            case MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure or MeaningKind.Cursor:
                if (!name.Makes && !meaning.IsOwn)
                    Shared(body, name);
                return;
            case MeaningKind.Elsewhere:
                edges.Add(body, name, Written(name.Parts), isSure: meaning.IsSure);
                edges.Unresolved(body.Id, name.At, name.Statement, UnresolvedReasons.OtherDatabase, GraphScope.Outside, []);
                break;
        }

        foreach (var one in meaning.Objects)
            edges.Add(body, name, NodeIds.Of(one), meaning.IsSure);
        foreach (var one in meaning.OneParts)
            edges.Add(body, name, NodeIds.Of(one.Set, one.Name ?? ""), meaning.IsSure);

        // What a statement makes and nothing defines is its own node, sure where it says the schema.
        if (name.Makes && meaning.Kind is MeaningKind.Missing or MeaningKind.KindNotHeld && made.Exists(m => IsMadeBy(m, name)))
        {
            foreach (var one in made.Where(m => IsMadeBy(m, name)).Select(m => m.Id).Distinct(StringComparer.Ordinal))
                edges.Add(body, name, one, isSure: name.Parts.Schema is not null || IsOnePart(meaning.Wanted[0].Set));
            return;
        }

        foreach (var one in made.Where(m => meaning.Wanted.Any(w => MayBe(m, w))).Select(m => m.Id).Distinct(StringComparer.Ordinal))
            edges.Add(body, name, one, isSure: false);
        if (meaning.Wanted.Count > 0 || meaning.MayBeAny)
            edges.Unresolved(body.Id, name.At, name.Statement, Reason(meaning.Kind), Scope(name), meaning.Wanted.Select(w => new GraphName(NodeIds.Prefix(w.Set), w.Schema, w.Name)));
    }

    /// <summary>What a body may share with another: each body that makes one of the name, since the source may not show that it calls this one, and any that isn't here.</summary>
    private void Shared(ReadBody body, WrittenName name)
    {
        var kind = name.Meaning.Kind;
        var (what, reason) = kind switch
        {
            MeaningKind.TemporaryTable => ("temporary-table", UnresolvedReasons.CallerTable),
            MeaningKind.TemporaryProcedure => ("temporary-procedure", UnresolvedReasons.CallerProcedure),
            _ => ("cursor", UnresolvedReasons.CallerCursor),
        };

        // A temporary object's name is compared as the server's own collation says, which the source never gives.
        var use = kind == MeaningKind.TemporaryProcedure && name.Use == NameUse.Executes ? GraphEdgeKind.Executes : GraphEdgeKind.References;
        foreach (var by in shared
            .Where(s => s.Kind == kind && (kind == MeaningKind.Cursor ? model.Names.Compare(s.Name, name.Parts.Name) != NameMatch.Different : NameComparison.Server.May(s.Name, name.Parts.Name)))
            .Select(s => s.By).Distinct(StringComparer.Ordinal))
        {
            edges.Add(body, name, by, isSure: false, use, what);
        }

        edges.Unresolved(body.Id, name.At, name.Statement, reason, GraphScope.Any, []);
    }

    private static bool IsMadeBy((WantedSet Set, string? Schema, string Name, string Id) one, WrittenName name) =>
        one.Set == name.Meaning.Wanted[0].Set && one.Schema == name.Parts.Schema && one.Name == name.Parts.Name;

    private bool MayBe((WantedSet Set, string? Schema, string Name, string Id) one, WantedName wanted) =>
        one.Set == wanted.Set
        && (one.Schema is null || wanted.Schema is null || model.Names.Compare(one.Schema, wanted.Schema) != NameMatch.Different)
        && (wanted.Name is null || model.Names.Compare(one.Name, wanted.Name) != NameMatch.Different);

    /// <summary>
    /// How far a name that may mean something the project doesn't define goes. What is read, written or run may do more, as a view or a table's trigger does, so any object may be
    /// concerned. So may a value of a type, which may be a CLR one. What is only named does nothing.
    /// </summary>
    private static GraphScope Scope(WrittenName name) =>
        name.Meaning.MayBeAny || name.MayBePart || name.MayRun ? GraphScope.Any
        : name.Meaning.Kind is MeaningKind.Elsewhere or MeaningKind.WholeSchema || name.Use == NameUse.References
            || name.Meaning.Wanted.All(w => w.Set is WantedSet.Types or WantedSet.XmlSchemaCollections or WantedSet.Assemblies) ? GraphScope.Names
        : GraphScope.Any;

    private IEnumerable<GraphUnread> Unread() =>
    [
        .. model.Unread.Select(u => new GraphUnread("package", GraphScope.Any) { Name = u.Name }),
        .. model.UnreadScripts.Select(s => new GraphUnread(s.IsString ? "string" : "script", s.Names is null ? GraphScope.Any : GraphScope.Names)
        {
            At = NodeList.Place(s.At),
            Names = [.. (s.Names ?? []).Select(n => new GraphName(null, null, n))],
        }),
    ];

    private static string? Kind(MadeKind kind) => kind switch
    {
        MadeKind.Table => "table",
        MadeKind.View => "view",
        MadeKind.Procedure => "procedure",
        MadeKind.Function => "function",
        MadeKind.Trigger => "trigger",
        MadeKind.Synonym => "synonym",
        MadeKind.Sequence => "sequence",
        MadeKind.Type => "type",
        MadeKind.XmlSchemaCollection => "xml-schema-collection",
        MadeKind.Assembly => "assembly",
        MadeKind.Aggregate => "aggregate",
        MadeKind.Default => "default",
        MadeKind.Rule => "rule",
        MadeKind.SecurityPolicy => "security-policy",
        MadeKind.Queue => "queue",
        _ => null,
    };

    private static string Reason(MeaningKind kind) => kind switch
    {
        MeaningKind.Missing => UnresolvedReasons.MissingObject,
        MeaningKind.KindNotHeld => UnresolvedReasons.KindNotHeld,
        MeaningKind.WholeSchema => UnresolvedReasons.WholeSchema,
        MeaningKind.Elsewhere => UnresolvedReasons.MaybeThisDatabase,
        _ => UnresolvedReasons.NameMayChange,
    };

    private static string Reason(UnfollowedReason reason) => reason switch
    {
        UnfollowedReason.StatementNotHandled => UnresolvedReasons.StatementNotHandled,
        UnfollowedReason.NameNotHandled => UnresolvedReasons.NameNotHandled,
        UnfollowedReason.DynamicSql => UnresolvedReasons.DynamicSql,
        UnfollowedReason.ProcedureVariable => UnresolvedReasons.ProcedureVariable,
        UnfollowedReason.SystemProcedure => UnresolvedReasons.SystemProcedure,
        UnfollowedReason.ProcedureNumber => UnresolvedReasons.ProcedureNumber,
        UnfollowedReason.FunctionTakesName => UnresolvedReasons.FunctionTakesName,
        UnfollowedReason.TypeMethod => UnresolvedReasons.TypeMethod,
        UnfollowedReason.RunsElsewhere => UnresolvedReasons.RunsElsewhere,
        UnfollowedReason.ReadsElsewhere => UnresolvedReasons.ReadsElsewhere,
        UnfollowedReason.ServiceBroker => UnresolvedReasons.ServiceBroker,
        UnfollowedReason.PartitionFunction => UnresolvedReasons.PartitionFunction,
    };
}
