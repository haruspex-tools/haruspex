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
/// time, its names the caller's (<see cref="LiteralDynamicSql"/>). SQL built at run time isn't known, and is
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
    public static void Read(TSqlScript script, string file, SchemaDeclarations into, bool deployment)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(into);
        Read(script, script.Batches.SelectMany(b => b.Statements), file, into, deployment, caller: false);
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
        Read(query.Statements, query.Statements.Statements, query.Path, into, deployment: true, caller: true);
    }

    /// <param name="root">The script, or a query file's statements, walked at any depth.</param>
    /// <param name="statements">Its batches' own statements.</param>
    /// <param name="file">Its file, which every location names.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    /// <param name="deployment">Whether its own <c>CREATE TABLE</c> statements define nothing the model takes.</param>
    /// <param name="caller">
    /// Whether it runs as a user the source doesn't give, so that an object its own statements name without a schema may be one
    /// of that name in any schema, as one in a body may.
    /// </param>
    private static void Read(TSqlFragment root, IEnumerable<TSqlStatement> statements, string file, SchemaDeclarations into, bool deployment, bool caller)
    {
        List<TSqlStatement> written = [.. statements];
        var topLevel = written.ToHashSet<object>(ReferenceEqualityComparer.Instance);
        var found = new Found();
        root.Accept(found);
        SourceLocation At(TSqlFragment fragment) => SyntaxReader.Span(file, fragment).Start;

        // The tables this script defines, each with where its CREATE TABLE ends; and the module bodies, which may run at any time.
        var defined = topLevel.OfType<CreateTableStatement>().Where(_ => !deployment)
            .GroupBy(c => SyntaxReader.Name(c.SchemaObjectName))
            .ToDictionary(g => g.Key, g => g.Max(c => c.StartOffset));
        var bodies = new ModuleBodies([.. written.Where(s => s is ProcedureStatementBody or FunctionStatementBody or TriggerStatementBody)]);

        foreach (var statement in found.Statements)
        {
            switch (statement)
            {
                case AlterTableConstraintModificationStatement change:
                    ReadEnforcement(change, At(change), topLevel.Contains(change), into);
                    break;
                case BulkInsertBase bulk when !bulk.Options.Any(o => o.OptionKind == BulkInsertOptionKind.CheckConstraints):
                    Unchecked(bulk.To, At(bulk), topLevel.Contains(bulk), into);
                    break;
                case InsertStatement { InsertSpecification.Target: NamedTableReference target } insert
                    when target.TableHints.Any(h => h.HintKind == TableHintKind.IgnoreConstraints):
                    Unchecked(target.SchemaObject, At(insert), topLevel.Contains(insert), into);
                    break;
            }

            // A synonym created where it may run, though not as a batch's own statement, may stand for another target.
            if (statement is CreateSynonymStatement synonym && (deployment || !topLevel.Contains(synonym)))
                into.ConditionalSynonyms.Add(ModuleReader.Synonym(synonym, file));

            if (statement is AlterTableAlterColumnStatement masking && ChangesOnlyMask(masking) && !IsTemporary(masking.SchemaObjectName))
            {
                into.MaskChanges.Add(new MaskChange(
                    SyntaxReader.Name(masking.SchemaObjectName),
                    masking.SchemaObjectName.SchemaIdentifier is not null,
                    masking.ColumnIdentifier.Value,
                    masking.AlterTableAlterColumnOption == AlterTableAlterColumnOption.AddMaskingFunction ? masking.MaskingFunction?.Value ?? "" : null,
                    At(masking),
                    !deployment && topLevel.Contains(masking)));
            }

            ReadKeyDisables(statement, At(statement), into);
            into.KeyScans.Read(statement, file);
            var inBody = bodies.Holds(statement);
            var timing = inBody || caller ? RedefinitionTiming.AnyTime : deployment ? RedefinitionTiming.Deployment : RedefinitionTiming.AnotherScript;
            if (!DroppedBeforeItsCreate(statement, defined, bodies))
                ReadTableChange(statement, At(statement), deployment || !topLevel.Contains(statement), inBody || caller, timing, into);

            ReadNames(statement, At, inBody || caller, isRead: inBody || deployment, timing, into, take => RemadeAfter(statement, take, written, At));

            // What may make a name mean another object: in a body or a query file, which run at any time, or in a deployment script,
            // which runs after the definitions. A database script's own statements are played in its order by ScriptReader, but for what they
            // rename or move, which ReadNames records.
            if (inBody || deployment)
                NameChanges.Read(statement, At(statement), caller: inBody || caller, deployment, timing, into);
            if (deployment)
                ReadDeployedModule(statement, file, At(statement), caller && !inBody, timing, into);

            // Dynamic SQL written as literals, where the statements around it count: a batch of its own that runs at any time, whose
            // names are the caller's. A database script's own batches aren't, so neither is one they run: the stub that an install
            // script creates and then alters (IF OBJECT_ID(…) IS NULL EXEC ('CREATE PROCEDURE … AS RETURN')) stays its definition.
            if ((inBody || deployment) && LiteralDynamicSql.Batch(statement) is { } dynamic)
                Read(dynamic, dynamic.Batches.SelectMany(b => b.Statements), file, into, deployment: true, caller: inBody || caller);
        }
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
        if (isRead || LiteralDynamicSql.Batch(statement) is not { } dynamic)
            return;
        var found = new Found();
        dynamic.Accept(found);
        foreach (var inner in found.Statements)
            ReadNames(inner, at, caller: true, isRead: false, timing, into, _ => null);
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
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    private static void ReadDeployedModule(TSqlStatement statement, string file, SourceLocation at, bool caller, RedefinitionTiming timing, SchemaDeclarations into)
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
            var names = caller && module.SchemaIdentifier is null
                ? Named([.. into.Procedures.Keys, .. into.Functions.Keys, .. into.Views.Keys], name.Name, into.Names)
                : [name];
            foreach (var each in names)
                into.Deployed.TryAdd(each, new Redefinition(each, kind, at) { Timing = timing });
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
    /// written meanwhile (the constraint stays not trusted), so it restores nothing and isn't recorded. NOCHECK in dynamic SQL
    /// (EXEC of a string) is not seen.
    /// </summary>
    private static void ReadEnforcement(AlterTableConstraintModificationStatement change, SourceLocation at, bool topLevel, SchemaDeclarations into)
    {
        var validates = change.ConstraintEnforcement == ConstraintEnforcement.Check && change.ExistingRowsCheckEnforcement == ConstraintEnforcement.Check;
        if (change.ConstraintEnforcement != ConstraintEnforcement.NoCheck && !validates)
            return;
        into.Enforcement.Add(new Enforcement(
            SyntaxReader.Name(change.SchemaObjectName),
            change.SchemaObjectName.SchemaIdentifier is not null,
            validates,
            change.All ? null : [.. change.ConstraintNames.Select(n => n.Value)],
            at,
            into.Enforcement.Count,
            topLevel));
    }

    /// <summary>A load that writes rows without checking them, which leaves every check of its table as NOCHECK CONSTRAINT ALL does.</summary>
    private static void Unchecked(SchemaObjectName table, SourceLocation at, bool topLevel, SchemaDeclarations into) =>
        into.Enforcement.Add(new Enforcement(SyntaxReader.Name(table), table.SchemaIdentifier is not null, false, null, at, into.Enforcement.Count, topLevel));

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
                into.KeyDisables.Add(new KeyDisable(SyntaxReader.Name(alter.OnName), alter.OnName.SchemaIdentifier is not null, alter.All ? null : alter.Name?.Value, at));
                break;
            case AlterTableDropTableElementStatement drop:
                // DROP name, without CONSTRAINT, drops a constraint too (the keyword is optional; observed), and ScriptDom gives it no
                // type. A column, index or period is named as one.
                foreach (var element in drop.AlterTableDropTableElements.Where(e => e.TableElementType is TableElementType.Constraint or TableElementType.NotSpecified))
                    into.KeyDisables.Add(new KeyDisable(SyntaxReader.Name(drop.SchemaObjectName), drop.SchemaObjectName.SchemaIdentifier is not null, element.Name.Value, at));
                break;
            case CreateIndexStatement replace when SyntaxReader.DropsExisting(replace):
                // An index created WITH (DROP_EXISTING = ON) replaces the one of its name, unique or not, so the key that was is gone.
                into.KeyDisables.Add(new KeyDisable(SyntaxReader.Name(replace.OnName), replace.OnName.SchemaIdentifier is not null, replace.Name.Value, at));
                break;
            case DropIndexStatement dropIndex:
                foreach (var (table, index) in SyntaxReader.DroppedIndexes(dropIndex))
                    into.KeyDisables.Add(new KeyDisable(SyntaxReader.Name(table), table.SchemaIdentifier is not null, index, at));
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
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    private static void ReadTableChange(TSqlStatement statement, SourceLocation at, bool notADefinition, bool caller, RedefinitionTiming timing, SchemaDeclarations into)
    {
        switch (statement)
        {
            case AlterTableStatement alter when DropsPeriodOnly(alter) && !IsTemporary(alter.SchemaObjectName):
                var period = SyntaxReader.Name(alter.SchemaObjectName);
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
            var name = SyntaxReader.Name(table);
            into.TableChanges.TryAdd(name, new Redefinition(name, kind, at) { Timing = timing });
            if (caller && table.SchemaIdentifier is null)
                into.AnySchemaTableChanges.Add(new Redefinition(name, kind, at) { Timing = timing });
        }
    }

    /// <summary>
    /// Whether <paramref name="statement"/> is a <c>DROP TABLE</c> of tables this script creates after it, outside any module body:
    /// the drop-and-create idiom of an install script (<c>IF OBJECT_ID(…) IS NOT NULL DROP TABLE …</c> then <c>CREATE TABLE</c>).
    /// The script runs in its order, so the <c>CREATE TABLE</c> after the drop is the table that stands, as the last definition
    /// of a procedure in its script is (decision 0080); one in a body may run after it, and stays a change.
    /// </summary>
    private static bool DroppedBeforeItsCreate(TSqlStatement statement, Dictionary<ObjectName, int> defined, ModuleBodies bodies) =>
        statement is DropTableStatement drop
        && bodies.Around(drop) is null
        && drop.Objects.All(o => defined.TryGetValue(SyntaxReader.Name(o), out var created) && created > drop.StartOffset);

    /// <summary>The objects of <paramref name="objects"/> that <paramref name="name"/> may name, in any schema; <c>dbo</c>'s when none is.</summary>
    private static List<ObjectName> Named(IEnumerable<ObjectName> objects, string name, NameComparison names)
    {
        var named = objects.Where(o => NameComparison.Folds(o.Name, name) || names.May(o.Name, name)).Distinct().ToList();
        return named.Count > 0 ? named : [new ObjectName("dbo", name)];
    }

    private static bool IsTemporary(SchemaObjectName name) => name.BaseIdentifier.Value.StartsWith('#');

    /// <summary>Collects every statement a walk of the tree meets, in the order they are written.</summary>
    private sealed class Found : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        public override void Visit(TSqlStatement node) => Statements.Add(node);
    }
}
