using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// One walk over a parsed script, at any depth, for every statement that weakens what the model may claim of a table: one that
/// may disable a CHECK constraint or a key, one that may change, drop or create a table again, and one that may have a key read by a scan. It is run on every script a
/// source holds, wherever haruspex reads one: a folder's or a project's scripts, each module's text in a DACPAC, and the pre- and
/// post-deployment scripts of a project or a package. Each records only what it finds; the passes after reading
/// (<see cref="ConstraintTrust"/>, <see cref="DefinitionsInEffect"/>) settle what the model says.
/// </summary>
/// <remarks>
/// <para>
/// <b>Any depth.</b> A statement under <c>IF</c>, in a block, in <c>TRY … CATCH</c>, in a loop, or in a procedure, function or
/// trigger body may run, and whether it does isn't knowable, so it counts as one that runs. The guarded migration
/// (<c>IF COL_LENGTH(…) IS NOT NULL ALTER TABLE …</c>) and the load procedure that turns checks off are where a project meets
/// these, so a walk that stopped at a batch's own statements would claim what the engine doesn't keep.
/// </para>
/// <para>
/// <b>What changes a table.</b> An <c>ALTER TABLE</c> that can do more than tighten it (<see cref="OnlyTightens"/>), a
/// <c>DROP TABLE</c>, and a <c>CREATE TABLE</c> that isn't the table's definition: one nested in another statement, which is a
/// second definition that may run in place of the first, or any in a deployment script, which defines nothing the model takes; and a
/// <c>SELECT … INTO</c>, which makes a table the model has no definition of, wherever it is. A temporary table (<c>#t</c>) is no table of the database. A foreign key or a key that a nested statement adds is not read: it
/// only tightens, so leaving it out claims less.
/// </para>
/// <para>
/// <b>What masks a column.</b> <c>ALTER TABLE … ALTER COLUMN … ADD MASKED</c> and <c>… DROP MASKED</c> change only a column's mask,
/// so they are no change of the table; each is recorded as a <see cref="MaskChange"/>, which says which the model follows.
/// </para>
/// <para>
/// <b>A synonym created again.</b> A <c>CREATE SYNONYM</c> under <c>IF</c>, in a block or in a body, or in a deployment script,
/// moves the synonym when it runs (observed: A_synonym_created_in_a_body_stands_for_the_body_s_target), which the model's
/// definition doesn't follow (<see cref="SchemaDeclarations.ConditionalSynonyms"/>).
/// </para>
/// <para>
/// <b>Dynamic SQL written as literals.</b> An <c>EXEC (…)</c> or <c>sp_executesql</c> whose SQL is all literals, in a body, a query
/// file or a deployment script, runs a batch as visible as its own statements, which is read as one more script that runs at any
/// time, its names the caller's (<see cref="LiteralDynamicSql"/>). In a database script's own batches it is read as statements under
/// <c>IF</c> are: it may weaken a claim, and it defines nothing the model takes, so the stub that an install script creates and then alters
/// (<c>IF OBJECT_ID(…) IS NULL EXEC ('CREATE PROCEDURE … AS RETURN')</c>) stays a stub. So is what <c>sp_MSforeachtable</c> and
/// <c>sp_MSforeachdb</c> run. SQL built at run time isn't known, and is
/// assumed to keep the project's definitions true (docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md).
/// </para>
/// <para>
/// <b>What disables a check.</b> <c>ALTER TABLE … NOCHECK CONSTRAINT</c>, and a bulk load that doesn't check them: <c>BULK
/// INSERT</c> and <c>INSERT BULK</c> without <c>CHECK_CONSTRAINTS</c>, and <c>INSERT … WITH (IGNORE_CONSTRAINTS)</c>, which only
/// an <c>OPENROWSET(BULK …)</c> source allows. Each writes rows no check has seen and leaves every check of the table not trusted
/// (observed: A_bulk_load_without_check_constraints_writes_rows_no_check_has_seen), as <c>NOCHECK CONSTRAINT ALL</c> does.
/// </para>
/// </remarks>
internal static class WeakeningStatements
{
    /// <summary>Records each statement of <paramref name="script"/> that weakens a claim, wherever it is.</summary>
    /// <param name="script">The script, or a module's text.</param>
    /// <param name="file">Its file, which every location names.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    /// <param name="deployment">
    /// Whether it is a deployment script, whose own <c>CREATE TABLE</c> statements define nothing the model takes; in any other
    /// script a batch's <c>CREATE TABLE</c> is the table's definition, which <see cref="ScriptReader"/> reads.
    /// </param>
    /// <param name="counted">The batches whose <c>GO</c> gives a count other than 1; none for a script without separators.</param>
    /// <returns>What the script leaves of the keys it adds and of its definitions (<see cref="ScriptProgress.Keys"/>, <see cref="ScriptProgress.Definitions"/>).</returns>
    public static ScriptProgress Read(TSqlScript script, string file, SchemaDeclarations into, bool deployment, IReadOnlyList<CountedBatch> counted)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(into);
        return Read(script, script.Batches.SelectMany(b => b.Statements), file, into, deployment, caller: false, counted);
    }

    /// <summary>
    /// Records each statement of the application's query file <paramref name="query"/> that weakens a claim, as a deployment
    /// script's are: none of its statements defines the project, and the application may run it at any time, before or after any
    /// other code, so what it does lasts for every other (observed of a batch:
    /// A_bulk_load_without_check_constraints_writes_rows_no_check_has_seen). It runs as the application's
    /// user, whose default schema the source doesn't give, so an object it names without a schema may be one of that name in
    /// any schema. Read once every script of the project is, before the model is settled, so that the objects of a name are known.
    /// </summary>
    /// <param name="query">The query file.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    public static void ReadQuery(QueryFile query, SchemaDeclarations into)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(into);
        Read(query.Statements, query.Statements.Statements, query.Path, into, deployment: true, caller: true, []);
    }

    /// <summary>Whether a statement gives an object a definition that a transaction may take back. An <c>ALTER TABLE</c> isn't one: it leaves the table unknown, or changes its mask.</summary>
    private static bool Defines(TSqlStatement statement) => statement is ProcedureStatementBody or FunctionStatementBody or ViewStatementBody or CreateTableStatement or CreateTypeStatement
        or CreateSynonymStatement or CreateSequenceStatement or CreateXmlSchemaCollectionStatement or CreateAssemblyStatement or AlterTableAlterColumnStatement;

    /// <param name="root">The script, or a query file's statements, walked at any depth.</param>
    /// <param name="statements">Its batches' own statements.</param>
    /// <param name="file">Its file, which every location names.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    /// <param name="deployment">Whether its own <c>CREATE TABLE</c> statements define nothing the model takes.</param>
    /// <param name="caller">
    /// Whether it runs as a user the source doesn't give, so that an object its own statements name without a schema may be one
    /// of that name in any schema, as one in a body may.
    /// </param>
    /// <param name="counted">Its batches whose <c>GO</c> gives a count other than 1.</param>
    /// <param name="run">How it is run, when it is the text of dynamic SQL; null for a script itself.</param>
    /// <param name="runs">What has been met of the script that runs it, when it is dynamic SQL that isn't in a body: the session and its transactions are the same.</param>
    /// <param name="module">The kind of module whose body runs it, when it is dynamic SQL in one.</param>
    private static ScriptProgress Read(TSqlFragment root, IEnumerable<TSqlStatement> statements, string file, SchemaDeclarations into, bool deployment, bool caller, IReadOnlyList<CountedBatch> counted, DynamicRun? run = null, ScriptProgress? runs = null, ModuleKind? module = null)
    {
        List<TSqlStatement> written = [.. statements];
        var batches = written.ToHashSet<object>(ReferenceEqualityComparer.Instance);

        // The statements that define what they create, and those that certainly run, in the order written. Dynamic SQL defines nothing, and runs for certain only
        // where the statement that runs it does, in the script's database where it names no other.
        var topLevel = run is null ? batches : [];
        var found = new Found();
        root.Accept(found);
        var certain = run is null || (run.IsCertain && !found.Statements.OfType<UseStatement>().Any()) ? batches : [];
        SourceLocation At(TSqlFragment fragment) => run?.At ?? SyntaxReader.Span(file, fragment).Start;

        // The tables this script defines, each with where its CREATE TABLE ends; and the module bodies, which may run at any time.
        var defined = run?.Defined ?? topLevel.OfType<CreateTableStatement>().Where(_ => !deployment)
            .GroupBy(c => SyntaxReader.Name(c.SchemaObjectName))
            .ToEquatableMap(g => g.Key, g => g.Max(c => c.StartOffset));
        var bodies = new ModuleBodies([.. written.Where(s => s is ProcedureStatementBody or FunctionStatementBody or TriggerStatementBody)]);

        var progress = new ScriptProgress(into, root is TSqlScript { Batches: var all } ? [.. all.Select(b => b.StartOffset)] : [], batches, [.. found.Statements.Where(s => !bodies.Holds(s))], runs, counted);
        foreach (var text in found.Literals)
        {
            var names = RemovedNames.In(text.Value);
            if (names.Count > 0 && !found.Statements.Any(s => IsRead(s, text)))
                into.ModuleTransactions.AddRemoved(names, file);
        }

        // Where each change of a mask is recorded, whose transaction is known only at the end.
        List<(int Index, TSqlStatement Statement)> masked = [];

        // Where the script surely creates each module that is met, for the keys it adds before (ModuleTransactions).
        var places = new Dictionary<TSqlStatement, ModulePlace>(ReferenceEqualityComparer.Instance);
        foreach (var statement in found.Statements)
        {
            // What a procedure or a trigger does to a transaction; a function's body can do none of it.
            var holder = bodies.Holds(statement) ? bodies.Around(statement) : null;
            var around = holder is null ? module : Kind(holder);
            if (around is { } kind)
                into.ModuleTransactions.Add(kind, ModuleTransactions.Of(statement), holder is not null && places.TryGetValue(holder, out var place) ? place : null);
            else
                into.ModuleTransactions.AddOwn(ModuleTransactions.Of(statement));
            if (holder is null)
                progress.Pass(statement);
            if (Kind(statement) is { } created)
            {
                if (run is null && !deployment && progress.IsRunning && statement is CreateProcedureStatement or CreateTriggerStatement)
                    places[statement] = PlaceOf(statement, file, progress.DivertedAt);
                into.ModuleTransactions.Add(created, TransactionEffects.None, places.TryGetValue(statement, out var own) ? own : null);
            }

            into.ModuleTransactions.AddRemoved(RemovedNames.Of(statement), file);
            if (run is null && batches.Contains(statement) && statement is AlterTableAddTableElementStatement or CreateIndexStatement { Unique: true })
                progress.AddKey(statement);
            if (run is null && !deployment && holder is null && (statement is DropObjectsStatement || (batches.Contains(statement) && Defines(statement))))
                progress.AddDefinition(statement, At);

            switch (statement)
            {
                case AlterTableConstraintModificationStatement change:
                    if (run is null || change.ConstraintEnforcement == ConstraintEnforcement.NoCheck)
                        ReadEnforcement(change, At(change), certain.Contains(change), progress, into);
                    break;
                case BulkInsertBase bulk when !bulk.Options.Any(o => o.OptionKind == BulkInsertOptionKind.CheckConstraints):
                    Unchecked(bulk.To, At(bulk), certain.Contains(bulk), into);
                    break;
                case InsertStatement { InsertSpecification.Target: NamedTableReference target } insert
                    when target.TableHints.Any(h => h.HintKind == TableHintKind.IgnoreConstraints):
                    Unchecked(target.SchemaObject, At(insert), certain.Contains(insert), into);
                    break;
            }

            // A synonym created where it may run, though not as a batch's own statement, may stand for another target.
            if (statement is CreateSynonymStatement synonym && (deployment || !topLevel.Contains(synonym)))
                into.ConditionalSynonyms.Add(ModuleReader.Synonym(synonym, file));

            if (statement is AlterTableAlterColumnStatement masking && ChangesOnlyMask(masking) && !IsTemporary(masking.SchemaObjectName))
            {
                masked.Add((into.MaskChanges.Count, masking));
                into.MaskChanges.Add(new MaskChange(
                    NameOf(masking.SchemaObjectName),
                    HasSchema(masking.SchemaObjectName),
                    masking.ColumnIdentifier.Value,
                    masking.AlterTableAlterColumnOption == AlterTableAlterColumnOption.AddMaskingFunction ? masking.MaskingFunction?.Value ?? "" : null,
                    At(masking),
                    !deployment && topLevel.Contains(masking)));
            }

            ReadKeyDisables(statement, At(statement), into);
            into.KeyScans.Read(statement, file);
            if (KeyGiven(statement) is { } keyed)
                into.GivenKeys.Add(SyntaxReader.Name(keyed));
            var inBody = bodies.Holds(statement);
            var timing = inBody || caller ? RedefinitionTiming.AnyTime : deployment ? RedefinitionTiming.Deployment : RedefinitionTiming.AnotherScript;

            foreach (var needed in NeededTables.Of(statement, inBody || caller, into.Names))
                into.NeededTables.TryAdd((needed.Schema, needed.Name), new NameChange(NameSet.Objects, needed.Schema, needed.Name, true, FirstWords(statement), At(statement)) { IsNeeded = true });

            // A database script's own are read with its definitions.
            if (deployment || !topLevel.Contains(statement))
                into.CascadingKeys.AddRange(CascadingKeys.Of(statement, file, inBody || caller, into.Names).Select(k => k with { At = run?.At ?? k.At }));
            var offset = run?.Offset ?? statement.StartOffset;
            if (!DroppedBeforeItsCreate(statement, offset, defined, bodies))
            {
                // A table this script creates after a DROP TABLE through a name that may be any stands, as one it drops by its own name does.
                IReadOnlySet<ObjectName> standing = statement is DropTableStatement && !inBody ? defined.Where(d => d.Value > offset).Select(d => d.Key).ToHashSet() : [];
                ReadTableChange(statement, At(statement), deployment || !topLevel.Contains(statement), inBody || caller, standing, timing, into);
            }
            else if (statement is DropTableStatement remade)
            {
                // It stands for its own name alone: another table may be the one dropped, where a variable is part of either name.
                foreach (var table in remade.Objects.Select(NameOf))
                    into.VariableTableChanges.Add((new Redefinition(table, RedefiningStatement.DropTable, At(statement)), true, defined.Where(d => d.Value > offset).Select(d => d.Key).ToHashSet()));
            }

            // What a script's own statement runs as a string is a statement of that script, in the names it makes and takes away too.
            if (run is null || inBody || deployment)
                ReadNames(statement, At, inBody || caller, isRead: inBody || deployment, timing, into, take => RemadeAfter(statement, take, written, At));
            else
                ReadNames(statement, At, caller: true, isRead: false, timing, into, _ => null);

            // What may make a name mean another object: in a body or a query file, which run at any time, or in a deployment script,
            // which runs after the definitions. A database script's own statements are played in its order by ScriptReader, but for what they
            // rename or move, which ReadNames records.
            if (inBody || deployment)
                NameChanges.Read(statement, At(statement), caller: inBody || caller, deployment, timing, into);
            else
                into.VariableNames.AddRange(NameChanges.Of(statement, At(statement), caller, modules: true, timing));
            if (deployment || (run is not null && !inBody))
                ReadDeployedModule(statement, file, At(statement), caller && !inBody, isOwnString: !deployment, timing, into);

            // Dynamic SQL written as literals: a batch of its own. In a body or a deployment script it runs at any time, and its names are the caller's.
            var isCertain = certain.Contains(statement) && !LiteralDynamicSql.RunsElsewhere(statement);
            var after = inBody ? [] : defined;
            void ReadDynamic(TSqlScript dynamic, DynamicRun how) =>
                Read(dynamic, dynamic.Batches.SelectMany(b => b.Statements), file, into, inBody || deployment, inBody || caller, [], how, inBody ? null : progress, around);
            if (LiteralDynamicSql.Batch(statement) is { } dynamic)
                ReadDynamic(dynamic, new DynamicRun(isCertain, after, run?.At, run?.Offset));
            else if (LiteralDynamicSql.Text(statement) is { } text)
                ReadUnparsed(text, text);
            foreach (var command in ForEachCommands.Of(statement))
            {
                if (LiteralDynamicSql.Parsed(command) is { } parsed)
                    ReadDynamic(parsed, new DynamicRun(isCertain, after, At(statement), offset));
                else
                    ReadUnparsed(command, command.Replace(WrittenName.AnyTable, "", StringComparison.Ordinal));
            }

            // A string that doesn't parse, as one with a variable where no name can be, does to a transaction what its words say, and so does any module it creates.
            void ReadUnparsed(string whole, string words)
            {
                if (LiteralDynamicSql.HoldsVariable(words))
                    ReadUnread(whole, At(statement), into);
                into.ModuleTransactions.AddUnread(words, file);
                if (around is { } runner)
                    into.ModuleTransactions.Add(runner, ModuleTransactions.Said(words));
                else
                    progress.PassUnread(ModuleTransactions.Said(words));
            }
        }

        progress.End();
        foreach (var (index, masking) in masked)
        {
            if (progress.Definitions.TryGetValue(masking, out var within))
                into.MaskChanges[index] = into.MaskChanges[index] with { Within = within };
        }

        return progress;
    }

    /// <summary>
    /// Records every name a statement makes or takes away, wherever it is, a definition's own among them, and in dynamic SQL written as
    /// literals: what says whether an object may have been dropped and made again by another spelling of its name
    /// (<see cref="Replacements"/>). What a database script's own statements rename or move is recorded as a change of its name too
    /// (<see cref="SchemaDeclarations.NameChanges"/>), and of its table where it is a part of one, since no other reader of them sees it.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where a part of the script is.</param>
    /// <param name="caller">Whether a name without a schema is the caller's.</param>
    /// <param name="isRead">Whether the dynamic SQL it runs is read as a script of its own, which records its names.</param>
    /// <param name="timing">When it runs, beside the definitions; what dynamic SQL it runs does, runs then too.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    /// <param name="remade">Where the script then defines a name that the statement takes away; null when it doesn't.</param>
    private static void ReadNames(
        TSqlStatement statement, Func<TSqlFragment, SourceLocation> at, bool caller, bool isRead, RedefinitionTiming timing, SchemaDeclarations into, Func<NameChange, EquatableArray<SourceLocation>?> remade)
    {
        into.NamesWritten.AddRange(NameChanges.Of(statement, at(statement), caller, modules: true, timing));
        if (!isRead)
        {
            foreach (var move in NameChanges.Of(statement, at(statement), caller: false, modules: true, timing).Where(c => c.Move is not null))
            {
                if (!move.Appears && remade(move) is { } definitions)
                    into.SetAside.Add(new SetAside(move, definitions));
                else
                    into.NameChanges.Add(move);
            }

            NameChanges.ReadPart(statement, at(statement), caller: false, timing, into);
        }

        if (NameChanges.Renamed(statement).Contains(""))
            into.NamesNotRead.Add(at(statement));
    }

    /// <summary>
    /// Where the script defines the object whose name <paramref name="statement"/> takes away, when its first definition of the name is a
    /// <c>CREATE</c> after the statement: the old object is set aside for the new one, as <c>DROP</c> does (<see cref="DroppedBeforeItsCreate"/>).
    /// </summary>
    /// <param name="statement">The rename or the transfer, at any depth but in a body.</param>
    /// <param name="take">The name it takes away.</param>
    /// <param name="written">The script's batches' own statements, in their order.</param>
    /// <param name="at">Where a part of the script is.</param>
    private static EquatableArray<SourceLocation>? RemadeAfter(TSqlStatement statement, NameChange take, List<TSqlStatement> written, Func<TSqlFragment, SourceLocation> at)
    {
        if (take is not { Space: NameSet.Objects, Schema: { } schema, Name: { } taken })
            return null;
        var name = new ObjectName(schema, taken);
        var definitions = written.Where(s => Defined(s) is { } defined && SyntaxReader.Name(defined) == name).ToList();
        return definitions is [not (AlterViewStatement or AlterFunctionStatement or AlterProcedureStatement), ..] && definitions[0].StartOffset > statement.StartOffset
            ? [.. definitions.Select(at)]
            : null;
    }

    /// <summary>The name of the table, view, function or procedure a statement defines; null for another statement.</summary>
    private static SchemaObjectName? Defined(TSqlStatement statement) => statement switch
    {
        CreateTableStatement table => table.SchemaObjectName,
        ViewStatementBody view => view.SchemaObjectName,
        FunctionStatementBody function => function.Name,
        ProcedureStatementBody procedure => procedure.ProcedureReference.Name,
        _ => null,
    };

    /// <summary>
    /// A string that a SQLCMD variable keeps from parsing: every object it names is doubted, as an unread deployment script's are, and it may create a trigger on
    /// any where it may say so. Any other string that doesn't parse is refused by the server whole, and does nothing.
    /// </summary>
    private static void ReadUnread(string text, SourceLocation at, SchemaDeclarations into)
    {
        if (LiteralDynamicSql.NamesUnread(text) is not { } names)
            return;
        var any = names.Any(DeploymentScripts.Unnamed);
        into.UnreadDeployments.Add(new UnreadDeployment(any ? null : names, at, text) { IsString = true });
    }

    /// <summary>
    /// A deployment script's statement about a procedure, function or view: whatever it does (create, alter or drop), what the
    /// deployment leaves is not the definition the model has, which is recorded as its change (<see cref="SchemaDeclarations.Deployed"/>).
    /// A trigger it creates or alters is one more definition of it, as every definition a folder holds is. A number other than 1
    /// of a numbered procedure is passed over, as in a folder (<see cref="OtherNumber"/>).
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="file">Its file.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="caller">
    /// Whether a module or a table it names without a schema may be one of that name in any schema (<see cref="ReadQuery"/>):
    /// each of the project's is then counted.
    /// </param>
    /// <param name="isOwnString">
    /// Whether a string that a database script's own statement runs holds it, which counts where the script runs it after the module's definition. A <c>CREATE</c> alone
    /// doesn't: it makes the stub that an <c>ALTER</c> after it fills, or is refused; after a <c>DROP</c> it counts as any that makes a name does (<see cref="VariableNames"/>).
    /// </param>
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    private static void ReadDeployedModule(TSqlStatement statement, string file, SourceLocation at, bool caller, bool isOwnString, RedefinitionTiming timing, SchemaDeclarations into)
    {
        switch (statement)
        {
            case ProcedureStatementBody numbered when OtherNumber.Of(numbered, file) is { } other:
                into.OtherNumbers.Add(other);
                break;
            case ProcedureStatementBody procedure:
                Deployed(procedure.ProcedureReference.Name, procedure switch
                {
                    AlterProcedureStatement => RedefiningStatement.AlterProcedure,
                    CreateOrAlterProcedureStatement => RedefiningStatement.CreateOrAlterProcedure,
                    _ => RedefiningStatement.CreateProcedure,
                });
                break;
            case FunctionStatementBody function:
                Deployed(function.Name, function switch
                {
                    AlterFunctionStatement => RedefiningStatement.AlterFunction,
                    CreateOrAlterFunctionStatement => RedefiningStatement.CreateOrAlterFunction,
                    _ => RedefiningStatement.CreateFunction,
                });
                break;
            case ViewStatementBody view:
                Deployed(view.SchemaObjectName, view switch
                {
                    AlterViewStatement => RedefiningStatement.AlterView,
                    CreateOrAlterViewStatement => RedefiningStatement.CreateOrAlterView,
                    _ => RedefiningStatement.CreateView,
                });
                break;
            case DropProcedureStatement or DropFunctionStatement or DropViewStatement:
                var kind = statement switch
                {
                    DropProcedureStatement => RedefiningStatement.DropProcedure,
                    DropFunctionStatement => RedefiningStatement.DropFunction,
                    _ => RedefiningStatement.DropView,
                };
                foreach (var dropped in ((DropObjectsStatement)statement).Objects)
                    Deployed(dropped, kind);
                break;
            case TriggerStatementBody trigger when ModuleReader.Trigger(trigger, file) is { } dml:
                // On a table without a schema, the trigger is in the table's schema, which is the caller's.
                into.Triggers.AddRange(caller && trigger.TriggerObject.Name.SchemaIdentifier is null
                    ? Named(into.Tables.Keys, dml.Parent.Name, into.Names).Select(t => new Trigger(new ObjectName(t.Schema, dml.Name.Name), dml.Span, t, dml.InsteadOf, dml.Events, dml.Body))
                    : [dml]);
                break;
            case TriggerStatementBody trigger when ModuleReader.DdlTrigger(trigger, file) is { } ddl:
                into.DdlTriggers.Add(ddl);
                break;
        }

        void Deployed(SchemaObjectName module, RedefiningStatement kind)
        {
            var name = SyntaxReader.Name(module);
            if (isOwnString)
            {
                if (kind is not (RedefiningStatement.CreateProcedure or RedefiningStatement.CreateFunction or RedefiningStatement.CreateView))
                    into.VariableNames.Add(new Redefinition(name, kind, at), isString: true);
                return;
            }

            var names = caller && module.SchemaIdentifier is null
                ? Named([.. into.Procedures.Keys, .. into.Functions.Keys, .. into.Views.Keys], name.Name, into.Names)
                : [name];
            foreach (var each in names)
                into.Deployed.TryAdd(each, new Redefinition(each, kind, at) { Timing = timing });
            if (caller && module.SchemaIdentifier is null && WrittenName.HoldsVariable(name))
                into.Deployed.TryAdd(name with { Schema = WrittenName.AnySchema }, new Redefinition(name with { Schema = WrittenName.AnySchema }, kind, at) { Timing = timing });
        }
    }

    /// <summary>
    /// <c>ALTER TABLE</c> forms that cannot make a column nullable, change its type, or add or remove one: adding a
    /// constraint (a primary key can only add NOT NULL), checking or disabling constraints, rebuilding, switching triggers or
    /// change tracking, and turning system versioning on or off, which leaves every column as it was, hidden ones hidden
    /// (observed: Turning_system_versioning_off_changes_no_column). Ignoring them can only leave a column more nullable than it is.
    /// Disabling a CHECK constraint does matter to what values a column holds; that is recorded on the constraint
    /// (<see cref="ConstraintTrust"/>), not as a redefinition of the table. A primary key or unique constraint added this way
    /// is read (<see cref="AddedKey"/>); a CHECK is not, which only claims less.
    /// </summary>
    public static bool OnlyTightens(AlterTableStatement statement) => statement switch
    {
        AlterTableAddTableElementStatement add => add.Definition.ColumnDefinitions.Count == 0,
        AlterTableConstraintModificationStatement or AlterTableRebuildStatement or AlterTableTriggerModificationStatement
            or AlterTableChangeTrackingModificationStatement => true,
        AlterTableSetStatement set => set.Options.All(o => o is SystemVersioningTableOption),
        _ => false,
    };

    /// <summary>
    /// <c>ALTER TABLE … ALTER COLUMN … ADD MASKED WITH (…)</c> or <c>… DROP MASKED</c>, which change only the column's mask, not its
    /// type or whether it may be null (observed: A_mask_added_or_dropped_later_changes_the_column_s_mask_alone): recorded as a
    /// <see cref="MaskChange"/>, which the pass after reading applies, not as a change of the table.
    /// </summary>
    private static bool ChangesOnlyMask(AlterTableStatement statement) =>
        statement is AlterTableAlterColumnStatement { DataType: null, AlterTableAlterColumnOption: AlterTableAlterColumnOption.AddMaskingFunction or AlterTableAlterColumnOption.DropMaskingFunction };

    /// <summary>
    /// <c>ALTER TABLE … DROP PERIOD FOR SYSTEM_TIME</c>, and nothing else: it keeps each column's type and nullability, and makes a
    /// hidden period column visible (observed: Dropping_a_period_shows_its_hidden_columns_and_keeps_their_types), so it changes
    /// what <c>SELECT *</c> gives only of a table with a hidden column, which the pass after reading decides
    /// (<see cref="SchemaDeclarations.PeriodDrops"/>).
    /// </summary>
    private static bool DropsPeriodOnly(AlterTableStatement statement) =>
        statement is AlterTableDropTableElementStatement drop && drop.AlterTableDropTableElements.All(e => e.TableElementType == TableElementType.Period);

    /// <summary>
    /// A NOCHECK CONSTRAINT or WITH CHECK CHECK CONSTRAINT. A plain CHECK CONSTRAINT enables without validating, leaving the rows
    /// written meanwhile (the constraint stays not trusted), so it restores nothing and isn't recorded.
    /// </summary>
    private static void ReadEnforcement(AlterTableConstraintModificationStatement change, SourceLocation at, bool topLevel, ScriptProgress progress, SchemaDeclarations into)
    {
        var validates = change.ConstraintEnforcement == ConstraintEnforcement.Check && change.ExistingRowsCheckEnforcement == ConstraintEnforcement.Check;
        if (change.ConstraintEnforcement != ConstraintEnforcement.NoCheck && !validates)
            return;
        var enforcement = new Enforcement(
            NameOf(change.SchemaObjectName),
            HasSchema(change.SchemaObjectName),
            validates,
            change.All ? null : [.. change.ConstraintNames.Select(n => n.Value)],
            at,
            into.Enforcement.Count,
            topLevel,
            change.SchemaObjectName.DatabaseIdentifier?.Value);
        if (validates)
            progress.Validate(enforcement);
        else
            into.Enforcement.Add(enforcement);
    }

    /// <summary>A load that writes rows without checking them, which leaves every check of its table as NOCHECK CONSTRAINT ALL does.</summary>
    private static void Unchecked(SchemaObjectName table, SourceLocation at, bool topLevel, SchemaDeclarations into) =>
        into.Enforcement.Add(new Enforcement(NameOf(table), HasSchema(table), false, null, at, into.Enforcement.Count, topLevel, table.DatabaseIdentifier?.Value));

    /// <summary>The table a statement gives a unique key: <c>ALTER TABLE … ADD</c> of one, or <c>CREATE UNIQUE INDEX</c>; null for any other, a filtered index among them, which no foreign key may reference (1776).</summary>
    private static SchemaObjectName? KeyGiven(TSqlStatement statement) => statement switch
    {
        AlterTableAddTableElementStatement { Definition: { } added } alter when added.TableConstraints.Concat(added.ColumnDefinitions.SelectMany(c => c.Constraints)).OfType<UniqueConstraintDefinition>().Any() => alter.SchemaObjectName,
        CreateIndexStatement { Unique: true, FilterPredicate: null } index => index.OnName,
        _ => null,
    };

    /// <summary>
    /// A statement that may stop a key being enforced (<see cref="KeyDisable"/>): <c>ALTER INDEX … DISABLE</c>, <c>ALTER TABLE …
    /// DROP CONSTRAINT</c>, <c>DROP INDEX</c> and <c>CREATE INDEX … WITH (DROP_EXISTING = ON)</c>. A disabled key enforces nothing
    /// and a dropped one is gone, so rows written meanwhile may share a key.
    /// </summary>
    private static void ReadKeyDisables(TSqlStatement statement, SourceLocation at, SchemaDeclarations into)
    {
        switch (statement)
        {
            case AlterIndexStatement { AlterIndexType: AlterIndexType.Disable } alter:
                into.KeyDisables.Add(new KeyDisable(NameOf(alter.OnName), HasSchema(alter.OnName), alter.All ? null : alter.Name?.Value, at));
                break;
            case AlterTableDropTableElementStatement drop:
                // DROP name, without CONSTRAINT, drops a constraint too (the keyword is optional; observed), and ScriptDom gives it no
                // type. A column, index or period is named as one.
                foreach (var element in drop.AlterTableDropTableElements.Where(e => e.TableElementType is TableElementType.Constraint or TableElementType.NotSpecified))
                    into.KeyDisables.Add(new KeyDisable(NameOf(drop.SchemaObjectName), HasSchema(drop.SchemaObjectName), element.Name.Value, at));
                break;
            case CreateIndexStatement replace when SyntaxReader.DropsExisting(replace):
                // An index created WITH (DROP_EXISTING = ON) replaces the one of its name, unique or not, so the key that was is gone.
                into.KeyDisables.Add(new KeyDisable(NameOf(replace.OnName), HasSchema(replace.OnName), replace.Name.Value, at));
                break;
            case DropIndexStatement dropIndex:
                foreach (var (table, index) in SyntaxReader.DroppedIndexes(dropIndex))
                    into.KeyDisables.Add(new KeyDisable(NameOf(table), HasSchema(table), index, at));
                break;
        }
    }

    /// <summary>
    /// A statement that changes a table in a way the model doesn't apply, recorded as the table's first change. A
    /// <c>CREATE TABLE</c> counts only when it is not the table's definition (<paramref name="notADefinition"/>).
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="notADefinition">Whether a <c>CREATE TABLE</c> here is not the table's definition.</param>
    /// <param name="caller">
    /// Whether it is in a body, where a table written without a schema is the executing user's default schema's, so that it may be a
    /// table of that name in any schema (<see cref="SchemaDeclarations.AnySchemaTableChanges"/>).
    /// </param>
    /// <param name="standing">The tables that stand whatever it does, since this script creates them after it.</param>
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    private static void ReadTableChange(TSqlStatement statement, SourceLocation at, bool notADefinition, bool caller, IReadOnlySet<ObjectName> standing, RedefinitionTiming timing, SchemaDeclarations into)
    {
        switch (statement)
        {
            case AlterTableStatement alter when DropsPeriodOnly(alter) && !IsTemporary(alter.SchemaObjectName):
                var period = NameOf(alter.SchemaObjectName);
                into.PeriodDrops.Add(new Redefinition(period, RedefiningStatement.AlterTable, at) { Timing = timing });
                break;
            case AlterTableStatement alter when !OnlyTightens(alter) && !ChangesOnlyMask(alter) && !IsTemporary(alter.SchemaObjectName):
                Change(alter.SchemaObjectName, RedefiningStatement.AlterTable);
                break;
            case DropTableStatement drop:
                foreach (var table in drop.Objects.Where(o => !IsTemporary(o)))
                    Change(table, RedefiningStatement.DropTable);
                break;
            case CreateTableStatement create when notADefinition && !IsTemporary(create.SchemaObjectName):
                Change(create.SchemaObjectName, RedefiningStatement.CreateTable);
                break;
            case SelectStatement { Into: { } made } when !IsTemporary(made):
                Change(made, RedefiningStatement.SelectInto);
                break;
        }

        void Change(SchemaObjectName table, RedefiningStatement kind)
        {
            var name = NameOf(table);
            into.TableChanges.TryAdd(name, new Redefinition(name, kind, at) { Timing = timing });
            if (caller && !HasSchema(table))
                into.AnySchemaTableChanges.Add(new Redefinition(name, kind, at) { Timing = timing });
            if (WrittenName.HoldsVariable(name))
                into.VariableTableChanges.Add((new Redefinition(name, kind, at) { Timing = timing }, !caller || HasSchema(table), standing));
        }
    }

    /// <summary>
    /// Whether <paramref name="statement"/> is a <c>DROP TABLE</c> of tables this script creates after it, outside any module body:
    /// the drop-and-create idiom of an install script (<c>IF OBJECT_ID(…) IS NOT NULL DROP TABLE …</c> then <c>CREATE TABLE</c>).
    /// The script runs in its order, so the <c>CREATE TABLE</c> after the drop is the table that stands, as the last definition
    /// of a procedure in its script is (decision 0080); one in a body may run after it, and stays a change.
    /// </summary>
    private static bool DroppedBeforeItsCreate(TSqlStatement statement, int offset, EquatableMap<ObjectName, int> defined, ModuleBodies bodies) =>
        statement is DropTableStatement drop
        && bodies.Around(drop) is null
        && drop.Objects.All(o => defined.TryGetValue(SyntaxReader.Name(o), out var created) && created > offset);

    /// <summary>Whether a string is in a statement that runs it as SQL that is read, so that its statements answer for it.</summary>
    private static bool IsRead(TSqlStatement statement, StringLiteral text) =>
        statement is ExecuteStatement && statement.StartOffset <= text.StartOffset && text.StartOffset < statement.StartOffset + statement.FragmentLength && LiteralDynamicSql.Batch(statement) is not null;

    private static ModulePlace PlaceOf(TSqlStatement module, string file, int divertedAt) => module switch
    {
        CreateTriggerStatement { TriggerObject: { TriggerScope: TriggerScope.Normal, Name: var table } } trigger => new(file, trigger.StartOffset, RemovedNames.Written(trigger.Name), RemovedNames.Written(table), divertedAt),
        CreateTriggerStatement trigger => new(file, trigger.StartOffset, RemovedNames.Written(trigger.Name), null, divertedAt),
        _ => new(file, module.StartOffset, RemovedNames.Written(((ProcedureStatementBody)module).ProcedureReference.Name), null, divertedAt),
    };

    /// <summary>The kind of module that a statement defines; null for a function, whose body does nothing to a transaction, and for any other statement.</summary>
    private static ModuleKind? Kind(TSqlStatement? definition) => definition switch
    {
        ProcedureStatementBody => ModuleKind.Procedure,
        TriggerStatementBody { TriggerObject.TriggerScope: TriggerScope.Normal } => ModuleKind.TableTrigger,
        TriggerStatementBody => ModuleKind.DatabaseTrigger,
        _ => null,
    };

    /// <summary>The objects of <paramref name="objects"/> that <paramref name="name"/> may name, in any schema; <c>dbo</c>'s when none is.</summary>
    private static List<ObjectName> Named(IEnumerable<ObjectName> objects, string name, NameComparison names)
    {
        var named = objects.Where(o => NameComparison.Folds(o.Name, name) || names.May(o.Name, name)).Distinct().ToList();
        return named.Count > 0 ? named : [new ObjectName("dbo", name)];
    }

    /// <summary>What a statement that needs a table is, as T-SQL writes it, in capitals.</summary>
    private static string FirstWords(TSqlStatement statement) => statement switch
    {
        CreateTableStatement => "CREATE TABLE",
        AlterTableStatement => "ALTER TABLE",
        AlterTriggerStatement => "ALTER TRIGGER",
        CreateOrAlterTriggerStatement => "CREATE OR ALTER TRIGGER",
        TriggerStatementBody => "CREATE TRIGGER",
        AlterViewStatement => "ALTER VIEW",
        CreateOrAlterViewStatement => "CREATE OR ALTER VIEW",
        ViewStatementBody => "CREATE VIEW",
        AlterFunctionStatement => "ALTER FUNCTION",
        CreateOrAlterFunctionStatement => "CREATE OR ALTER FUNCTION",
        FunctionStatementBody => "CREATE FUNCTION",
        _ => "CREATE INDEX",
    };

    /// <summary>The table a statement names; in <c>dbo</c> when it is named without a schema, or with none between its dots (<c>stock..bin</c>).</summary>
    private static ObjectName NameOf(SchemaObjectName table) => HasSchema(table) ? SyntaxReader.Name(table) : new ObjectName("dbo", table.BaseIdentifier.Value);

    private static bool HasSchema(SchemaObjectName name) => name.SchemaIdentifier is { Value.Length: > 0 };

    private static bool IsTemporary(SchemaObjectName name) => name.BaseIdentifier.Value.StartsWith('#');

    /// <summary>How dynamic SQL is run.</summary>
    /// <param name="IsCertain">Whether it runs for certain, in its script's order: a batch's own statement runs it.</param>
    /// <param name="Defined">The tables the script that runs it defines, each with where; none where a body runs it, which may be after them all.</param>
    /// <param name="At">Where to say everything in it is, when its text isn't the file's; null when its text is.</param>
    /// <param name="Offset">Where in the script it is run, with <paramref name="At"/>.</param>
    private sealed record DynamicRun(bool IsCertain, EquatableMap<ObjectName, int> Defined, SourceLocation? At, int? Offset);

    /// <summary>Collects every statement a walk of the tree meets, in the order they are written.</summary>
    private sealed class Found : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        /// <summary>The strings, any of which SQL that is built when the script runs may hold.</summary>
        public List<StringLiteral> Literals { get; } = [];

        public override void Visit(TSqlStatement node) => Statements.Add(node);

        public override void Visit(StringLiteral node) => Literals.Add(node);
    }
}
