using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Reads the names of a fragment for <see cref="WrittenNames"/>. The rows of <see cref="StatementAccess"/> read those a statement or a source has itself; the rules
/// here read those of its parts, wherever they are: a function's call, a type, a sequence, a cursor. ScriptDom keeps most names in one of two types, and each of
/// these the visitor meets that no rule has taken (<see cref="Claim"/>) is <see cref="UnfollowedReason.NameNotHandled"/>. The rest, in plain identifiers and
/// strings, are held by a test to a list that says of each property who reads it or why it names no object (<c>tests/coverage/names.txt</c>).
/// </summary>
internal sealed partial class WrittenNamesFinder(
    TSqlFragment fragment, NameResolver resolver, DatabaseModel model, NamePlace place, IReadOnlyDictionary<Type, AccessRow> rows, IReadOnlySet<string>? before = null)
    : ScopedFinder(model, place.Search, TableVariables(fragment))
{
    private readonly List<WrittenName> names = [];
    private readonly List<UnfollowedUse> unfollowed = [];
    private readonly OwnNames own = new(fragment, before);
    private readonly HashSet<TSqlFragment> claimed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TableReference> targets = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TableReference> whole = new(ReferenceEqualityComparer.Instance);
    private readonly List<(int Name, TableReference Source)> ofSources = [];
    private readonly HashSet<FunctionCall> mutators = new(ReferenceEqualityComparer.Instance);
    private readonly List<(MultiPartIdentifier Name, TSqlFragment? Holder, TSqlStatement? Statement)> met = [];
    private readonly List<TSqlFragment> visited = [];
    private readonly List<TSqlStatement> statements = [];
    private WithCtesAndXmlNamespaces? with;

    /// <summary>What was found, once the fragment has been visited.</summary>
    public WrittenNames Result()
    {
        foreach (var (name, holder, statement) in met.Where(m => !claimed.Contains(m.Name)))
            unfollowed.Add(new UnfollowedUse(UnfollowedReason.NameNotHandled, holder?.GetType().Name ?? name.GetType().Name, place.Source.At(name), At(statement, name)));

        // A star may take a source's columns after the source was read: that of an outer query, in a subquery.
        foreach (var (name, _) in ofSources.Where(s => whole.Contains(s.Source)))
            names[name] = names[name] with { AllColumns = true };
        OtherStrings();
        return new WrittenNames([.. names], [.. unfollowed]) { Texts = [.. texts], Bound = [.. bound] };
    }

    /// <summary>Whether <paramref name="node"/>, which is no plain identifier or literal, has been visited.</summary>
    /// <param name="node">The node.</param>
    internal bool HasMet(TSqlFragment node) => visited.Exists(v => ReferenceEquals(v, node)) || met.Exists(m => ReferenceEquals(m.Name, node));

    // ---- What every node gives ----

    public override void Visit(TSqlFragment node)
    {
        if (node is MultiPartIdentifier name)
            met.Add((name, Holding(visited, name), StatementOf(name)));
        else if (node is StringLiteral literal)
            strings.Add(literal);
        else if (node is not (Identifier or Literal))
            visited.Add(node);
    }

    protected override void Entering(StatementWithCtesAndXmlNamespaces statement)
    {
        // Its CTEs come before it, and are its own.
        statements.Add(statement);
        with = statement.WithCtesAndXmlNamespaces;
    }

    public override void Visit(TSqlStatement node)
    {
        Enter(node);
        Row(node);
    }

    private void Enter(TSqlStatement node)
    {
        if (statements.Count == 0 || !ReferenceEquals(statements[^1], node))
            statements.Add(node);
    }

    public override void Visit(TableReference node) => Row(node);

    private void Row(TSqlFragment node)
    {
        if (!rows.TryGetValue(node.GetType(), out var row))
            Unfollowed(UnfollowedReason.StatementNotHandled, node.GetType().Name, node);
        else
            row.Read?.Invoke(this, node);
    }

    // ---- What a row reads ----

    /// <summary>An object's name.</summary>
    /// <param name="name">The name; nothing is read where it is null.</param>
    /// <param name="use">What is done to it.</param>
    /// <param name="operations">For a write, what it does.</param>
    /// <param name="how">The statement, where the operations don't say.</param>
    /// <param name="makes">Whether the statement makes it.</param>
    /// <param name="allColumns">Whether it depends on the whole list of columns.</param>
    /// <param name="mayBeOfAnotherKind">Whether it may be of a kind the model doesn't hold.</param>
    /// <param name="ofCaller">Whether it is looked for as the caller's whatever the statement.</param>
    /// <param name="isSure">Whether the statement surely does this to it.</param>
    public void Object(
        SchemaObjectName? name, NameUse use, WriteOperations operations = WriteOperations.None, string? how = null, bool makes = false, bool allColumns = false,
        bool mayBeOfAnotherKind = false, bool ofCaller = false, bool isSure = true)
    {
        if (name is null)
            return;
        Claim(name);
        if (Parts(name) is not { } parts)
        {
            Unfollowed(UnfollowedReason.NameNotHandled, name.GetType().Name, name);
            return;
        }

        var meaning = Meaning(parts, name, mayBeOfAnotherKind, ofCaller);
        if (use is NameUse.Reads or NameUse.Executes || (operations & (WriteOperations.Insert | WriteOperations.Update | WriteOperations.Delete)) != 0)
            meaning = Used(parts, meaning);
        Add(parts, name, use, operations, meaning, how, makes, allColumns, isSure);
    }

    /// <summary>An object whose definition the statement changes.</summary>
    /// <param name="name">The name.</param>
    /// <param name="makes">Whether the statement makes it.</param>
    /// <param name="mayBeOfAnotherKind">Whether it may be of a kind the model doesn't hold.</param>
    public void Define(SchemaObjectName? name, bool makes = false, bool mayBeOfAnotherKind = false) =>
        Object(name, NameUse.Writes, WriteOperations.Define, makes: makes, mayBeOfAnotherKind: mayBeOfAnotherKind);

    /// <summary>Each object of a list.</summary>
    /// <param name="objects">The names.</param>
    /// <param name="use">What is done to them.</param>
    /// <param name="operations">For a write, what it does.</param>
    /// <param name="mayBeOfAnotherKind">Whether they may be of a kind the model doesn't hold.</param>
    public void Each(IEnumerable<SchemaObjectName> objects, NameUse use, WriteOperations operations = WriteOperations.None, bool mayBeOfAnotherKind = false)
    {
        foreach (var name in objects)
            Object(name, use, operations, mayBeOfAnotherKind: mayBeOfAnotherKind);
    }

    /// <summary>The table before a column's name: <c>dbo.hive</c> in <c>dbo.hive.notes</c>.</summary>
    /// <param name="column">The column.</param>
    /// <param name="use">What is done to the table.</param>
    /// <param name="operations">For a write, what it does.</param>
    /// <param name="how">The statement, where the operations don't say.</param>
    public void ObjectOfColumn(ColumnReferenceExpression? column, NameUse use, WriteOperations operations = WriteOperations.None, string? how = null)
    {
        if (column?.MultiPartIdentifier is not { Identifiers: { } written } name)
            return;
        if (Parts([.. written.SkipLast(1).Select(i => i.Value)]) is { } parts)
            Add(parts, name, use, operations, Meaning(parts, name), how);
        else
            Unfollowed(UnfollowedReason.NameNotHandled, nameof(ColumnReferenceExpression), name);
    }

    /// <summary>The table of each column of a list.</summary>
    /// <param name="columns">The columns.</param>
    public void EachOfColumns(IEnumerable<ColumnReferenceExpression> columns)
    {
        foreach (var column in columns)
            ObjectOfColumn(column, NameUse.References);
    }

    /// <summary>A type's name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="use">What is done to it.</param>
    /// <param name="makes">Whether the statement makes it.</param>
    /// <param name="mayRun">Whether it makes or reads a value of the type (<see cref="WrittenName.MayRun"/>).</param>
    public void Type(SchemaObjectName? name, NameUse use, bool makes = false, bool mayRun = false)
    {
        if (name is null)
            return;
        Claim(name);
        if (Parts(name) is not { } parts)
            Unfollowed(UnfollowedReason.NameNotHandled, name.GetType().Name, name);
        else if (makes || !IsSystemType(parts))
            Add(parts, name, use, Defines(use), resolver.Type(parts, SearchAt(name)), makes: makes, mayRun: mayRun);
    }

    /// <summary>An XML schema collection's name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="use">What is done to it.</param>
    /// <param name="makes">Whether the statement makes it.</param>
    public void XmlSchemaCollection(SchemaObjectName? name, NameUse use, bool makes = false)
    {
        if (name is null)
            return;
        Claim(name);
        if (Parts(name) is not { } parts)
            Unfollowed(UnfollowedReason.NameNotHandled, name.GetType().Name, name);
        else if (parts.Schema is not { } schema || !SystemViews.IsSystemSchema(schema, Model.Names))
            Add(parts, name, use, Defines(use), resolver.XmlSchemaCollection(parts, SearchAt(name)), makes: makes);
    }

    /// <summary>An assembly's name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="use">What is done to it.</param>
    /// <param name="makes">Whether the statement makes it.</param>
    public void Assembly(Identifier? name, NameUse use, bool makes = false)
    {
        if (name is { Value: { Length: > 0 } one })
            Add(new NameParts(null, null, null, one), name, use, Defines(use), resolver.Assembly(one), makes: makes);
    }

    /// <summary>An assembly's name, as <c>DROP ASSEMBLY</c> has it.</summary>
    /// <param name="name">The name.</param>
    /// <param name="use">What is done to it.</param>
    public void Assembly(SchemaObjectName name, NameUse use)
    {
        Claim(name);
        Assembly(name.BaseIdentifier, use);
    }

    /// <summary>A source that is an object's name.</summary>
    /// <param name="source">The source.</param>
    public void Source(NamedTableReference source)
    {
        // What a write is aimed at, the write reads: it may be an alias or a CTE.
        if (targets.Contains(source))
            return;
        var name = source.SchemaObject;
        var isSure = true;
        if (Parts(name) is { Server: null, Database: null, Schema: null, Name: var one } && !OnlyOnePart(name))
        {
            var ctes = Ctes.Select(c => Model.Names.Compare(c, one)).ToList();
            if (ctes.Contains(NameMatch.Same))
            {
                Claim(name);
                return;
            }

            // A CTE named through a variable may be it. Neither that nor the trigger's own rows is an object.
            var isNoCte = !ctes.Contains(NameMatch.Unsure);
            isSure = isNoCte && !Ctes.Any(NameResolver.IsOpen);
            if (place.InDmlTrigger && isNoCte && (NameComparison.Folds(one, "inserted") || NameComparison.Folds(one, "deleted")))
            {
                Claim(name);
                Add(new NameParts(null, null, null, one), name, NameUse.Reads, WriteOperations.None, new NameMeaning(MeaningKind.ChangedRows) { IsSure = true });
                ofSources.Add((names.Count - 1, source));
                return;
            }
        }

        var before = names.Count;
        Object(name, NameUse.Reads, isSure: isSure);
        if (source.TemporalClause is not null && names.Count > before)
            names[^1] = names[^1] with { IsOverTime = true };
        if (names.Count > before)
            ofSources.Add((before, source));
    }

    /// <summary>A function called as a source.</summary>
    /// <param name="call">The call.</param>
    public void Source(SchemaObjectFunctionTableReference call)
    {
        var name = call.SchemaObject;
        if (IsNodes(call))
        {
            Claim(name);
            return;
        }

        if (Parts(name) is not { } parts)
        {
            Object(name, NameUse.Executes);
            return;
        }

        var meaning = Used(parts, Meaning(parts, name));

        // A built-in rowset function's name that the project's object answers to is settled already (OwnRowsetFunctions), and a write's direct target is never SQL Server's own.
        var isProjects = name is RowsetName || (targets.Contains(call) && BuiltInFunctions.Named(parts.Name, FunctionForm.Rowset) is { } function && RowsetFunctions.LevelOf(function) is not null);
        var isSystems = !isProjects && parts is { Server: null, Database: null }
            && (parts.Schema is { } schema ? SystemViews.IsSystemSchema(schema, Model.Names) : NamingFunctions.IsListed(parts.Name) || IsServersFunction(parts));
        if (isSystems)
        {
            BuiltIn(name.BaseIdentifier, call.Parameters);

            // Without a schema, one the project defines may be what is called.
            if (parts.Schema is null && meaning.Kind != MeaningKind.Defined && NamingFunctions.IsListed(parts.Name))
            {
                Claim(name);
                return;
            }
        }

        ofSources.Add((names.Count, call));
        Object(name, NameUse.Executes, isSure: name is not RowsetName { Unsettled: not null } && (!isSystems || parts.Schema is not null));
        Elsewhere(parts, name);
    }

    /// <summary>
    /// A call that the parser reads as a built-in rowset function's. Below the compatibility level that has it, the server runs whatever has the name; one that the project has is an ordinary
    /// call by now (<see cref="OwnRowsetFunctions"/>), so what runs here isn't in the project.
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="function">The function's name, where the parser keeps it.</param>
    public void Source(TableReference call, Identifier? function)
    {
        // Where nothing says the level of another database that a string is run in, either may run.
        if (OwnRowsetFunctions.Called(call) is not { } builtIn || !(Running?.CompatibilityLevel < RowsetFunctions.LevelOf(builtIn) || (database is not null && Running?.CompatibilityLevel is null)))
        {
            BuiltIn(function, call is GlobalFunctionTableReference { Parameters: var arguments } ? arguments : null);
            return;
        }

        var parts = new NameParts(null, null, null, OwnRowsetFunctions.Written(call));
        ofSources.Add((names.Count, call));
        Add(parts, call, NameUse.Executes, WriteOperations.None, Meaning(parts, call), isSure: Running?.CompatibilityLevel is not null);
    }

    /// <summary>One of the server's own functions, which may take a name or SQL in a string.</summary>
    /// <param name="function">Its name, without a schema.</param>
    /// <param name="given">Its arguments; null where the parser doesn't keep them.</param>
    public void BuiltIn(Identifier? function, IEnumerable<ScalarExpression>? given)
    {
        if (function is { Value: var name } && NamingFunctions.MayName(name) && !(given is not null && NamingFunctions.ArgumentOf(name) is { } argument && ReadFunction(argument, [.. given])))
            Unfollowed(UnfollowedReason.FunctionTakesName, name, function);
    }

    /// <summary>The aggregate of a <c>PIVOT</c>, the server's or the project's.</summary>
    /// <param name="name">Its name.</param>
    public void Aggregate(MultiPartIdentifier? name)
    {
        if (name is null)
            return;
        Claim(name);
        if (name.Identifiers.Count == 1)
            BuiltIn(name.Identifiers[0], null);
        else if (Parts([.. name.Identifiers.Select(i => i.Value)]) is { } parts)
            Call(parts, name);
        else
            Unfollowed(UnfollowedReason.NameNotHandled, nameof(PivotedTableReference), name);
    }

    /// <summary>A value that a cursor's name gives: <c>SET @c = c</c>, which ScriptDom reads as a column.</summary>
    /// <param name="value">The value.</param>
    public void CursorValue(ScalarExpression? value)
    {
        if (value is ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [var only] })
            Cursor(only, isGlobal: false, only);
    }

    /// <summary>A cursor's declaration.</summary>
    /// <param name="cursor">The statement.</param>
    public void DeclaredCursor(DeclareCursorStatement cursor)
    {
        if (cursor.Name is { Value: var name })
            Add(new NameParts(null, null, null, name), cursor.Name, NameUse.Writes, WriteOperations.Define, new NameMeaning(MeaningKind.Cursor) { IsOwn = true, Cursor = OwnNames.ScopeOf(cursor.CursorDefinition) }, makes: true);
    }

    /// <summary>The triggers a table's statement names, or each one on it.</summary>
    /// <param name="table">The table.</param>
    /// <param name="qualified">The triggers' names, with a schema or without.</param>
    /// <param name="plain">The triggers' names in the table's own schema.</param>
    /// <param name="all">Whether it says <c>ALL</c>.</param>
    public void Triggers(SchemaObjectName? table, IEnumerable<SchemaObjectName> qualified, IEnumerable<Identifier> plain, bool all)
    {
        Define(table);
        Each(qualified, NameUse.Writes, WriteOperations.Define);
        var on = table is null ? null : Parts(table);

        // A trigger is always in its table's schema.
        foreach (var trigger in plain)
        {
            var parts = new NameParts(on?.Server, on?.Database, on?.Schema, trigger.Value);
            Add(parts, trigger, NameUse.Writes, WriteOperations.Define, Meaning(parts, trigger));
        }

        if (!all || table is null || on is null)
            return;
        var meant = Meaning(on, table);
        List<SchemaObject> each = [.. Model.Triggers.Concat(Model.TriggersThroughVariable).Where(t => meant.Objects.Any(o => Model.Names.Compare(o.Name.Schema, t.Parent.Schema) != NameMatch.Different && Model.Names.Compare(o.Name.Name, t.Parent.Name) != NameMatch.Different))];
        if (each.Count > 0 && database is null)
            names.Add(new WrittenName(new NameParts(null, null, null, "ALL"), NameUse.Writes, WriteOperations.Define, new NameMeaning(MeaningKind.Defined) { Objects = [.. each], IsSure = meant.IsSure }, place.Source.At(table), At(StatementOf(table), table)));
    }

    /// <summary><c>ENABLE TRIGGER</c> and <c>DISABLE TRIGGER</c>, on a table, the database or the server.</summary>
    /// <param name="statement">The statement.</param>
    public void Triggers(EnableDisableTriggerStatement statement)
    {
        if (statement.TriggerObject is { TriggerScope: TriggerScope.Normal, Name: var table })
        {
            Triggers(table, statement.TriggerNames, [], statement.All);
            return;
        }

        var onServer = statement.TriggerObject?.TriggerScope == TriggerScope.AllServer;
        foreach (var name in statement.TriggerNames)
            DdlTrigger(name, onServer);
        if (!statement.All || database is not null)
            return;
        foreach (var trigger in Model.DdlTriggers.Where(t => t.OnServer == onServer))
            names.Add(new WrittenName(new NameParts(null, null, null, "ALL"), NameUse.Writes, WriteOperations.Define, resolver.DdlTrigger(trigger.Name, onServer), place.Source.At(statement), place.Source.At(statement)));
    }

    /// <summary><c>DROP TRIGGER</c>, on a table, the database or the server.</summary>
    /// <param name="statement">The statement.</param>
    public void DroppedTriggers(DropTriggerStatement statement)
    {
        if (statement.TriggerScope == TriggerScope.Normal)
        {
            Each(statement.Objects, NameUse.Writes, WriteOperations.Define);
            return;
        }

        foreach (var name in statement.Objects)
            DdlTrigger(name, statement.TriggerScope == TriggerScope.AllServer);
    }

    /// <summary><c>ALTER SCHEMA … TRANSFER</c>: what it moves, and the name that then has it.</summary>
    /// <param name="statement">The statement.</param>
    public void Moved(AlterSchemaStatement statement)
    {
        var name = statement.ObjectName;
        switch (statement.ObjectKind)
        {
            case SecurityObjectKind.Type:
                Type(name, NameUse.Writes);
                break;
            case SecurityObjectKind.XmlSchemaCollection:
                XmlSchemaCollection(name, NameUse.Writes);
                break;
            default:
                Define(name, mayBeOfAnotherKind: true);
                break;
        }

        if (statement.Name is not { Value: var schema } || name?.BaseIdentifier is not { Value: var one })
            return;
        var parts = new NameParts(null, null, schema, one);
        var meaning = statement.ObjectKind switch
        {
            SecurityObjectKind.Type => resolver.Type(parts, SchemaSearch.Caller),
            SecurityObjectKind.XmlSchemaCollection => resolver.XmlSchemaCollection(parts, SchemaSearch.Caller),
            _ => resolver.Object(parts, SchemaSearch.Caller, mayBeOfAnotherKind: true),
        };
        Add(parts, statement.Name, NameUse.Writes, WriteOperations.Define, meaning, makes: true);
    }

    /// <summary>A module's definition: its own name, and that its text isn't read as its own.</summary>
    /// <param name="statement">The statement.</param>
    public void Module(TSqlStatement statement)
    {
        var name = statement switch
        {
            ProcedureStatementBody procedure => procedure.ProcedureReference?.Name,
            FunctionStatementBody function => function.Name,
            ViewStatementBody view => view.SchemaObjectName,
            TriggerStatementBody { TriggerObject.TriggerScope: TriggerScope.Normal } trigger => trigger.Name,
            _ => null,
        };
        var makes = statement is not (AlterProcedureStatement or AlterFunctionStatement or AlterExternalFunctionStatement or AlterViewStatement or AlterTriggerStatement);
        if (statement is TriggerStatementBody { TriggerObject: { TriggerScope: not TriggerScope.Normal } on, Name: { } ddl })
            DdlTrigger(ddl, on.TriggerScope == TriggerScope.AllServer);
        else
            Define(name, makes);
        if (statement is TriggerStatementBody { TriggerObject: { TriggerScope: TriggerScope.Normal, Name: var table } })
            Object(table, NameUse.References);

        // Whoever reads definitions reads one that a string holds whole (RunText.Definitions).
        if (!place.IsDynamic || place.IsDescribed || database is not null || isDoubted || !RunText.IsWhole(statement))
            Unfollowed(UnfollowedReason.StatementNotHandled, statement.GetType().Name, statement);
    }

    /// <summary><c>ADD SIGNATURE</c> and <c>DROP SIGNATURE</c>, of a module, an assembly or the database.</summary>
    /// <param name="statement">The statement.</param>
    public void Signed(SignatureStatementBase statement)
    {
        switch (statement.ElementKind)
        {
            case SignableElementKind.Assembly when statement.Element is { } assembly: // cspell:disable-line (ScriptDom's name)
                Assembly(assembly, NameUse.References);
                break;
            case SignableElementKind.Database when statement.Element is { } database: // cspell:disable-line (ScriptDom's name)
                Claim(database);
                break;
            default:
                Object(statement.Element, NameUse.References);
                break;
        }
    }

    /// <summary>A queue, and the procedure it runs for each message.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="makes">Whether it makes the queue.</param>
    public void Queue(QueueStatement statement, bool makes)
    {
        Define(statement.Name, makes, mayBeOfAnotherKind: true);
        var isActivated = false;
        foreach (var option in statement.QueueOptions.OfType<QueueProcedureOption>())
        {
            Object(option.OptionValue, NameUse.Executes);
            isActivated = true;
        }

        // Turning activation on may run a procedure that an earlier statement gave.
        if (isActivated || !makes)
            Unfollowed(UnfollowedReason.ServiceBroker, makes ? "CREATE QUEUE" : "ALTER QUEUE", statement);
    }

    /// <summary>A <c>DBCC</c> command, which names its object in a string.</summary>
    /// <param name="statement">The statement.</param>
    public void Dbcc(DbccStatement statement)
    {
        // ScriptDom takes a command it doesn't know for a library to free, and CHECKCONSTRAINTS is one.
        var given = statement is { Command: DbccCommand.Free, DllName: { } library } && NameComparison.Folds(library, "CHECKCONSTRAINTS") ? DbccCommand.CheckConstraints : statement.Command;
        var command = $"DBCC {(given == DbccCommand.None ? "of another library" : given.ToString())}";
        if (Naming(given) is not { } first)
        {
            if (!NamesNothing(given))
                Unfollowed(UnfollowedReason.StatementNotHandled, command, statement);
            return;
        }

        // Two take the database before the object, where 0 is the one it runs in.
        var values = statement.Literals.Select(l => l.Value).ToList();
        if (values.Count <= first)
            return;
        var inArgument = first == 1 ? values[0] : null;
        if (values[first] is not Literal { LiteralType: LiteralType.String or LiteralType.Identifier, Value: { } text }
            || inArgument is not (null or Literal)
            || InString(text) is not { } parts
            || LiteralDynamicSql.HoldsVariable(text))
        {
            Unfollowed(UnfollowedReason.NameNotHandled, command, values[first]);
            return;
        }

        readStrings.Add(values[first]);
        if (parts.Database is null && inArgument is Literal { LiteralType: LiteralType.String or LiteralType.Identifier, Value: { Length: > 0 } inDatabase })
            parts = parts with { Database = inDatabase };

        // CHECKCONSTRAINTS takes a constraint's name too.
        var writes = given == DbccCommand.CheckIdent;
        var meaning = Meaning(parts, values[first], mayBeOfAnotherKind: given == DbccCommand.CheckConstraints);
        Add(parts, values[first], writes ? NameUse.Writes : NameUse.References, writes ? WriteOperations.Define : WriteOperations.None, meaning, writes ? "DBCC CHECKIDENT" : null, mayBePart: given == DbccCommand.CheckConstraints);
    }

    /// <summary>What names can't show.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="what">What it is, never a string's text.</param>
    /// <param name="node">Where it is.</param>
    /// <param name="named">Its name of an object, or of a server, which the entry answers for.</param>
    public void Unfollowed(UnfollowedReason reason, string what, TSqlFragment node, TSqlFragment? named = null)
    {
        if (named is MultiPartIdentifier name)
            Claim(name);
        unfollowed.Add(new UnfollowedUse(reason, what, place.Source.At(node), At(StatementOf(node), node)));
    }

    // ---- What a part of a statement reads ----

    // It sees its target's columns too, whether or not its FROM clause has the target.
    protected override IEnumerable<TableReference> Seen(DataModificationSpecification write, FromClause? from) =>
        write.Target is { } target && !DmlTarget.IsSourceOf(from, target, Model.Names) ? base.Seen(write, from).Append(target) : base.Seen(write, from);

    public override void ExplicitVisit(MergeSpecification node)
    {
        if (node.TableAlias is { Value: var alias })
            TargetAliases[node.Target] = alias;
        Scope([node.Target, node.TableReference], () => base.ExplicitVisit(node));
    }

    public override void Visit(DataModificationSpecification node)
    {
        var (from, operations) = node switch
        {
            InsertSpecification => (null, WriteOperations.Insert),
            UpdateSpecification update => (update.FromClause, WriteOperations.Update),
            DeleteSpecification delete => (delete.FromClause, WriteOperations.Delete),
            MergeSpecification merge => (null, Of(MergeEvents.Of(merge))),
            _ => (null, WriteOperations.None),
        };
        var allColumns = node switch
        {
            InsertSpecification insert => insert.Columns.Count == 0,
            MergeSpecification merge => merge.ActionClauses.Any(c => c.Action is InsertMergeAction { Columns.Count: 0 }),
            _ => false,
        };
        foreach (var star in Stars(node.OutputClause?.SelectColumns).Concat(Stars(node.OutputIntoClause?.SelectColumns)))
        {
            // OUTPUT gives the target's columns by inserted and deleted, and any other source's by its own name.
            if (star.Qualifier is not { Identifiers: { } written } || (written.Count == 1 && (NameComparison.Folds(written[0].Value, "inserted") || NameComparison.Folds(written[0].Value, "deleted"))) || !Whole(star.Qualifier))
                allColumns = true;
        }

        Target(node, from, operations, allColumns);

        // OUTPUT … INTO names its table, never an alias.
        if (node.OutputIntoClause is not { IntoTable: { } into } output)
            return;
        targets.Add(into);
        if (into is NamedTableReference named)
            Object(named.SchemaObject, NameUse.Writes, WriteOperations.Insert, allColumns: output.IntoTableColumns.Count == 0);
    }

    // The sources whose every column a star takes. A PIVOT groups by each column of its source that it doesn't name.
    public override void Visit(QuerySpecification node)
    {
        foreach (var star in Stars(node.SelectElements))
            Whole(star.Qualifier);
    }

    // CONTAINS(*, …) and FREETEXT(h.*, …) look in every column that has a full-text index.
    public override void Visit(FullTextPredicate node)
    {
        foreach (var star in Wildcards(node.Columns))
            Whole(star.MultiPartIdentifier);
    }

    // SET doc.modify(…) and SET point.SetXY(…): only a method can be there.
    public override void Visit(FunctionCallSetClause node) => mutators.Add(node.MutatorFunction);

    public override void Visit(PivotedTableReference node) => whole.UnionWith(Opened(node.TableReference));

    public override void Visit(SelectStarExpression node)
    {
        // It qualifies the star by a source that the query has.
        if (node.Qualifier is { } qualifier)
            Claim(qualifier);
    }

    public override void Visit(ColumnReferenceExpression node)
    {
        if (node.MultiPartIdentifier is { } name)
            Claim(name);
    }

    public override void Visit(FunctionCall node)
    {
        switch (node.CallTarget)
        {
            case null:
                BuiltIn(node.FunctionName, node.Parameters);

                // CHECKSUM(*) reads every column, and COUNT(*) none.
                foreach (var star in CountsRows(node.FunctionName) ? [] : Wildcards(node.Parameters))
                    Whole(star.MultiPartIdentifier);
                break;
            case ExpressionCallTarget:
                Method(node);
                break;
            case MultiPartIdentifierCallTarget { MultiPartIdentifier: { Identifiers: { Count: > 0 } target } name }:
                Claim(name);
                List<string> before = [.. target.Select(i => i.Value)];
                if (mutators.Contains(node))
                {
                    Method(node);
                    break;
                }

                if (IsMethodsColumn(before, type => TypeMethods.Has(type, node.FunctionName.Value, node.Parameters.Count)))
                    break;
                if (Parts([.. before, node.FunctionName.Value]) is not { } parts)
                {
                    Unfollowed(UnfollowedReason.NameNotHandled, nameof(FunctionCall), node);
                    break;
                }

                Call(parts, name);
                if (parts.Schema is { } schema && SystemViews.IsSystemSchema(schema, Model.Names))
                    BuiltIn(node.FunctionName, node.Parameters);
                break;
        }
    }

    // type::Property names the type, and any other property is of a value.
    public override void Visit(UserDefinedTypePropertyAccess node)
    {
        if (node.CallTarget is not UserDefinedTypeCallTarget && MayBeProjects(TypeMethods.IsSystems(node.PropertyName.Value)))
            Unfollowed(UnfollowedReason.TypeMethod, node.PropertyName.Value, node);
    }

    public override void Visit(OdbcFunctionCall node) => BuiltIn(node.Name, null);

    // clr_type::Parse(…), whose method runs the assembly's code.
    public override void Visit(UserDefinedTypeCallTarget node) => Type(node.SchemaObjectName, NameUse.References, mayRun: true);

    public override void Visit(NextValueForExpression node) => Object(node.SequenceName, NameUse.References);

    public override void Visit(DataTypeReference node)
    {
        // The name of a type that has its own keyword is there too, as xml's is.
        if (node is UserDataTypeReference)
        {
            Type(node.Name, NameUse.References, mayRun: true);
        }
        else if (node.Name is { } name)
        {
            Claim(name);
            foreach (var (own, meaning) in resolver.OwnNamesakes(SyntaxReader.Type(node)))
                Add(own, name, NameUse.References, WriteOperations.None, meaning, mayRun: true);
        }
    }

    public override void Visit(XmlDataTypeReference node) => XmlSchemaCollection(node.XmlSchemaCollection, NameUse.References);

    public override void Visit(ForeignKeyConstraintDefinition node) => Object(node.ReferenceTableName, NameUse.References);

    public override void Visit(GraphConnectionBetweenNodes node)
    {
        Object(node.FromNode, NameUse.References);
        Object(node.ToNode, NameUse.References);
    }

    public override void Visit(SystemVersioningTableOption node) => Object(node.HistoryTable, NameUse.References);

    // The view the server makes of a ledger table, by the name the table gives.
    public override void Visit(LedgerViewOption node) => Define(node.ViewName, makes: true, mayBeOfAnotherKind: true);

    // ScriptDom's own visitor passes over these, and they call the policy's function. It comes here before it says that this is a statement.
    public override void Visit(SecurityPolicyStatement node)
    {
        Enter(node);
        foreach (var action in node.SecurityPredicateActions)
            action.Accept(this);
    }

    public override void Visit(SecurityPredicateAction node) => Object(node.TargetObjectName, NameUse.References);

    // It names a source of the query, which is read there.
    public override void Visit(TableHintsOptimizerHint node) => Claim(node.ObjectName); // cspell:disable-line (ScriptDom's name)

    // An external model is no node of the graph.
    public override void Visit(AIGenerateEmbeddingsFunctionCall node) => Claim(node.ModelName);

    // An event of the server's, or a target of a session.
    public override void Visit(EventSessionObjectName node) => Claim(node.MultiPartIdentifier);

    public override void Visit(MethodSpecifier node) => Assembly(node.AssemblyName, NameUse.References);

    // CREATE ASYMMETRIC KEY … FROM ASSEMBLY.
    public override void Visit(AssemblyEncryptionSource node) => Assembly(node.Assembly, NameUse.References);

    // An endpoint's web method runs a procedure, whose name is in a string that isn't read.
    public override void Visit(SoapMethod node) => Unfollowed(UnfollowedReason.NameNotHandled, nameof(SoapMethod), node);

    public override void Visit(CursorId node)
    {
        if (node.Name is { Identifier: { } name })
            Cursor(name, node.IsGlobal, node);
        else if (node.Name is { ValueExpression: not (null or VariableReference) })
            Unfollowed(UnfollowedReason.NameNotHandled, nameof(CursorId), node);
    }

    public override void Visit(PrivilegeSecurityElement80 node) => Object(node.SchemaObjectName, NameUse.References, mayBeOfAnotherKind: true);

    public override void Visit(SecurityTargetObject node)
    {
        if (node.ObjectName?.MultiPartIdentifier is not { Identifiers: { Count: > 0 } written } name)
            return;
        Claim(name);
        if (Parts([.. written.Select(i => i.Value)]) is not { } parts)
        {
            Unfollowed(UnfollowedReason.NameNotHandled, nameof(SecurityTargetObject), name);
            return;
        }

        switch (node.ObjectKind)
        {
            case SecurityObjectKind.NotSpecified or SecurityObjectKind.Object:
                Add(parts, name, NameUse.References, WriteOperations.None, Meaning(parts, name, mayBeOfAnotherKind: true));
                break;
            case SecurityObjectKind.Schema:
                Add(parts, name, NameUse.References, WriteOperations.None, resolver.WholeSchema(parts.Name));
                break;
            case SecurityObjectKind.Type:
                if (!IsSystemType(parts))
                    Add(parts, name, NameUse.References, WriteOperations.None, resolver.Type(parts, SearchAt(name)));
                break;
            case SecurityObjectKind.XmlSchemaCollection:
                Add(parts, name, NameUse.References, WriteOperations.None, resolver.XmlSchemaCollection(parts, SearchAt(name)));
                break;
            case SecurityObjectKind.Assembly:
                Assembly(written[^1], NameUse.References);
                break;
        }

        // Every other kind is no node of the graph: a database, a role, a certificate, a contract and their like.
    }

    public override void Visit(SchemaObjectResultSetDefinition node)
    {
        if (node.ResultSetType == ResultSetType.Type)
            Type(node.Name, NameUse.References);
        else
            Object(node.Name, NameUse.References, allColumns: true);
    }

    public override void Visit(ExecuteSpecification node)
    {
        var isElsewhere = node.LinkedServer is not null || node.ExecutableEntity is ExecutableProcedureReference { AdHocDataSource: not null };
        if (isElsewhere)
            Unfollowed(UnfollowedReason.RunsElsewhere, node.LinkedServer is null ? "EXECUTE of OPENDATASOURCE" : "EXECUTE AT", node);
        switch (node.ExecutableEntity)
        {
            case ExecutableStringList list when !isElsewhere:
                RunStrings(list, node);
                break;
            case ExecutableProcedureReference { ProcedureReference.ProcedureVariable: not null }:
                Unfollowed(UnfollowedReason.ProcedureVariable, "EXECUTE", node);
                break;
            case ExecutableProcedureReference { ProcedureReference.ProcedureReference: { Name: { } name } reference }:
                if (isElsewhere)
                    Claim(name);
                else
                    Procedure(name, reference, node.ExecutableEntity.Parameters);
                break;
        }
    }

    /// <summary>The method or property that <c>SET @point.Move(1)</c> or <c>SET @point.X = 1</c> changes a variable by, which ScriptDom keeps on the statement.</summary>
    /// <param name="node">The statement.</param>
    public void MemberOf(SetVariableStatement node)
    {
        if (node.Identifier is { Value: var member }
            && MayBeProjects(node.FunctionCallExists ? TypeMethods.IsSystems(member, node.Parameters.Count) : TypeMethods.IsSystems(member)))
        {
            Unfollowed(UnfollowedReason.TypeMethod, member, node.Identifier);
        }
    }

    // ---- Rules that several share ----

    /// <summary>A method of a value, whose type isn't followed.</summary>
    private void Method(FunctionCall node)
    {
        if (MayBeProjects(TypeMethods.IsSystems(node.FunctionName.Value, node.Parameters.Count)))
            Unfollowed(UnfollowedReason.TypeMethod, node.FunctionName.Value, node);
    }

    /// <summary>Whether a method or property may be of a CLR type of the project's: always, but where only a type of the system's can have it, since the project has no CLR type.</summary>
    private bool MayBeProjects(bool isSystems) => !isSystems || Model.UserTypes.OfType<ClrType>().Any();

    private void Procedure(SchemaObjectName name, ProcedureReference reference, IList<ExecuteParameter> given)
    {
        Claim(name);
        if (Parts(name) is not { } parts)
        {
            Unfollowed(UnfollowedReason.NameNotHandled, nameof(ProcedureReference), name);
            return;
        }

        var isNumbered = ProcedureNumber.Other(reference) is not null;
        if (isNumbered)
            Unfollowed(UnfollowedReason.ProcedureNumber, parts.ToString(), name);

        // Where the server may have one of the name, as some versions do, which of them runs is not settled here, so both are kept.
        var found = Meaning(parts, name, ofCaller: true);
        var meaning = Used(parts, found);
        var maySystems = MayBeSystems(parts, found, Model.Names);
        if (maySystems && !(ReadSystems(parts, found, name, given) && !(found.Kind == MeaningKind.Missing && found.MayBeAny)))
            Unfollowed(SystemNames.May(parts.Name, "sp_executesql") ? UnfollowedReason.DynamicSql : UnfollowedReason.SystemProcedure, parts.Name, name);
        if (IsServersFunction(parts))
            BuiltIn(name.BaseIdentifier, null);
        if (maySystems && meaning.Kind == MeaningKind.Missing)
            return;
        Add(parts, name, NameUse.Executes, WriteOperations.None, meaning, isSure: !isNumbered && !maySystems);
        Elsewhere(parts, name);
    }

    /// <summary>
    /// Reads what a call does where one of the server's own procedures runs, in the database that the name gives. Where the project has one of the name too, which of them runs isn't settled, so what
    /// the server's would do is only possible.
    /// </summary>
    /// <returns>Whether all of it was read.</returns>
    private bool ReadSystems(NameParts parts, NameMeaning found, SchemaObjectName name, IList<ExecuteParameter> given)
    {
        var isText = NameComparison.Folds(parts.Name, "sp_executesql");
        var listed = SystemProcedureNames.Find(parts.Name);
        if (parts.Server is not null || (!isText && listed is null))
            return false;
        var outer = (database, isDoubted);
        database = parts.Database ?? database;
        isDoubted |= found.Objects.Count > 0;
        var isRead = isText ? ReadExecutesql(given, name) : listed is not null && ReadProcedure(listed, given, name);
        (database, isDoubted) = outer;
        return isRead && parts.Database is null;
    }

    /// <summary>Whether a name may be of one of the server's own procedures, which any database's <c>dbo</c> and <c>sys</c> seem to have.</summary>
    /// <param name="parts">The name.</param>
    /// <param name="found">What it means among the project's objects.</param>
    /// <param name="names">How the database compares names.</param>
    internal static bool MayBeSystems(NameParts parts, NameMeaning found, NameComparison names)
    {
        if (parts.Schema is { } schema && !NameComparison.Folds(schema, "dbo") && !SystemViews.IsSystemSchema(schema, names))
            return false;

        // The server has no extended procedure in dbo, so one the project has there is what runs (observed).
        if (parts.Schema is not null && found is { Kind: MeaningKind.Defined, IsSure: true } && !names.May(parts.Name[..Math.Min(3, parts.Name.Length)], "sp_"))
            return false;
        return parts.Name.Length > 3 && (SystemNames.May(parts.Name[..3], "sp_") || SystemNames.May(parts.Name[..3], "xp_"));
    }

    private void Call(NameParts parts, TSqlFragment at)
    {
        Add(parts, at, NameUse.Executes, WriteOperations.None, Used(parts, Meaning(parts, at, mayBeOfAnotherKind: true)));
        Elsewhere(parts, at);
    }

    /// <summary>That another database or server runs what is called, unless it is the system's.</summary>
    private void Elsewhere(NameParts parts, TSqlFragment at)
    {
        if (parts.Server is not null || parts.Database is not null)
            Unfollowed(UnfollowedReason.RunsElsewhere, parts.ToString(), at);
    }

    /// <summary>
    /// What a write changes: its target, or what that is an alias or a CTE of. Through a CTE or a derived table it changes one of the tables under it (observed),
    /// each of which it may be.
    /// </summary>
    private void Target(DataModificationSpecification node, FromClause? from, WriteOperations operations, bool allColumns)
    {
        if (node.Target is not { } target)
            return;
        targets.Add(target);
        if (target is NamedTableReference { SchemaObject: { } written })
            Claim(written);
        var aim = DmlTarget.Of(target, from, with, Model.Names, throughVariables: true);
        var source = DmlTarget.Source(target, from, Model.Names, throughVariables: true);
        List<SchemaObjectFunctionTableReference> functions = [];
        var others = 0;
        var isFunction = source is SchemaObjectFunctionTableReference;
        if (source is SchemaObjectFunctionTableReference called)
        {
            functions.Add(called);
        }
        else if (aim.Named is null && aim.Direct is null)
        {
            var under = Under(target, from);
            functions.AddRange(under.Functions);
            others = under.Others;
        }

        var only = aim.Objects.Count + aim.Temps.Count + functions.Count + others + (aim.Direct is null ? 0 : 1) == 1;
        var before = names.Count;
        foreach (var name in aim.Objects)
            Object(name, NameUse.Writes, operations, allColumns: allColumns, isSure: only && !aim.MayBeAlias.Contains(name));
        foreach (var function in functions.Where(f => !ReferenceEquals(f, source) || !IsNodes(f)))
            Object(function.SchemaObject, NameUse.Writes, operations, allColumns: allColumns, isSure: only);
        foreach (var temporary in aim.Temps.Concat(aim.Direct is { } direct ? [direct] : []).Select(t => t.Text).Where(n => n.StartsWith('#')).Distinct())
            Add(new NameParts(null, null, null, temporary), target, NameUse.Writes, operations, Temporary(temporary, target), allColumns: allColumns, isSure: only);
        ofSources.AddRange(Enumerable.Range(before, names.Count - before).Select(n => (n, target)));
        if (aim.Unmodelled is not null && !isFunction)
            Unfollowed(UnfollowedReason.NameNotHandled, $"{node.GetType().Name}.Target", target);
    }

    /// <summary>The functions and the other sources without an object's name that the CTEs and derived tables of a write have: more than its target is made of, and so a doubt too many at worst.</summary>
    private UnnamedSources Under(TableReference target, FromClause? from)
    {
        var finder = new UnnamedSources(Model, Search, TableVariables(fragment));
        target.Accept(finder);
        with?.Accept(finder);
        foreach (var derived in DmlTarget.Sources(from?.TableReferences ?? []).OfType<QueryDerivedTable>())
            derived.Accept(finder);
        return finder;
    }

    private void Cursor(Identifier name, bool isGlobal, TSqlFragment at)
    {
        var meaning = new NameMeaning(MeaningKind.Cursor) { IsOwn = own.HasCursor(name.Value, isGlobal, StatementOf(at)), Cursor = isGlobal ? CursorScope.Global : CursorScope.Unsaid };
        Add(new NameParts(null, null, null, name.Value), name, NameUse.References, WriteOperations.None, meaning);
    }

    private void DdlTrigger(SchemaObjectName name, bool onServer)
    {
        Claim(name);
        if (name.BaseIdentifier is { Value: { Length: > 0 } one })
            Add(new NameParts(null, null, null, one), name, NameUse.Writes, WriteOperations.Define, resolver.DdlTrigger(one, onServer));
        else
            Unfollowed(UnfollowedReason.NameNotHandled, name.GetType().Name, name);
    }

    private NameMeaning Meaning(NameParts parts, TSqlFragment at, bool mayBeOfAnotherKind = false, bool ofCaller = false) =>
        parts.Server is null && parts.Name.StartsWith('#')
            ? Temporary(parts.Name, at)
            : resolver.Object(InForce(parts), ofCaller ? SchemaSearch.Caller : SearchAt(at), mayBeOfAnotherKind);

    /// <summary>
    /// What a name means where it is read, written or run, given what it means among the project's objects: the server's own where it surely is one of the
    /// compatibility views, which each version read has. Any other name the server keeps (<see cref="ServerNames"/>) may be one this server lacks, and then means the
    /// project's, so that stays, as a doubt: an edge too many is one a reader can check, and one too few isn't there to see.
    /// </summary>
    private NameMeaning Used(NameParts parts, NameMeaning meaning) => Used(parts, meaning, Model.ServerNames);

    /// <inheritdoc cref="Used(NameParts, NameMeaning)"/>
    internal static NameMeaning Used(NameParts parts, NameMeaning meaning, ServerNames servers)
    {
        if (parts.Server is not null || meaning is { Kind: MeaningKind.System } or { Kind: MeaningKind.Elsewhere, Objects.Count: 0 } || servers.Taking(parts.Schema, parts.Name) is not { } taking)
            return meaning;
        if (!taking.IsSure || taking.Kind != ServerNameKind.View)
            return meaning with { IsSure = false };
        return meaning.Kind == MeaningKind.Elsewhere ? meaning with { Objects = [], Wanted = [], MayBeAny = false } : new NameMeaning(MeaningKind.System) { IsSure = true };
    }

    /// <summary>Whether a call of a name may be of a function of the server's that <see cref="ServerNames"/> lists.</summary>
    private bool IsServersFunction(NameParts parts) =>
        parts is { Server: null, Database: null } && Model.ServerNames.Taking(parts.Schema, parts.Name) is { Kind: ServerNameKind.Function };

    private NameMeaning Temporary(string name, TSqlFragment at) => new(MeaningKind.TemporaryTable) { IsOwn = own.HasTable(name, StatementOf(at)) };

    private void Add(
        NameParts parts, TSqlFragment at, NameUse use, WriteOperations operations, NameMeaning meaning, string? how = null, bool makes = false, bool allColumns = false,
        bool isSure = true, bool mayBePart = false, bool mayRun = false, MadeKind? made = null)
    {
        if (database is not null)
        {
            // A type, an assembly or a trigger of another database has no node: whoever runs the string has an entry that any object may be concerned by.
            if (meaning.Kind is not (MeaningKind.Elsewhere or MeaningKind.System or MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure or MeaningKind.Cursor or MeaningKind.ChangedRows))
                return;
            parts = meaning.Kind == MeaningKind.Elsewhere ? InForce(parts) : parts;
        }

        // What is only described isn't done.
        if (place.IsDescribed)
            (use, operations, how, makes) = (NameUse.References, WriteOperations.None, null, false);

        // A procedure that is called or made by such a name is one.
        if (meaning.Kind == MeaningKind.TemporaryTable && (use == NameUse.Executes || StatementOf(at) is ProcedureStatementBody or DropProcedureStatement))
            meaning = meaning with { Kind = MeaningKind.TemporaryProcedure, IsOwn = false };
        names.Add(new WrittenName(parts, use, operations, isSure && !isDoubted ? meaning : meaning with { IsSure = false }, place.Source.At(at), At(StatementOf(at), at))
        {
            AllColumns = allColumns,
            How = how,
            Made = makes ? made ?? MadeBy(StatementOf(at)) : null,
            MayBePart = mayBePart,
            MayRun = mayRun,
            IsDynamic = place.IsDynamic,
        });
    }

    /// <summary>A name as the database that the text runs in takes it: one that writes no database is of that one.</summary>
    private NameParts InForce(NameParts parts) =>
        database is not null && parts is { Server: null, Database: null } && !parts.Name.StartsWith('#') ? resolver.Here(parts with { Database = database }) : parts;

    private static MadeKind MadeBy(TSqlStatement? statement) => statement switch
    {
        SelectStatement or CreateTableStatement or CreateExternalTableStatement => MadeKind.Table,
        ViewStatementBody => MadeKind.View,
        ProcedureStatementBody => MadeKind.Procedure,
        FunctionStatementBody => MadeKind.Function,
        TriggerStatementBody => MadeKind.Trigger,
        CreateSynonymStatement => MadeKind.Synonym,
        CreateSequenceStatement => MadeKind.Sequence,
        CreateTypeStatement => MadeKind.Type,
        CreateXmlSchemaCollectionStatement => MadeKind.XmlSchemaCollection,
        CreateAssemblyStatement => MadeKind.Assembly,
        CreateAggregateStatement => MadeKind.Aggregate,
        CreateDefaultStatement => MadeKind.Default,
        CreateRuleStatement => MadeKind.Rule,
        CreateSecurityPolicyStatement => MadeKind.SecurityPolicy,
        CreateQueueStatement => MadeKind.Queue,
        DeclareCursorStatement => MadeKind.Cursor,
        _ => MadeKind.Unsaid,
    };

    /// <summary>Notes that a rule has read a name, or knows why it names no object.</summary>
    private void Claim(MultiPartIdentifier? name)
    {
        if (name is not null)
            claimed.Add(name);
    }

    /// <summary>
    /// Where a name without a schema is looked for: the module's schema in a query and a write, and the caller's in any other statement
    /// (<see cref="AccessRow.InModule"/>).
    /// </summary>
    private SchemaSearch SearchAt(TSqlFragment at) =>
        StatementOf(at) is { } statement && !(rows.TryGetValue(statement.GetType(), out var row) && row.InModule) ? SchemaSearch.Caller : place.Search;

    private TSqlStatement? StatementOf(TSqlFragment node) => Holding(statements, node);

    /// <summary>The innermost of the fragments met so far that holds <paramref name="node"/>: the last met whose tokens take its in.</summary>
    private static T? Holding<T>(List<T> met, TSqlFragment node)
        where T : TSqlFragment
    {
        for (var i = met.Count - 1; i >= 0; i--)
        {
            if (met[i].FirstTokenIndex <= node.FirstTokenIndex && met[i].LastTokenIndex >= node.LastTokenIndex)
                return met[i];
        }

        return null;
    }

    private SourceLocation At(TSqlStatement? statement, TSqlFragment node) => place.Source.At(statement ?? node);

    private bool IsSystemType(NameParts parts) => IsSystemType(parts, Model.Names);

    /// <summary>Whether a type's name is that of one the server has.</summary>
    /// <param name="parts">The name.</param>
    /// <param name="names">How the database compares names.</param>
    internal static bool IsSystemType(NameParts parts, NameComparison names) =>
        (parts.Schema is { } schema && SystemViews.IsSystemSchema(schema, names))
        || BuiltInType.SystemAlias(new SqlType(SqlTypeKind.Named, parts.Name, [], parts.Schema)) is not null
        || (parts.Schema is null && (NameComparison.Folds(parts.Name, "geography") || NameComparison.Folds(parts.Name, "geometry") || NameComparison.Folds(parts.Name, "hierarchyid")));

    private NameParts? Parts(SchemaObjectName name) => resolver.Written(name);

    private NameParts? Parts(IReadOnlyList<string> parts) => parts switch
    {
        [.., ""] or [] => null,
        [var one] => new NameParts(null, null, null, one),
        [var schema, var one] => new NameParts(null, null, Blank(schema), one),
        [var database, var schema, var one] => resolver.Here(new NameParts(null, Blank(database), Blank(schema), one)),
        [var server, var database, var schema, var one] => new NameParts(Blank(server), Blank(database), Blank(schema), one),
        _ => null,
    };

    /// <summary>
    /// The name in a string, read as the server reads one: a part may be a word that SQL keeps, without brackets. Null where it isn't a name. A temporary object's may be given with its database.
    /// </summary>
    private NameParts? InString(string text)
    {
        var name = new SqlParser(quotedIdentifier: true).ParseSchemaObjectName(new StringReader(text), out var errors);
        var parts = errors.Count == 0 && name is not null ? Parts(name)
            : ObjectNameText.Parts(text) is { } split ? Parts([.. split.Select(p => p ?? "")])
            : null;
        return parts is { Server: null, Database: { } database } && parts.Name.StartsWith('#') && NameComparison.Folds(database, "tempdb") ? new NameParts(null, null, null, parts.Name) : parts;
    }

    private static string? Blank(string? part) => string.IsNullOrEmpty(part) ? null : part;

    /// <summary>Whether a name writes more than one part, one of them empty, as <c>..hive</c>.</summary>
    private static bool OnlyOnePart(SchemaObjectName name) => name.Identifiers.Count > 1;

    private static WriteOperations Defines(NameUse use) => use == NameUse.Writes ? WriteOperations.Define : WriteOperations.None;

    private static WriteOperations Of(DmlEvents events) =>
        (events.HasFlag(DmlEvents.Insert) ? WriteOperations.Insert : 0) | (events.HasFlag(DmlEvents.Update) ? WriteOperations.Update : 0) | (events.HasFlag(DmlEvents.Delete) ? WriteOperations.Delete : 0);

    /// <summary>
    /// Notes that every column is taken of each source a star's qualifier may name, in the nearest query that surely has it or in any nearer one that may; of each
    /// source of the nearest FROM clause where it has none.
    /// </summary>
    /// <param name="qualifier">What is before the star, if anything is.</param>
    /// <returns>Whether any source may be the one.</returns>
    private bool Whole(MultiPartIdentifier? qualifier)
    {
        var found = false;
        foreach (var sources in InScope.Where(s => s.Count > 0))
        {
            var isSure = false;
            foreach (var source in sources.SelectMany(Opened))
            {
                var match = qualifier is not { Identifiers: [.., var last] } ? NameMatch.Same : (TargetAliases.GetValueOrDefault(source) ?? DmlTarget.Alias(source)) is { } alias ? Model.Names.Compare(alias, last.Value) : NameMatch.Unsure;
                if (match == NameMatch.Different)
                    continue;
                whole.Add(source);
                found = true;
                isSure |= match == NameMatch.Same && qualifier is not { Identifiers.Count: > 1 };
            }

            if (isSure)
                break;
        }

        return found;
    }

    private static bool CountsRows(Identifier function) => NameComparison.Folds(function.Value, "COUNT") || NameComparison.Folds(function.Value, "COUNT_BIG");

    private static IEnumerable<ColumnReferenceExpression> Wildcards(IEnumerable<ScalarExpression> columns) =>
        columns.OfType<ColumnReferenceExpression>().Where(c => c.ColumnType == ColumnType.Wildcard);

    /// <summary>Whether a source that searches a table's columns searches every one of them.</summary>
    /// <param name="columns">The columns it lists.</param>
    public static bool TakesAll(IEnumerable<ColumnReferenceExpression> columns) => Wildcards(columns).Any();

    private static IEnumerable<SelectStarExpression> Stars(IEnumerable<SelectElement>? elements) => (elements ?? []).OfType<SelectStarExpression>();

    /// <summary>The sources of a FROM clause's reference, with those inside another whose columns come out of it.</summary>
    private static IEnumerable<TableReferenceWithAlias> Opened(TableReference reference) =>
        Sources(reference).OfType<TableReferenceWithAlias>().SelectMany(s => s switch
        {
            PivotedTableReference { TableReference: var pivoted } => Opened(pivoted).Append(s),
            UnpivotedTableReference { TableReference: var unpivoted } => Opened(unpivoted).Append(s),
            _ => DmlTarget.NamedInside(s).SelectMany(Opened).Append(s),
        });

    /// <summary>Which argument of a <c>DBCC</c> command names a table or a view, from 0; null for one that names none in that way.</summary>
    private static int? Naming(DbccCommand command) => command switch
    {
        DbccCommand.CheckIdent or DbccCommand.CheckTable or DbccCommand.CheckConstraints or DbccCommand.ShowStatistics or DbccCommand.ShowContig or DbccCommand.DBReindex => 0,
        DbccCommand.IndexDefrag or DbccCommand.CleanTable or DbccCommand.UpdateUsage => 1,
        _ => null,
    };

    private static bool NamesNothing(DbccCommand command) => command
        is DbccCommand.CheckDB or DbccCommand.CheckAlloc or DbccCommand.CheckCatalog or DbccCommand.CheckFileGroup or DbccCommand.InputBuffer or DbccCommand.OutputBuffer
        or DbccCommand.OpenTran or DbccCommand.TraceOn or DbccCommand.TraceOff or DbccCommand.TraceStatus or DbccCommand.FreeProcCache or DbccCommand.FreeSystemCache
        or DbccCommand.FreeSessionCache or DbccCommand.DropCleanBuffers or DbccCommand.SqlPerf or DbccCommand.UserOptions or DbccCommand.ShrinkDatabase or DbccCommand.ShrinkFile
        or DbccCommand.Help or DbccCommand.ProcCache;

    private sealed class UnnamedSources(DatabaseModel model, SchemaSearch search, Dictionary<string, TableDefinition> variables) : ScopedFinder(model, search, variables)
    {
        public List<SchemaObjectFunctionTableReference> Functions { get; } = [];

        /// <summary>How many other sources there are that a write may change: a table variable, or a table of another server's (observed for a variable: A_write_through_a_join_changes_the_table_variable_whose_column_it_sets).</summary>
        public int Others { get; private set; }

        // The rows of a column's nodes() are no table's, and only here are the sources in scope that tell it from a function.
        public override void Visit(SchemaObjectFunctionTableReference node)
        {
            if (!IsNodes(node))
                Functions.Add(node);
        }

        public override void Visit(TableReference node)
        {
            // Those that hold others, those told of by name, and those whose rows are no table's.
            if (node is not (JoinTableReference or JoinParenthesisTableReference or OdbcQualifiedJoinTableReference or QueryDerivedTable or PivotedTableReference or UnpivotedTableReference
                or NamedTableReference or SchemaObjectFunctionTableReference
                or InlineDerivedTable or GlobalFunctionTableReference or BuiltInFunctionTableReference or OpenJsonTableReference or OpenXmlTableReference or VariableMethodCallTableReference
                or FullTextTableReference or SemanticTableReference))
            {
                Others++;
            }
        }
    }
}
