using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether the triggers a statement fires may return result sets. A trigger's result sets arrive in the caller's
/// stream where the statement is, even when no row is affected, and SQL Server allows them unless the server's
/// <c>disallow results from triggers</c> option is on, which it is not by default (observed in <c>DmlObservationTests</c>;
/// README.md in this folder, "Triggers"). So a statement that fires a trigger of the project that may return results
/// makes the procedure's results unknown, and a write to a table the project does not define gets a warning, once per
/// table, since a trigger there would not be seen.
/// </summary>
/// <remarks>
/// <para>
/// Which triggers fire is followed transitively, each step observed: the triggers on the table for the statement's events
/// (an <c>INSTEAD OF</c> one included); for a view, its <c>INSTEAD OF</c> triggers, and for the events none covers, the
/// tables it reads; for a delete or update, the triggers of the tables whose foreign keys cascade from it; and each
/// trigger's own writes and calls; and for a statement in one that defines a permanent table or an index, the DDL triggers that
/// cover its event (<see cref="DdlStatements"/>). Every reachable trigger is checked, a superset of those that fire, which claims less.
/// </para>
/// <para>
/// A trigger may return results unless every statement in it is known not to: a list kept short on purpose. A
/// <c>SELECT</c> that returns rows, an <c>OUTPUT</c> without <c>INTO</c>, a <c>FETCH</c> without <c>INTO</c>, a call of
/// anything but a procedure of the project (which is read the same way), and any statement not on the list count.
/// </para>
/// </remarks>
internal sealed class FiredTriggers(DatabaseModel model, List<Diagnostic> warnings, Summaries summaries)
{
    private readonly HashSet<string> warned = new(NameComparison.Folded);

    /// <summary>
    /// While the body of a trigger SQL Server refuses to create is followed, what <see cref="Refused"/> says of it, so that a ROLLBACK
    /// found there is told apart; null otherwise.
    /// </summary>
    private TriggerRefusal? refusing;

    /// <summary>
    /// Why <paramref name="trigger"/>, the project's trigger on <paramref name="name"/>, may not exist as written: the first refusal
    /// of its body in the server's order (<see cref="ModuleRefusals"/>, decision 0232). It surely never exists only where the
    /// server surely refuses it; where its body reads a name the project lacks, the server may create it, and it fails when it
    /// reaches the statement. Null where it is created, or a collation only may refuse it.
    /// </summary>
    private TriggerRefusal? Refused(Trigger trigger, ObjectName name) => ModuleRefusals.Of(summaries, trigger) switch
    {
        { Sure: true, Why: var sure } => new($"SQL Server refuses to create the project's trigger {trigger.Name} on {name} ({trigger.Span}): {sure.Why}", Sure: true),
        { Why.Doubt: { } doubt } => new($"of the project's trigger {trigger.Name} on {name} ({trigger.Span}): {doubt}", Sure: false),
        { Why: var refused } => new($"the project's trigger {trigger.Name} on {name} ({trigger.Span}) is either refused by SQL Server or fails when it reaches {refused.Reached}: {refused.Why}", Sure: false),
        null => null,
    };

    /// <summary>
    /// What the triggers a write may fire can do, at any depth. Warns, once per name, of each object written that the project does not define.
    /// </summary>
    /// <param name="target">What the write is aimed at.</param>
    /// <param name="binder">The binder of the body the write is in, which resolves its names.</param>
    /// <param name="events">The statements the write is, for triggers: a MERGE is each of its actions.</param>
    /// <param name="at">Where the write is.</param>
    public Fired Check(DmlTarget target, Binder binder, DmlEvents events, SourceLocation at)
    {
        var visited = new HashSet<Visit>();
        foreach (var written in target.Objects)
        {
            var resolved = binder.ResolveWritten(written);
            if (resolved.Count == 0)
                Warn(written, at, visited);
            foreach (var name in resolved)
            {
                if (Reaches(name, events, binder, at, visited, target.MayBeAlias.Contains(written)) is { } why)
                    return Fired.None with { Why = new UnknownShape(IrUnknownReason.TriggerResults, $"The write at {at} {why}", at) };
            }
        }

        return Followed(visited);
    }

    /// <summary>
    /// What the DDL triggers a statement may fire can do, at any depth: one that defines a table, an index or a login and returns
    /// nothing itself (observed: A_ddl_statement_of_a_body_fires_a_ddl_trigger_whose_results_reach_the_caller).
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where it is.</param>
    public Fired Check(TSqlStatement statement, SourceLocation at)
    {
        var visited = new HashSet<Visit>();
        return Fires(statement, visited) is { } why
            ? Fired.None with { Why = new UnknownShape(IrUnknownReason.TriggerResults, $"The {statement.ScriptTokenStream[statement.FirstTokenIndex].Text.ToUpperInvariant()} at {at} {why}", at) }
            : Followed(visited);
    }

    /// <summary>What triggers that return nothing can do, from every step that followed them.</summary>
    private static Fired Followed(HashSet<Visit> visited)
    {
        var rollback = visited.OfType<EndVisit>().FirstOrDefault(v => v.RollsBack);
        return new(null, [.. visited.OfType<TriggerVisit>().Select(v => v.Trigger)], rollback?.At, visited.OfType<EndVisit>().Any())
        {
            RollbackRefused = rollback?.Refused,
            Unseen = visited.OfType<UnseenVisit>().Any(),
        };
    }

    /// <summary>Warns of a name written that resolves to nothing, as written, by its canonical subject (<see cref="Subject(ObjectName)"/>).</summary>
    private void Warn(SchemaObjectName written, SourceLocation at, HashSet<Visit> visited) =>
        Warn(FragmentText.OneLine(written), string.Join('.', written.Identifiers.Select(i => i.Value)), at, visited);

    /// <summary>
    /// What a config file acknowledges a warning about <paramref name="name"/> by: its parts joined by dots, without brackets, as
    /// <c>audit.log</c>, so that <c>[audit].[log]</c> and <c>audit.log</c> are one subject; the CLI compares subjects ignoring
    /// case, as SQL Server compares names.
    /// </summary>
    private static string Subject(ObjectName name) => name.Database is { } database ? $"{database}.{name.Schema}.{name.Name}" : $"{name.Schema}.{name.Name}";

    /// <summary>Warns, once for each subject, of an object written that the project doesn't define: <paramref name="name"/> as the message shows it.</summary>
    private void Warn(string name, string subject, SourceLocation at, HashSet<Visit> visited)
    {
        visited.Add(new UnseenVisit());
        if (warned.Add(subject))
        {
            warnings.Add(InferenceCodes.UndefinedWriteTarget.At(
                at,
                $"{name} is written here but is not defined in the project, so a trigger on it, which could return result sets of its own, cannot be seen. SQL Server allows results from triggers unless the server's 'disallow results from triggers' option is on, which it is not by default.",
                subject));
        }
    }

    /// <summary>How writing <paramref name="name"/> fires a trigger that may return results, as words; null when it fires none.</summary>
    /// <param name="binder">The binder of the body the write is in, which resolves the names written underneath too.</param>
    /// <param name="mayBeAlias">
    /// Whether the name may be an alias or a CTE of the write (<see cref="DmlTarget.MayBeAlias"/>), so that the project may lack nothing where it defines no such object. What the
    /// alias stands for is looked at beside it. Where it isn't the alias, the statement fails or writes what isn't seen, and it counts as that without a warning.
    /// </param>
    private string? Reaches(ObjectName name, DmlEvents events, Binder binder, SourceLocation at, HashSet<Visit> visited, bool mayBeAlias = false)
    {
        // A rename or a move brings the object's triggers with it (observed: A_renamed_object_returns_what_is_written_beside_what_is_said_of_it).
        foreach (var (origin, move) in Origins(name))
        {
            if (ReachesAsNamed(origin, events, binder, at, visited) is { } why)
                return $"writes {name}, which the {move.Statement} at {move.At} may make of {origin}, and {why}";
        }

        return ReachesAsNamed(name, events, binder, at, visited, mayBeAlias);
    }

    /// <summary>As <see cref="Reaches"/>, of the object the source declares under <paramref name="name"/> alone.</summary>
    private string? ReachesAsNamed(ObjectName name, DmlEvents events, Binder binder, SourceLocation at, HashSet<Visit> visited, bool mayBeAlias = false)
    {
        // A script that can't be read may create a trigger on it, of any kind, which may return results: on a view, an INSTEAD OF trigger, which returns
        // its results in place of the write. It may create the table too, where the project defines none.
        if (model.UnreadScripts.FirstOrDefault(u => u.MayCreateTriggers && u.MayName(name, model.Names)) is { } unread)
            return $"may fire a trigger on {name} that {unread.What} at {unread.At}, which can't be read, may create";

        // One that can't be read may give the name to a view or a synonym of any table
        // (observed: A_string_that_can_t_be_read_may_give_a_written_name_to_a_table_with_a_trigger).
        if (model.UnreadScripts.FirstOrDefault(u => u.MayGiveNames && u.MayName(name, model.Names)) is { } giving)
            return $"may write what {giving.What} at {giving.At}, which can't be read, makes of the name {name}, whose triggers aren't known";

        // A name that may be either of two leaves their triggers and the keys to them in doubt too
        // (observed: NameClaimObservationTests, "a trigger on a table named as neither of two").
        if (model.Replaced(NameSet.Objects, name) is { Respelling: { } respelling })
            return $"writes {name}, whose triggers aren't known: {respelling.Why.TrimEnd('.')}";

        // Where a statement may put another object in the name's place, the write may fire the triggers of the one a rename or a move brings, or of what a
        // synonym made again stands for (observed: A_synonym_made_again_through_a_variable_is_written_through_to_its_new_table).
        // A name the project gives nothing is what a statement makes of it.
        var isKnown = IsKnown(name);
        List<NameChange> made = isKnown && model.Replaced(NameSet.Objects, name) is null ? [] : [.. model.NameChangesIn(NameSet.Objects).Where(c => c.Appears && MayName(c, name))];
        if (made.Count > 0 && visited.Add(new ReplacedVisit(name, events)))
        {
            // Of a view made so, or one that is moved here and that the project doesn't define, the tables underneath aren't known
            // (observed: A_write_to_a_name_that_a_script_gives_to_a_view_fires_the_triggers_underneath).
            if (made.FirstOrDefault(c => c.IsUnfollowed || (c is { From: { } from, Statement: not "CREATE SYNONYM" } && !IsKnown(from))) is { } unfollowed)
                return $"may write what the {unfollowed.Statement} at {unfollowed.At} makes of the name {name}, whose triggers aren't known";
            foreach (var brought in made.Select(c => c.From).OfType<ObjectName>().Where(f => f != name))
            {
                if (Reaches(brought, events, binder, at, visited) is { } why)
                    return $"may write {brought} by the name {name}, and {why}";
            }
        }

        // A synonym has triggers only where another object takes the name.
        if (model.FindReadable(name) is Synonym && visited.Add(new WriteVisit(name, events)))
        {
            var remaining = events;
            if (FiresOn(name, isView: false, ref remaining, visited) is { } why)
                return why;
        }

        // A write through a synonym writes its object (observed: A_write_through_a_synonym_fires_the_triggers_of_its_table).
        if (model.FindReadable(name) is Synonym synonym)
        {
            if (!visited.Add(new SynonymVisit(name, events)))
                return null;
            var objects = binder.ResolveWritten(synonym);
            if (objects.Count == 0)
                Warn($"{name} (a synonym for {synonym.For})", Subject(name), at, visited);
            foreach (var target in objects)
            {
                if (Reaches(target, events, binder, at, visited) is { } why)
                    return $"writes {target} through the synonym {name}, and {why}";
            }

            return null;
        }

        var view = model.FindReadable(name) as View;
        if (!visited.Add(new WriteVisit(name, events) { MayBeAlias = mayBeAlias }))
            return null;

        var under = events;
        if (FiresOn(name, view is not null, ref under, visited) is { } fired)
            return fired;

        if (view is not null && under != DmlEvents.None)
        {
            // Observed: Dml_through_a_view_or_a_cte_fires_the_triggers_of_the_table_underneath.
            if (view.Redefinition is not null)
                return $"writes the view {name}, which is defined more than once, so the tables it writes underneath are not known";
            if (view.Query is null)
                return $"writes the view {name}, which is encrypted, so the tables it writes underneath are not known";
            foreach (var read in DmlTarget.Underneath(view.Query, model.Names))
            {
                if (binder.ResolveWritten(read).Count == 0)
                    Warn(read, at, visited);
                foreach (var below in binder.ResolveWritten(read))
                {
                    if (Reaches(below, under, binder, at, visited) is { } why)
                        return $"writes the view {name}, over {below}, and {why}";
                }
            }
        }

        // Observed: A_cascading_delete_fires_the_triggers_of_the_referencing_table. ON DELETE SET NULL and ON UPDATE
        // actions update the referencing rows, CASCADE deletes or updates them: both events are counted for each.
        if (view is null && (events & (DmlEvents.Delete | DmlEvents.Update)) != 0)
        {
            foreach (var key in model.CascadingKeysTo(name))
            {
                if (Reaches(key.Referencing, DmlEvents.Delete | DmlEvents.Update, binder, at, visited) is { } why)
                    return $"changes {key.Referencing} through the foreign key at {key.At}, and {why}";
            }

            // One that can't be read may add a key from any table it names to any other, so all of them are followed once
            // (observed: A_string_that_can_t_be_read_may_add_a_foreign_key_with_an_action).
            foreach (var script in model.UnreadScripts.Where(u => u.MayAddKeys && u.MayName(name, model.Names) && visited.Add(new KeysVisit(u.At))))
            {
                // A name that a statement gives to another table is that table's. One given a name that isn't written as a literal may be any that the script holds.
                List<NameChange> given = [.. model.NameChangesIn(NameSet.Objects).Where(c => c.Appears)];
                var isAny = given.Any(c => c.Name is null);
                var renamed = given.Where(c => c.Name is not null).Select(c => new ObjectName(c.Schema ?? "dbo", c.Name ?? ""));
                foreach (var child in model.Tables.Select(t => t.Name).Concat(model.Triggers.Select(t => t.Parent)).Concat(renamed).Distinct().Where(t => isAny || script.MayName(t, model.Names)))
                {
                    if (Reaches(child, DmlEvents.Delete | DmlEvents.Update, binder, at, visited) is { } why)
                        return $"may change {child} through a foreign key that {script.What} at {script.At}, which can't be read, may add, and {why}";
                }
            }
        }

        // The triggers that the project has on a table it doesn't define, and those that its keys reach, are followed above. The table may have others
        // (observed: A_write_to_a_table_that_the_project_only_alters_or_drops_fires_a_trigger_that_it_lacks).
        if (isKnown)
            return null;
        if (mayBeAlias)
            visited.Add(new UnseenVisit());
        else
            Warn(name.ToString(), Subject(name), at, visited);
        foreach (var other in model.Tables.Select(t => t.Name).Concat(model.Views.Select(v => v.Name)).Where(o => model.MayBeNamed(name, o)))
        {
            if (Reaches(other, events, binder, at, visited) is { } why)
                return $"writes {name}, which may be {other} under {model.Names.Describe}, and {why}";
        }

        return null;
    }

    /// <summary>
    /// Whether the project says what a name is: a table, a view or a synonym. A statement that only alters or drops it doesn't, so it may have triggers
    /// that the project doesn't show.
    /// </summary>
    private bool IsKnown(ObjectName name) => model.FindReadable(name) is not null || model.FindTable(name) is not null;

    /// <summary>How writing a name fires a trigger on it that may return results, as words; null when it fires none.</summary>
    /// <param name="name">The name.</param>
    /// <param name="isView">Whether it is a view's.</param>
    /// <param name="remaining">The statements the write is; without those that an <c>INSTEAD OF</c> trigger on a view runs in place of, once this returns.</param>
    /// <param name="visited">What the walk has followed.</param>
    private string? FiresOn(ObjectName name, bool isView, ref DmlEvents remaining, HashSet<Visit> visited)
    {
        var events = remaining;
        var fires = model.TriggersOn(name).Where(t => (t.Events & events) != 0).ToList();
        fires.ForEach(summaries.NotFound.Fired);
        fires.ForEach(summaries.Failing.Read);
        foreach (var trigger in fires)
        {
            var refused = Refused(trigger, name);
            visited.Add(new TriggerVisit(new FiredTrigger(trigger.Name.ToString(), trigger.Span, trigger.Body) { Refused = refused }));
            var outer = refusing;
            refusing = refused ?? refusing;
            try
            {
                if (Returns(trigger.Body, trigger.Span, SchemaSearch.Within(trigger), visited) is { } why)
                {
                    // A trigger the server surely refuses never exists, so the write doesn't fire it; one it may create fails when
                    // it runs. Either way a rewritten one may do what its body does, so the results stay as unknown as they were,
                    // and the reason says why (observed: A_write_to_a_table_whose_trigger_was_refused_fires_no_trigger,
                    // A_write_fires_a_trigger_created_over_a_missing_table_and_fails).
                    return refused is null
                        ? $"fires the trigger {trigger.Name} on {name} ({trigger.Span}), which {why}"
                        : $"writes {name}, but {refused.Why}. {refused.Fate("the write")}; the results are left unknown because its body {why}, {refused.Still}.";
                }
            }
            finally
            {
                refusing = outer;
            }

            // On a view, INSTEAD OF runs in place of the statement, so the tables underneath are written only by what it does.
            if (isView && trigger.InsteadOf)
                remaining &= ~trigger.Events;
        }

        return null;
    }

    /// <summary>
    /// The declared tables, views and synonyms that renames and moves may leave under <paramref name="name"/>, each with the statement that takes
    /// it from its own name. An object may pass through names that nothing declares, so each statement's old name is followed in turn, once.
    /// </summary>
    private List<(ObjectName Origin, NameChange Move)> Origins(ObjectName name)
    {
        List<NameChange> moves = [.. model.NameChangesIn(NameSet.Objects).Where(c => c is { Appears: true, Move: not null })];
        if (moves.Count == 0)
            return [];
        List<ObjectName> declared = [.. model.Tables.Select(t => t.Name), .. model.Views.Select(v => v.Name), .. model.Synonyms.Select(s => s.Name)];
        List<ObjectName> known = [.. declared, .. moves.Where(m => m.Name is not null).Select(m => new ObjectName(m.Schema ?? "dbo", m.Name ?? ""))];
        var origins = new List<(ObjectName, NameChange)>();
        var followed = new HashSet<ObjectName> { name };
        var left = new Queue<ObjectName>([name]);
        while (left.TryDequeue(out var one))
        {
            foreach (var move in moves.Where(m => MayName(m, one)))
            {
                // Without a schema in a body, the old name may be of any schema a name here has.
                foreach (var from in known.Where(k => IsFrom(move, k)).Where(followed.Add))
                {
                    left.Enqueue(from);
                    if (declared.Contains(from))
                        origins.Add((from, move));
                }
            }
        }

        return origins;
    }

    private bool IsFrom(NameChange move, ObjectName name) =>
        move.From is not { } from || (MayBe(from.Name, name.Name) && (move.FromAnySchema || MayBe(from.Schema, name.Schema)));

    /// <summary>Whether <paramref name="change"/> may be of <paramref name="name"/>, which nothing may declare: one that is declared has its changes through a variable by its own name already.</summary>
    private bool MayName(NameChange change, ObjectName name) =>
        (change.Name is not { } its || MayBe(its, name.Name)) && (change.Schema is not { } schema || MayBe(schema, name.Schema));

    /// <summary>Whether two parts of a name may be one, by the database's collation or by some value of a SQLCMD variable in either.</summary>
    private bool MayBe(string one, string another) => SqlcmdVariableReference.MayBe(one, another, model.Names);

    /// <summary>Why a trigger may return result sets, as words; null when every statement in it is known to return none.</summary>
    private string? Returns(ModuleBody trigger, SourceSpan span, SchemaSearch within, HashSet<Visit> visited) => trigger switch
    {
        SqlBody body => Statements(body.Statements, new Binder(model, span, within), span, visited),
        EncryptedBody => "is encrypted, and the source holds a placeholder, not its text",
        ClrBody or NoBody => "is a CLR trigger, whose code is not in the project",
    };

    private string? Statements(TSqlFragment body, Binder binder, SourceSpan where, HashSet<Visit> visited)
    {
        var found = new StatementFinder();
        body.Accept(found);
        foreach (var statement in found.Statements)
        {
            var at = where.At(statement);
            if (statement is RollbackTransactionStatement or CommitTransactionStatement)
                visited.Add(new EndVisit(at, statement is RollbackTransactionStatement, refusing));
            if (Statement(statement, found.CursorQueries, binder, at, visited) is { } why)
                return why;
            if (Fires(statement, visited) is { } fires)
                return $"runs {statement.ScriptTokenStream[statement.FirstTokenIndex].Text.ToUpperInvariant()} at {at}, which {fires}";
        }

        return null;
    }

    private string? Statement(TSqlStatement statement, HashSet<SelectStatement> cursorQueries, Binder binder, SourceLocation at, HashSet<Visit> visited)
    {
        return statement switch
        {
            SelectStatement select when cursorQueries.Contains(select) || select.Into is not null
                || (select.QueryExpression is QuerySpecification { SelectElements: var elements } && elements.All(e => e is SelectSetVariable)) => null,
            SelectStatement => $"returns a result set at {at}",
            FetchCursorStatement { IntoVariables.Count: 0 } => $"returns a row with FETCH at {at}",
            FetchCursorStatement => null,
            InsertStatement insert => Write(insert.InsertSpecification, null, insert.WithCtesAndXmlNamespaces, DmlEvents.Insert, binder, at, visited)
                ?? (insert.InsertSpecification.InsertSource is ExecuteInsertSource source ? Call(source.Execute, binder, at, visited) : null),
            UpdateStatement update => Write(update.UpdateSpecification, update.UpdateSpecification.FromClause, update.WithCtesAndXmlNamespaces, DmlEvents.Update, binder, at, visited),
            DeleteStatement delete => Write(delete.DeleteSpecification, delete.DeleteSpecification.FromClause, delete.WithCtesAndXmlNamespaces, DmlEvents.Delete, binder, at, visited),
            MergeStatement merge => Write(merge.MergeSpecification, null, merge.WithCtesAndXmlNamespaces, MergeEvents(merge.MergeSpecification), binder, at, visited),
            ExecuteStatement execute => Call(execute.ExecuteSpecification, binder, at, visited),
            BeginEndBlockStatement or IfStatement or WhileStatement or TryCatchStatement
                or DeclareVariableStatement or DeclareTableVariableStatement or SetVariableStatement or PredicateSetStatement
                or PrintStatement or RaiseErrorStatement or ThrowStatement or ReturnStatement or BreakStatement or ContinueStatement
                or BeginTransactionStatement or CommitTransactionStatement or RollbackTransactionStatement or SaveTransactionStatement
                or CreateTableStatement or DropTableStatement or AlterTableStatement or CreateIndexStatement or AlterIndexStatement or DropIndexStatement
                or TruncateTableStatement
                or DeclareCursorStatement or OpenCursorStatement or CloseCursorStatement or DeallocateCursorStatement
                or GoToStatement or LabelStatement or SetRowCountStatement or ExecuteAsStatement or RevertStatement
                or WaitForStatement { WaitForOption: WaitForOption.Delay or WaitForOption.Time } => null,
            _ => $"runs {statement.ScriptTokenStream[statement.FirstTokenIndex].Text.ToUpperInvariant()} at {at}, which is not known to return no result set",
        };
    }

    /// <summary>
    /// How a statement fires a DDL trigger that may return results, as words; null when it fires none. A trigger of the database
    /// fires for what is done to the database's own objects, so one named in another database may fire triggers that aren't known.
    /// </summary>
    private string? Fires(TSqlStatement statement, HashSet<Visit> visited)
    {
        if (DdlStatements.Raised(statement) is not var (events, objects))
            return "may fire any DDL trigger, since which events it raises is not known";
        if (objects.FirstOrDefault(Binder.NamesDatabase) is { } elsewhere)
            return $"fires the DDL triggers of another database, which are not known: it names {FragmentText.OneLine(elsewhere)}";
        return Fires(events, visited);
    }

    /// <summary>
    /// How one of these events fires a DDL trigger that may return results, as words; null when none covers them, or none that does
    /// may return any.
    /// </summary>
    /// <remarks>
    /// One on the server counts as one that may, whichever of the source's databases declares it: it runs in <c>master</c>, so the
    /// names in it are not the project's, and what it does is not followed. An unqualified name in one on the database is looked for
    /// in <c>dbo</c>, whoever runs the statement (observed: An_unqualified_table_in_a_ddl_trigger_is_looked_for_in_dbo).
    /// </remarks>
    private string? Fires(DdlEvents events, HashSet<Visit> visited)
    {
        var onServer = model.Databases.Values.Prepend(model).SelectMany(d => d.DdlTriggers).FirstOrDefault(t => t.OnServer && (t.Events & events) != 0);
        if (onServer is not null)
            return $"fires the DDL trigger {onServer.Name} on the server ({onServer.Span}), which runs in master, where what it does is not followed";
        if (model.UnreadScripts.FirstOrDefault(u => u.MayCreateTriggers) is { } unread)
            return $"may fire a DDL trigger that {unread.What} at {unread.At}, which can't be read, may create for any event";
        var fires = model.DdlTriggers.Where(t => !t.OnServer && (t.Events & events) != 0).ToList();
        fires.ForEach(summaries.NotFound.Fired);
        foreach (var trigger in fires)
        {
            if (visited.Add(new TriggerVisit(new FiredTrigger(trigger.Name, trigger.Span, trigger.Body)))
                && Returns(trigger.Body, trigger.Span, SchemaSearch.Within("dbo"), visited) is { } why)
            {
                return $"fires the DDL trigger {trigger.Name} ({trigger.Span}), which {why}";
            }
        }

        return null;
    }

    private string? Write(DataModificationSpecification spec, FromClause? from, WithCtesAndXmlNamespaces? with, DmlEvents events, Binder binder, SourceLocation at, HashSet<Visit> visited)
    {
        if (spec.OutputClause is not null)
            return $"returns the rows of its OUTPUT at {at}";
        var target = DmlTarget.Of(spec.Target, from, with, model.Names);
        if (target.Unmodelled is { } unmodelled)
            return $"writes at {at} what is not followed: {unmodelled}";
        foreach (var written in target.Objects)
        {
            var resolved = binder.ResolveWritten(written);
            if (resolved.Count == 0)
                Warn(written, at, visited);
            foreach (var name in resolved)
            {
                if (Reaches(name, events, binder, at, visited, target.MayBeAlias.Contains(written)) is { } why)
                    return $"writes at {at}, which {why}";
            }
        }

        return null;
    }

    private string? Call(ExecuteSpecification execute, Binder binder, SourceLocation at, HashSet<Visit> visited)
    {
        switch (binder.BindCall(execute))
        {
            // Which of its bodies runs isn't known, and the one that isn't kept may return results.
            case ProcedureCall { Procedure: { Redefinition: { } redefinition } callee }:
                return $"calls {callee.Name} at {at}, which is not followed: {Redefinitions.Why(redefinition)}";
            case ProcedureCall { Procedure: var callee }:
                if (!visited.Add(new CallVisit(callee.Name)))
                    return null;
                return callee.Body switch
                {
                    SqlBody body => Statements(body.Statements, new Binder(model, callee.Span, SchemaSearch.Within(callee)), callee.Span, visited) is { } why ? $"calls {callee.Name} at {at}, which {why}" : null,
                    EncryptedBody => $"calls {callee.Name} at {at}, which is encrypted, and the source holds a placeholder, not its text",
                    ClrBody or NoBody => $"calls {callee.Name} at {at}, a CLR procedure",
                };
            case SystemProcedureCall:
                return null; // writes no table of the database (SystemProcedures)
            case UnknowableCall unknowable:
                return $"calls what is not followed at {at}: {unknowable.Detail}";
            default:
                return $"calls what is not followed at {at}";
        }
    }

    /// <summary>The statements a MERGE is, for triggers: one per kind of action it has (observed: Merge_fires_the_trigger_of_each_action_it_has).</summary>
    public static DmlEvents MergeEvents(MergeSpecification merge)
    {
        var events = DmlEvents.None;
        foreach (var clause in merge.ActionClauses)
        {
            events |= clause.Action switch
            {
                InsertMergeAction => DmlEvents.Insert,
                UpdateMergeAction => DmlEvents.Update,
                DeleteMergeAction => DmlEvents.Delete,
                _ => DmlEvents.Insert | DmlEvents.Update | DmlEvents.Delete,
            };
        }

        return events;
    }

    /// <summary>Every statement in a body, at any depth, and the queries that only define cursors.</summary>
    private sealed class StatementFinder : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        public HashSet<SelectStatement> CursorQueries { get; } = new(ReferenceEqualityComparer.Instance);

        public override void Visit(TSqlStatement node) => Statements.Add(node);

        public override void Visit(CursorDefinition node)
        {
            if (node.Select is not null)
                CursorQueries.Add(node.Select);
        }
    }

    /// <summary>
    /// What the walk of the triggers a write may fire has already followed, so that a cycle (a trigger writing its own table,
    /// a procedure calling itself) is followed once. Names compare as SQL Server compares them (<see cref="ObjectName"/>).
    /// </summary>
    private abstract record Visit
    {
        private protected Visit()
        {
        }
    }

    /// <summary>A name written that may be another object's than it was, whose triggers were followed.</summary>
    private sealed record ReplacedVisit(ObjectName Name, DmlEvents Events) : Visit;

    /// <summary>A synonym written through, which writes its object.</summary>
    private sealed record SynonymVisit(ObjectName Synonym, DmlEvents Events) : Visit;

    /// <summary>A table or view written as these statements, whose triggers for them were followed.</summary>
    private sealed record WriteVisit(ObjectName Target, DmlEvents Events) : Visit
    {
        /// <summary>Whether the write only may be of this object, so that one surely of it is still warned of.</summary>
        public bool MayBeAlias { get; init; }
    }

    /// <summary>A script that can't be read, whose foreign keys were followed to every table it may name.</summary>
    private sealed record KeysVisit(SourceLocation At) : Visit;

    /// <summary>A name written that the project doesn't define, whose triggers can't be seen.</summary>
    private sealed record UnseenVisit : Visit;

    /// <summary>A procedure called from a trigger's body, or from one it calls, whose statements were followed.</summary>
    private sealed record CallVisit(ObjectName Procedure) : Visit;

    /// <summary>A trigger reached, which may fire.</summary>
    private sealed record TriggerVisit(FiredTrigger Trigger) : Visit;

    /// <summary>A statement followed that ends a transaction: a <c>ROLLBACK</c>, of all of it or to a savepoint, or a <c>COMMIT</c>.</summary>
    private sealed record EndVisit(SourceLocation At, bool RollsBack, TriggerRefusal? Refused) : Visit;
}
