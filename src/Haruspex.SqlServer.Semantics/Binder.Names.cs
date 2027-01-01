using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// Schema names written without a schema, and what an EXEC runs.
public sealed partial class Binder
{
    /// <summary>
    /// The local temporary table a name written as a table means: its last part, when that starts with one <c>#</c>; null for
    /// any other. SQL Server ignores every other part of such a name, whatever schema, database or server it names
    /// (<c>dbo.#t</c>, <c>tempdb..#t</c>): a statement that reads or writes it takes up to four parts (<c>srv.tempdb.dbo.#t</c>),
    /// and one that makes or drops it up to three, refusing a fourth with Msg 117 (observed:
    /// A_temporary_table_named_with_a_schema_database_or_server_is_the_sessions_own,
    /// A_temporary_table_is_made_or_dropped_with_three_parts_at_most), so a write through such a name
    /// is a write to the table, which the walk must see. A global one (<c>##t</c>) is shared with every session, which may
    /// change it at any time, so it is read as a permanent table is. The walk keeps what each holds by this name, and a body
    /// can create a given <c>#t</c> once (observed: A_procedure_cannot_create_a_temporary_table_twice_even_after_dropping_it).
    /// </summary>
    /// <param name="name">The name as a statement writes it: <c>CREATE TABLE</c>, <c>DROP TABLE</c>, <c>SELECT … INTO</c>, a FROM.</param>
    public static LocalName? Temporary(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name is { BaseIdentifier.Value: var own } && own.StartsWith('#') && !own.StartsWith("##", StringComparison.Ordinal)
            ? new LocalName(own)
            : null;
    }

    /// <summary>
    /// Whether a name written as a table means one of a database, rather than a temporary one, local or global, which is in
    /// <c>tempdb</c> whatever its other parts say (<see cref="Temporary(SchemaObjectName)"/>).
    /// </summary>
    /// <param name="name">The name as written.</param>
    public static bool IsPermanent(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !name.BaseIdentifier.Value.StartsWith('#');
    }

    /// <summary>Whether a name says which database its object is in, which may be another than the one the statement runs in.</summary>
    /// <param name="name">The name as written; a temporary table's is not asked about.</param>
    public static bool NamesDatabase(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.DatabaseIdentifier is not null;
    }

    /// <summary>
    /// The local temporary table a write's target names (<see cref="Temporary(SchemaObjectName)"/>), when it is written as a
    /// table's name rather than a table variable or a function; null otherwise. An alias a FROM clause gives may share the name, so
    /// a caller asks this only of a write without one.
    /// </summary>
    /// <param name="target">An INSERT's, UPDATE's or DELETE's target.</param>
    public static LocalName? TemporaryTarget(TableReference? target) =>
        target is NamedTableReference { SchemaObject: { } name } ? Temporary(name) : null;

    /// <summary>
    /// The object a name means when it is written with its schema, in this database: <c>dbo.box</c>. Null for a name without
    /// its schema, whose meaning depends on where it is written and who runs it, and for one in another database or on a linked
    /// server. For a reference whose resolution without a schema isn't modelled, such as <c>WITH RESULT SETS (AS OBJECT …)</c>.
    /// </summary>
    /// <param name="name">The name as written.</param>
    public static ObjectName? Qualified(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name is { ServerIdentifier: null, DatabaseIdentifier: null, SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var own }
            ? new ObjectName(schema, own)
            : null;
    }

    /// <summary>
    /// The objects a name written as the target of a write may mean, by the rule <see cref="Bind"/> resolves table names
    /// with: a schema-qualified name means itself; an unqualified one, what <see cref="SchemaNames.Resolve"/> finds among the
    /// tables, views and synonyms (every one of them where it finds several, since which is written depends on the caller's
    /// default schema), and <c>dbo</c>'s when it finds none. Empty for a name in another database or on a linked server, which
    /// the project cannot show, and for one that surely is the server's own (<see cref="ServerNames"/>). One that only may be keeps the
    /// project's objects, whose triggers the write may fire, but says nothing of their columns: <see cref="TableWritten"/>.
    /// </summary>
    /// <param name="name">The name as written; a temporary table's or a body's own relation's is not asked about.</param>
    public IReadOnlyList<ObjectName> ResolveWritten(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ResolveWritten(name.ServerIdentifier is not null || name.DatabaseIdentifier is not null, name.SchemaIdentifier?.Value, name.BaseIdentifier.Value, search);
    }

    /// <summary>
    /// The one table of the project's that a name written as the target of a write surely means, as its definition has it; null where it may mean another
    /// object, or a statement changes the table later.
    /// </summary>
    /// <param name="name">The name as written.</param>
    public Table? TableWritten(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Model.ServerNames.Taking(name.SchemaIdentifier?.Value, name.BaseIdentifier.Value) is null
            && ResolveWritten(name) is [var only] && Model.FindTableRedefinition(only) is null ? Model.FindTable(only) : null;
    }

    /// <summary>
    /// The objects a synonym's target may mean, by the rule <see cref="ResolveWritten(SchemaObjectName)"/> gives, except that a
    /// target without a schema is looked for in the synonym's schema and then in <c>dbo</c>, whoever reads it (see
    /// <see cref="SchemaSearch"/>).
    /// </summary>
    /// <param name="synonym">The synonym.</param>
    public IReadOnlyList<ObjectName> ResolveWritten(Synonym synonym)
    {
        ArgumentNullException.ThrowIfNull(synonym);
        var target = synonym.For;
        return ResolveWritten(target.Server is not null || target.Database is not null, target.Schema, target.Name, SchemaSearch.Within(synonym));
    }

    private List<ObjectName> ResolveWritten(bool elsewhere, string? schema, string name, SchemaSearch searched)
    {
        if (elsewhere || Model.ServerNames.Taking(schema, name) is { IsSure: true })
            return [];
        if (schema is not null)
            return [new ObjectName(schema, name)];
        // By the caller's rule, a function is read, never written: every table, view or synonym of the name may be what is
        // written. In a module's definition the name means its schema's object, or dbo's, whatever it is, a function included.
        var objects = searched.Own is null ? Readable().Where(o => o is not Function) : Readable();
        List<ObjectName> meant = SchemaNames.Resolve(objects, name, searched, Model.NameChangesIn(NameSet.Objects), Model.Names) switch
        {
            OneObject one => [one.Named.Name],
            SeveralObjects several => [.. several.Candidates.Select(c => c.Name)],
            UnsureObjects unsure => [.. unsure.Candidates.Select(c => c.Name)],
            NoObject none => [none.InDbo],
            ChangedName changed => [.. MayMean(changed, name, searched, Readable())],
        };

        // A trigger on a name of the module's schema says that something makes a table or a view of it, though the project defines none
        // (observed: A_write_without_a_schema_fires_the_trigger_of_a_table_that_a_string_which_can_t_be_read_makes).
        if (searched.Own is { } own && new ObjectName(own, name) is var mine && !meant.Contains(mine) && Model.TriggersOn(mine).Any())
            meant.Add(mine);
        return meant;
    }

    /// <summary>
    /// Every object a name a statement may change may then mean, for a write to follow to its triggers: what it finds now, each
    /// object a change may make of the name, in its schema or, written without one, in the module's or <c>dbo</c>, and the object
    /// a move or a rename brings, whose triggers come with it: written without a schema in a body, that is the caller's, so each
    /// object of <paramref name="objects"/> of its name. One taken away from a module's schema leaves the name to <c>dbo</c>'s
    /// (observed: A_write_without_a_schema_fires_the_triggers_of_what_a_script_leaves).
    /// </summary>
    private IEnumerable<ObjectName> MayMean(ChangedName changed, string name, SchemaSearch searched, IEnumerable<SchemaObject> objects)
    {
        var each = changed.Found.Select(f => f.Name);
        foreach (var change in changed.Changes.Where(c => c.Appears))
        {
            each = each.Concat(change.Schema is { } schema ? [new ObjectName(schema, name)] : [new ObjectName(searched.Own ?? "dbo", name), new ObjectName("dbo", name)]);
            if (change.From is { } from)
            {
                each = each.Append(from);
                if (change.FromAnySchema)
                    each = each.Concat(objects.Where(o => NameComparison.Folds(o.Name.Name, from.Name)).Select(o => o.Name));
            }
        }

        if (searched.Own is { } own && !NameComparison.Folds(own, "dbo") && changed.Changes.Any(c => !c.Appears))
        {
            each = each.Concat(objects.Select(o => o.Name).Where(n => NameComparison.Folds(n.Schema, "dbo") && Model.Names.Compare(n.Name, name) != NameMatch.Different));
            if (Model.NameChangesIn(NameSet.Objects).Any(c => c.Appears && c.MayName("dbo", name, Model.Names)))
                each = each.Append(new ObjectName("dbo", name));
        }

        return each.Distinct();
    }

    /// <summary>What a name means where a statement may change which object it is (<see cref="ChangedName"/>): not known.</summary>
    /// <param name="written">The name as written.</param>
    /// <param name="change">The first statement that may change it.</param>
    private static UnresolvedTarget Changed(string written, NameChange change) =>
        new(Problem(BindingProblemKind.TableRedefined, Redefinitions.Why(written, change), change.At));

    /// <summary>
    /// The sequence <c>NEXT VALUE FOR</c> names: by its schema when it names one, and otherwise as a table's name is found from
    /// where it is written, in a module's schema and then <c>dbo</c> whoever calls (observed:
    /// An_unqualified_sequence_in_a_procedure_is_looked_for_in_the_procedures_schema_then_dbo). Null for a name the model has no
    /// sequence of, one several schemas share where the caller decides, and one in another database or on a linked server.
    /// </summary>
    /// <param name="name">The name as written.</param>
    public Sequence? ResolveSequence(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
            return null;
        if (name.SchemaIdentifier is not null)
            return Model.Replaced(NameSet.Objects, SyntaxReader.Name(name)) is null ? Model.FindSequence(SyntaxReader.Name(name)) : null;
        return SchemaNames.Resolve(Model.Sequences, name.BaseIdentifier.Value, search, Model.NameChangesIn(NameSet.Objects), Model.Names) is OneObject { Named: Sequence one } ? one : null;
    }

    /// <summary>Every object a FROM clause could read: the tables, and the views, synonyms and functions.</summary>
    private IEnumerable<SchemaObject> Readable() => Model.Tables.Cast<SchemaObject>().Concat(Model.Readable);

    /// <summary>Whether another statement that defines, alters or drops a module is what leaves it unknown, and not one that gives its name to another object.</summary>
    private static bool IsDefinedByOthers(Redefinition? redefinition) =>
        redefinition is { Statement: not (RedefiningStatement.OtherSpelling or RedefiningStatement.Rename or RedefiningStatement.Transfer or RedefiningStatement.ChangeOwner) };

    // ---- EXEC ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Binds what an <c>EXEC</c> runs: a procedure of the project, or why its results cannot be known from the project. An
    /// unqualified name resolves by the caller's rule even inside a module (<see cref="SchemaSearch.Caller"/>): to the one
    /// procedure of that name, if exactly one schema has it, since SQL Server looks in the caller's default schema and then in
    /// <c>dbo</c>.
    /// </summary>
    /// <param name="execute">The <c>EXEC</c>'s specification: of a statement, or of <c>INSERT … EXEC</c>.</param>
    public CallTarget BindCall(ExecuteSpecification execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        var at = At(execute);
        var text = FragmentText.OneLine(execute);
        UnknowableCall Unknowable(UnknowableCallKind kind, string detail, ObjectName? name = null) => new(kind, name, detail, at);

        if (execute.LinkedServer is not null)
            return Unknowable(UnknowableCallKind.MissingProcedure, $"{text} runs on the linked server {execute.LinkedServer.Value}, whose procedures are not in the project.");

        return execute.ExecutableEntity switch
        {
            ExecutableStringList => Unknowable(UnknowableCallKind.DynamicSql, $"{text} runs dynamic SQL, a string built when the procedure runs, so its result sets are not known."),
            ExecutableProcedureReference { ProcedureReference.ProcedureVariable: { } variable } => Unknowable(UnknowableCallKind.ProcedureVariable, $"{text} runs the procedure named in {variable.Name}, which is chosen when it runs."),
            ExecutableProcedureReference { AdHocDataSource: not null } => Unknowable(UnknowableCallKind.MissingProcedure, $"{text} runs a procedure through OPENDATASOURCE, which is not in the project."),
            ExecutableProcedureReference { ProcedureReference.ProcedureReference: { Name: { } name } called } => BindProcedure(name, ProcedureNumber.Other(called), text, at),
            _ => Unknowable(UnknowableCallKind.MissingProcedure, $"{text} is not a form of EXEC that is modelled."),
        };
    }

    private CallTarget BindProcedure(SchemaObjectName name, string? other, string text, SourceLocation at)
    {
        var own = name.BaseIdentifier.Value;

        // The server's own procedures are looked for by a name in dbo or sys, or without a schema, and in no other schema
        // (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md).
        var inOther = name.SchemaIdentifier is { Value: { Length: > 0 } and var written } && Model.Names.Compare(written, "dbo") == NameMatch.Different
            && Model.Names.Compare(written, "sys") == NameMatch.Different;
        var isHere = name.ServerIdentifier is null && name.DatabaseIdentifier is null;

        // Whether a name of the server's surely means its own there, and not a function of the database's in a schema that only looks like dbo, or anything of another
        // server's (observed: The_servers_own_procedures_run_where_the_database_has_a_function_of_the_name). Another database may compare names by other rules.
        var there = isHere ? Model.Names : NameComparison.Server;
        var isSurelySystems = name.ServerIdentifier is null && (name.SchemaIdentifier is not { Value: { Length: > 0 } and var schema } || there.Is(schema, "dbo") || there.Is(schema, "sys"));
        if (!inOther && SystemNames.May(own, "sp_executesql"))
        {
            return new UnknowableCall(UnknowableCallKind.DynamicSql, null, $"{text} runs dynamic SQL, a string built when the procedure runs, so its result sets are not known.", at)
            {
                IsSurelyProcedure = isSurelySystems && other is null && there.Is(own, "sp_executesql"),
            };
        }

        // Any number but 1 is a procedure of its own, never the one its name alone means, and none is read (decision 0213). No name is
        // given, so that what is declared of the procedure's results isn't taken for this one's.
        if (other is not null)
        {
            var group = name.SchemaIdentifier is null ? own : SyntaxReader.Name(name).ToString();
            return new UnknowableCall(UnknowableCallKind.MissingProcedure, null, $"{text} runs number {other} of the numbered procedure {group}, and haruspex reads only number 1 of one.", at);
        }

        // A schema that only may be dbo may be the project's own, and hold a procedure, a function or a synonym that EXEC runs.
        var isSystems = !inOther && (name.SchemaIdentifier is not { Value: { Length: > 0 } and var where } || Model.Names.Is(where, "dbo") || Model.Names.Is(where, "sys")
            || (Model.FindProcedure(SyntaxReader.Name(name)) is null && Model.FindReadable(SyntaxReader.Name(name)) is not (ScalarFunction or Synonym)));
        if (isSystems && SystemProcedures.Find(own, isHere ? Model.Names : NameComparison.Server, name.SchemaIdentifier is { Value: var sys } && Model.Names.Is(sys, "sys")) is { } known)
            return new SystemProcedureCall(known, at) { IsSurelyProcedure = isSurelySystems };

        var servers = isHere ? Model.ServerNames.Taking(name.SchemaIdentifier?.Value, own) : null;
        if (servers is { Kind: ServerNameKind.View })
        {
            return new UnknowableCall(UnknowableCallKind.MissingProcedure, null,
                $"{text}: {servers.Why(FragmentText.OneLine(name))} SQL Server refuses to run a view (2809).", at);
        }

        // One the list lacks may be of another version's, unless the database has it in dbo and its name begins xp_: dbo. means the database's there.
        var isDbos = isHere && name.SchemaIdentifier is { Value: var dbo } && Model.Names.Is(dbo, "dbo") && servers is null
            && !Model.Names.May(own[..Math.Min(3, own.Length)], "sp_") && Model.FindProcedure(SyntaxReader.Name(name)) is not null;
        if (servers is not null || (!inOther && !isDbos && Model.ServerNames.MayBeSystemProcedure(own)))
        {
            // The name what is declared of its results is looked for by. The project's own procedure isn't what runs, so what is declared of that isn't of this.
            var system = new ObjectName(name.SchemaIdentifier?.Value ?? "sys", own);
            var hasProjects = isHere && Model.FindProcedure(system) is not null;
            var also = !hasProjects ? ""
                : servers is { IsSure: true } ? $" The project's {system} has that name, but SQL Server runs its own procedure of that name instead."
                : $" The project's {system} has that name, but SQL Server runs its own procedure of that name instead, if it has one.";
            var what = servers is { Kind: ServerNameKind.Function } ? $"{system}, which may be SQL Server's own function" : $"{system}, which may be a system procedure";
            return new UnknowableCall(UnknowableCallKind.SystemProcedure, servers is not null && hasProjects ? system with { Schema = "sys" } : system, $"{text} runs {what}, whose results are SQL Server's own.{also}", at);
        }

        if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
            return new UnknowableCall(UnknowableCallKind.MissingProcedure, null, $"{text} runs a procedure of another database, which is not in the project.", at);

        if (name.SchemaIdentifier is not null)
        {
            var objectName = SyntaxReader.Name(name);
            var procedure = Model.FindProcedure(objectName);

            // One that several statements define is unknown for that, which says more than that another object may have its name.
            if (!IsDefinedByOthers(procedure?.Redefinition) && Model.Replaced(NameSet.Objects, objectName) is { } replaced)
                return new UnknowableCall(UnknowableCallKind.AmbiguousProcedure, null, $"{text}: {Redefinitions.Why(objectName.ToString(), replaced)}", at) { Change = replaced };
            return procedure is not null
                ? Runs(procedure, at)
                : new UnknowableCall(UnknowableCallKind.MissingProcedure, objectName, Missing(objectName, text), at) { Function = (Model.FindReadable(objectName) as ScalarFunction)?.Name };
        }

        // Observed: An_exec_or_dynamic_sql_in_a_procedure_follows_the_caller. The module's own schema is passed over. The name is
        // looked for among every object of the schema's namespace, not only procedures: the first schema searched that has an
        // object of that name decides, whatever its kind (observed: An_exec_without_a_schema_runs_whatever_object_takes_the_name).
        return SchemaNames.Resolve(Readable().Concat(Model.Procedures), own, SchemaSearch.Caller, Model.NameChangesIn(NameSet.Objects), Model.Names) switch
        {
            ChangedName changed => new UnknowableCall(UnknowableCallKind.AmbiguousProcedure, null, $"{text}: {Redefinitions.Why(own, changed.Changes[0])}", at) { Change = changed.Changes[0] },
            OneObject { Named: Procedure procedure } => Runs(procedure, at),
            OneObject { Named: var found } => new UnknowableCall(UnknowableCallKind.MissingProcedure, found.Name, NotAProcedure(found, text), at) { Function = (found as ScalarFunction)?.Name },
            SeveralObjects several => new UnknowableCall(UnknowableCallKind.AmbiguousProcedure, null,
                $"{text} names {own} without a schema, and {Candidates(several.Candidates)} have that name: which runs depends on the caller's default schema.", at),
            UnsureObjects unsure => new UnknowableCall(UnknowableCallKind.AmbiguousProcedure, null, $"{text}: {unsure.Why(own)}", at),
            NoObject none => new UnknowableCall(UnknowableCallKind.MissingProcedure, none.InDbo, Missing(none.InDbo, text), at),
        };
    }

    /// <summary>The call of a procedure of the project. One that another statement redefines may have given its name to a function.</summary>
    private static ProcedureCall Runs(Procedure procedure, SourceLocation at) => new(procedure, at) { IsSurelyProcedure = procedure.Redefinition is null };

    /// <summary>
    /// Why an EXEC of an object that is no procedure has no results the project can say: a synonym runs what it stands for, which
    /// is not followed; a scalar function runs and returns no result set; a table, a view or a table-valued function is refused
    /// (2809), so the call never runs (observed: An_exec_without_a_schema_runs_whatever_object_takes_the_name).
    /// </summary>
    private static string NotAProcedure(SchemaObject named, string text) => named switch
    {
        Synonym => $"{text} runs the synonym {named.Name}, which is not modelled yet.",
        ScalarFunction => $"{text} runs the function {named.Name}, which returns no result set, and that is not modelled yet.",
        _ => $"{text} names the {SchemaNames.Kind(named)} {named.Name}, which SQL Server refuses to run (2809).",
    };

    /// <summary>
    /// The candidates for a name, as a message lists them: by name alone when all are procedures, and otherwise each with its kind.
    /// </summary>
    private static string Candidates(IEnumerable<SchemaObject> candidates)
    {
        var all = candidates.ToList();
        return string.Join(" and ", all.All(c => c is Procedure) ? all.Select(c => c.Name.ToString()) : all.Select(c => $"the {SchemaNames.Kind(c)} {c.Name}"));
    }

    private string Missing(ObjectName name, string text) => Model.FindReadable(name) is { } named
        ? NotAProcedure(named, text)
        : $"{text} runs {name}, which is not a procedure of the project.{SchemaGaps.MayBeIn(Model)}";
}
