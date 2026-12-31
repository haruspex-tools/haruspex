using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// Why SQL Server surely refuses to create a view, function, procedure or trigger of the project (decision 0225).
public sealed partial class Binder
{
    /// <summary>
    /// The first refusal of <paramref name="view"/>'s own text, in the order SQL Server reports them (decision 0232), and whether it
    /// is the error the server surely gives (<see cref="Sure"/>); then, where it has none, its columns' refusal where that is sure.
    /// Null where nothing refuses it, and for a view defined more than once, whose text the source lacks, or of FOR XML or FOR JSON,
    /// which aren't read. Its query is bound as <see cref="ViewColumns"/> binds it, so the binding is shared.
    /// </summary>
    /// <param name="view">A view of the model.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function this one names, before it.</param>
    /// <param name="more">Refusals of its query found elsewhere, each in its place in the order.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? Refused(View view, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view is { Redefinition: null, Query: { } select } ? Own(view).Decided(view, select, created, more, methods) : null;
    }

    /// <summary>
    /// The first refusal of <paramref name="function"/>'s own text, in the order SQL Server reports them (decision 0232), and whether
    /// it is the error the server surely gives; then, for an inline function that has none, its columns' refusal where that is sure.
    /// Null where nothing refuses it, and for a function defined more than once or whose body the source lacks. An inline
    /// function's query is bound as <see cref="FunctionColumns"/> binds it.
    /// </summary>
    /// <param name="function">A function of the model.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function this one names, before it.</param>
    /// <param name="more">Refusals of its query or body found elsewhere, each in its place in the order.</param>
    /// <param name="unread">The clauses of its body the server doesn't read, whose derived tables and documents it refuses nothing for.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? Refused(Function function, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? unread = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Redefinition is null ? Own(function).Decided(function, created, more, unread, methods) : null;
    }

    /// <summary>
    /// The first refusal of <paramref name="procedure"/>'s body, in the order SQL Server reports them (decision 0232), and whether it
    /// is sure; null where nothing refuses it, and for a procedure defined more than once or whose body the source lacks.
    /// </summary>
    /// <param name="procedure">A procedure of the model.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function this one names, before it.</param>
    /// <param name="more">Refusals of its body found elsewhere, each in its place in the order.</param>
    /// <param name="unread">The clauses of its body the server doesn't read, whose derived tables and documents it refuses nothing for.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? Refused(Procedure procedure, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? unread = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(procedure);
        if (procedure is not { Redefinition: null, Body: SqlBody { Statements: var body } })
            return null;
        var own = Own(procedure);
        return own.Found(own.FirstRefusal(body, own.Declarations(procedure.Parameters, body), more, unread), body, null, created, of: procedure, more: more, methods: methods);
    }

    /// <summary>
    /// The first refusal of <paramref name="trigger"/>'s body, in the order SQL Server reports them (decision 0232), and whether it is
    /// sure; null where nothing refuses it, and for a trigger whose body the source lacks.
    /// </summary>
    /// <param name="trigger">A trigger of the model.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function this one names, before it.</param>
    /// <param name="more">Refusals of its body found elsewhere, each in its place in the order.</param>
    /// <param name="unread">The clauses of its body the server doesn't read, whose derived tables and documents it refuses nothing for.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? Refused(Trigger trigger, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? unread = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (trigger.Body is not SqlBody { Statements: var body })
            return null;
        var own = Own(trigger);
        return own.Found(own.FirstRefusal(body, own.Declarations([], body), more, unread), body, trigger, created, more: more, methods: methods);
    }

    /// <summary>
    /// The first refusal of <paramref name="file"/>'s text, in the order SQL Server reports them (decision 0232), and whether it is
    /// sure. <c>sp_executesql</c> compiles the whole text before it runs any of it, as CREATE compiles a module's body. This
    /// binder must be the file's.
    /// </summary>
    /// <param name="file">A query file.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function the file names.</param>
    /// <param name="more">Refusals of its text found elsewhere, each in its place in the order.</param>
    /// <param name="unread">The clauses of its body the server doesn't read, whose derived tables and documents it refuses nothing for.</param>
    /// <param name="own">Whether a statement's own <c>FOR JSON</c> is checked too.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? Refused(QueryFile file, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? unread = null, bool own = false, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Found(FirstRefusal(file.Statements, Declarations([], file.Statements), more, unread, own), file.Statements, null, created, more: more, methods: methods);
    }

    /// <summary>
    /// Whether everything <paramref name="module"/>, a view or function of the project, names is surely there when it is created
    /// (<see cref="Sure"/>); true for a function whose body the source lacks, and false for one defined more than once.
    /// </summary>
    /// <param name="module">A view or function of the model.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function it names, before it.</param>
    public bool NamesOnlyTheProject(SchemaObject module, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(created);
        return TypesCreated(TypesOf(module), created) && module switch
        {
            View { Redefinition: not null } or Function { Redefinition: not null } => false,
            View { Query: { } query } => Own(module).NamesOnlyTheProject(query, null, created, rowsetsFound: true),
            InlineFunction inline => Own(module).NamesOnlyTheProject(inline.Query, null, created, rowsetsFound: true),
            TableFunction { Body: SqlBody { Statements: var table }, Returns: var returns } => Own(module).NamesOnlyTheProject(table, null, created, given: [.. returns.Columns.Select(c => c.Name)]),
            ScalarFunction { Body: SqlBody { Statements: var scalar } } => Own(module).NamesOnlyTheProject(scalar, null, created),
            Table table => SurelyCreatedTable.Doubt(Model, table, created) is null && InDefinition(table) is var named && FunctionsCreated(named, created) && SequencesCreated(named, created),
            _ => true,
        };
    }

    /// <summary>
    /// The types for which SQL Server may refuse a module or file at CREATE (2715) before it gives any error of its statements: those a
    /// declaration or the text names, whichever statement holds them, that aren't surely there.
    /// </summary>
    /// <param name="module">The module, or null for a query file.</param>
    /// <param name="text">Its body, a view's or inline function's query, or the file's statements.</param>
    /// <param name="created">Whether SQL Server surely creates a type it names, before it.</param>
    /// <returns>Each type's name, and the project's type of that name, if there is one.</returns>
    public IReadOnlyList<(string Name, UserType? Found)> TypesInDoubt(SchemaObject? module, TSqlFragment text, Func<SchemaObject, bool> created)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(created);
        var named = new NamesWritten();
        text.Accept(named);
        return
        [
            .. (module is null ? [] : TypesOf(module).OfType<SqlType>()).Where(t => !TypesCreated([t], created))
                .Select(t => (t.Schema is { } schema ? $"{schema}.{t.Name}" : t.Name, SchemaRules.FindUserType(Model, t))),
            .. named.Types.Select(t => (Name: t.ToString(), Found: Model.FindUserType(t))).Where(t => t.Found is null || !created(t.Found)),
            .. named.OnePartTypes.Select(t => (Name: t, Found: OnePartType(t))).Where(t => t.Found is null || !created(t.Found)),
        ];
    }

    /// <summary>
    /// Why SQL Server surely refuses a module or file for a type it declares something of that the server refuses to create (2715): a parameter, what a
    /// function returns, a variable or a table variable's column. It looks for those before it resolves any other name, so a missing table doesn't make the module wait (observed:
    /// <c>A_module_that_names_a_refused_type_is_refused_where_haruspex_says_so</c>). Null where none is.
    /// </summary>
    /// <param name="module">The module, or null for a query file.</param>
    /// <param name="text">Its body, a view's or inline function's query, or the file's statements.</param>
    /// <param name="created">Whether SQL Server surely creates a type it names, before it.</param>
    /// <param name="refused">Whether SQL Server surely refuses to create a type of the project.</param>
    /// <remarks>
    /// A variable declared as <c>text</c>, <c>ntext</c> or <c>image</c>, or as an alias of one, is refused there too (2739), by its place among the variables and before a table variable's
    /// columns, whose place is the last (observed: <c>RefusedVariableTypeObservationTests</c>).
    /// </remarks>
    public FoundRefusal? RefusedForADeclaredType(SchemaObject? module, TSqlFragment text, Func<SchemaObject, bool> created, Func<UserType, bool> refused)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(refused);
        if (LongVariable(module, text, created, refused) is { } variable)
            return new FoundRefusal(variable, Sure: true);
        var written = new TypesWritten();
        text.Accept(written);
        return (module is null ? [] : TypesOf(module)).Where(t => t is { Kind: SqlTypeKind.Named }).OfType<SqlType>().Select(t => SchemaRules.FindUserType(Model, t))
            .Concat(written.Declared.Select(TypeNamed)).OfType<UserType>().FirstOrDefault(refused) is { } type
            ? OfAType(type, 2715) : null;
    }

    /// <summary>
    /// Why SQL Server surely refuses a module or file for a <c>CAST</c> or <c>CONVERT</c> to a type it refuses to create (243). In a statement over a missing
    /// table the server creates the module, so this is only where everything else the text names is surely there. Null where none is.
    /// </summary>
    /// <param name="module">The module, or null for a query file.</param>
    /// <param name="text">Its body, a view's or inline function's query, or the file's statements.</param>
    /// <param name="created">Whether SQL Server surely creates what it names, before it.</param>
    /// <param name="refused">Whether SQL Server surely refuses to create a type of the project.</param>
    /// <param name="unread">
    /// The clauses the server may not read, since their write is through what may not take it: it creates the module whatever type a <c>CAST</c> there is to (observed:
    /// <c>A_module_that_names_a_refused_type_is_refused_where_haruspex_says_so</c>).
    /// </param>
    /// <param name="more">What else the module may be refused for, which may come first where it goes unsaid.</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    public FoundRefusal? RefusedForACastsType(SchemaObject? module, TSqlFragment text, Func<SchemaObject, bool> created, Func<UserType, bool> refused, IReadOnlyCollection<TSqlFragment> unread, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(refused);
        ArgumentNullException.ThrowIfNull(unread);
        var written = new TypesWritten { Unread = unread };
        text.Accept(written);
        return written.Cast.Select(TypeNamed).OfType<UserType>().FirstOrDefault(refused) is { } type
            && NamesOnlyTheProject(text, module as Trigger, named => (named is UserType other && refused(other)) || created(named), rowsetsFound: module is View or InlineFunction,
                given: module is TableFunction { Returns: var returns } ? [.. returns.Columns.Select(c => c.Name)] : null, methods: methods)
            ? OfAType(type, 243, more) : null;
    }

    /// <summary>The first variable declared as a type no variable has (2739); null where there is none, or a type before it is refused.</summary>
    private ModuleRefusal? LongVariable(SchemaObject? module, TSqlFragment text, Func<SchemaObject, bool> created, Func<UserType, bool> refused)
    {
        var declared = new VariablesDeclared();
        text.Accept(declared);
        if (declared.Elements.Count == 0)
            return null;

        // A function's returned table is looked at after its variables, and a scalar function can't return a long type (2733).
        List<SqlType?> before = module is null ? [] : [.. TypesOf(module).Take(module is TableFunction { Parameters.Count: var parameters } ? parameters : int.MaxValue)];
        if (before.Any(IsRefused))
            return null;
        var isAfterAnother = !before.All(IsTaken) || (module is ScalarFunction scalar && IsLong(scalar.Returns));
        foreach (var element in declared.Elements)
        {
            var type = SyntaxReader.Type(element.DataType, search.Own);
            if (IsRefused(type))
                return null;
            if (IsLong(type))
            {
                var why = ModuleRefusal.LongVariable(element.VariableName.Value, FragmentText.OneLine(element.DataType));
                return isAfterAnother ? why.AfterAnother() : why;
            }

            isAfterAnother |= !IsTaken(type);
        }

        return null;

        bool IsRefused(SqlType? type) => type is { Kind: SqlTypeKind.Named } && SchemaRules.FindUserType(Model, type) is { } found && refused(found);

        bool IsLong(SqlType? type) => type is not null && ScalarType.Of(type is { Kind: SqlTypeKind.Named } && SchemaRules.FindUserType(Model, type) is AliasType alias ? alias.BaseType : type) is { Type: var one }
            && one.IsAnyOf(BuiltInType.Text, BuiltInType.NText, BuiltInType.Image);

        // One that isn't there, or whose length, precision or XML schema collection may be wrong, is refused where it stands.
        bool IsTaken(SqlType? type) => TypesCreated([type], created) && type is not { Collection: not null } && (type is null || ScalarType.Of(type) is not { } known || SurelyCreatedTable.HasValidArguments(known));
    }

    /// <summary>Each variable a text declares, but for a table variable, in its order.</summary>
    private sealed class VariablesDeclared : TSqlFragmentVisitor
    {
        public List<DeclareVariableElement> Elements { get; } = [];

        public override void Visit(DeclareVariableElement node) => Elements.Add(node);
    }

    private static FoundRefusal OfAType(UserType type, int error, IReadOnlyList<PlacedRefusal>? more = null) => new(
        AfterAny(new ModuleRefusal($"it names the type {type.Name}, which SQL Server refuses to create, so it refuses this too (error {error})", $"correct {type.Name}"), more), Sure: true)
    {
        IsForAnother = true,
    };

    private UserType? TypeNamed(SchemaObjectName name) =>
        name is { SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var type } ? Model.FindUserType(new ObjectName(schema, type)) : OnePartType(name.BaseIdentifier.Value);

    /// <summary>The type of the project a name without a schema stands for here; null where there is none, or which isn't decided.</summary>
    private UserType? OnePartType(string name) =>
        SchemaNames.Resolve(Model.UserTypes, name, search, Model.NameChangesIn(NameSet.Types), Model.Names) is OneObject { Named: UserType one } ? one : null;

    /// <summary>The project's views, functions and tables that <paramref name="module"/>, a view, function or table of the project, names.</summary>
    /// <param name="module">A view, function or table of the model.</param>
    public IReadOnlyList<SchemaObject> ModulesNamed(SchemaObject module)
    {
        ArgumentNullException.ThrowIfNull(module);
        TSqlFragment? definition = module switch
        {
            View view => view.Query,
            InlineFunction inline => inline.Query,
            TableFunction { Body: SqlBody { Statements: var table } } => table,
            ScalarFunction { Body: SqlBody { Statements: var scalar } } => scalar,
            _ => null,
        };
        if (module is Table defined)
        {
            return
            [
                .. InDefinition(defined).Functions.Select(Model.FindCalled).OfType<Function>(),
                .. (defined.Creation?.ForeignKeys ?? []).Select(k => Model.FindTable(k.Referenced)).OfType<Table>().Where(t => !ReferenceEquals(t, defined)),
            ];
        }

        if (definition is null)
            return [];
        var named = new NamesWritten();
        definition.Accept(named);
        var own = Own(module);
        return
        [
            .. named.Tables.Select(t => own.Written(t.SchemaObject) is { } name ? Model.FindReadable(name) as View ?? (SchemaObject?)Model.FindTable(name) : null).OfType<SchemaObject>(),
            .. named.Calls.Select(c => own.BindFunction(c.SchemaObject)).OfType<KnownCallee>().Select(c => c.Function),
            .. named.Functions.Select(Model.FindCalled).OfType<Function>(),
        ];
    }

    /// <summary>The binder of <paramref name="module"/>'s own text, which resolves names as its definition does.</summary>
    private Binder Own(SchemaObject module) => bindings.For(module.Span, SchemaSearch.Within(module));

    private FoundRefusal? Decided(View view, SelectStatement select, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more, IReadOnlySet<TSqlFragment>? methods)
    {
        if (FirstRefusal(select, null, more) is { } refused)
            return Found(refused, select, null, created, rowsetsFound: true, methods: methods);
        if (select.QueryExpression is not { } query || ForClauses.OfWhole(query) is not null || CommonTables.Repeated(select.WithCtesAndXmlNamespaces, Model.Names) is not null)
            return null;
        var names = BindWith(select.WithCtesAndXmlNamespaces, NameEnvironment.Empty).Names;
        return Sure(ModuleRefusal.OfColumns(view.Columns, Bind(query, null, names).Names, Model.Names, view: true), select, created, more, methods: methods);
    }

    private FoundRefusal? Decided(Function function, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more, IReadOnlySet<TSqlFragment>? unread, IReadOnlySet<TSqlFragment>? methods)
    {
        if (function is not InlineFunction inline)
        {
            return function switch
            {
                TableFunction { Body: SqlBody { Statements: var table }, Returns: var returns } =>
                    Found(FirstRefusal(table, Declarations(function.Parameters, table, returns), more, unread), table, null, created, given: [.. returns.Columns.Select(c => c.Name)], of: function, more: more, methods: methods),
                ScalarFunction { Body: SqlBody { Statements: var scalar } } =>
                    Found(FirstRefusal(scalar, Declarations(function.Parameters, scalar), more, unread), scalar, null, created, of: function, more: more, methods: methods),
                _ => null,
            };
        }

        var declarations = Declarations(inline.Parameters);
        if (FirstRefusal(inline.Query, declarations, more) is { } refused)
            return Found(refused, inline.Query, null, created, rowsetsFound: true, of: inline, methods: methods);
        if (inline.Query.QueryExpression is not { } query || ForClauses.OfWhole(query) is not null || CommonTables.Repeated(inline.Query.WithCtesAndXmlNamespaces, Model.Names) is not null)
            return null;
        var names = BindWith(inline.Query.WithCtesAndXmlNamespaces, NameEnvironment.Empty.WithDeclarations(declarations)).Names;
        return Sure(ModuleRefusal.OfColumns([], Bind(query, null, names).Names, Model.Names, view: false), inline.Query, created, more, of: inline, methods: methods);
    }

    /// <summary>
    /// <paramref name="refused"/>, if any, and whether it is the error SQL Server surely gives (<see cref="Sure"/>). In a view or
    /// inline function, <paramref name="rowsetsFound"/>: a built-in rowset function the level doesn't find refuses it in its place in
    /// the order, which the caller gives with the definition's other refusals, so any other is read with its own columns.
    /// Elsewhere such a function defers its statement, so one the level may lack counts as a name that may be missing.
    /// </summary>
    /// <remarks>
    /// A multi-statement function's RETURNS table is declared outside its body, so its columns are <paramref name="given"/>. Where a name may be missing, one of
    /// <paramref name="more"/> that the server gives whatever is there (<see cref="ModuleRefusal.OverMissingNames"/>) is sure all the same, unless a type is
    /// missing, which it looks for first (2715).
    /// </remarks>
    private FoundRefusal? Found(ModuleRefusal? refused, TSqlFragment definition, Trigger? trigger, Func<SchemaObject, bool> created, bool rowsetsFound = false, IReadOnlyList<string>? given = null, SchemaObject? of = null, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? methods = null)
    {
        if (refused is null)
            return null;
        var types = of is null || TypesCreated(TypesOf(of), created);
        if (types && NamesOnlyTheProject(definition, trigger, created, rowsetsFound, given, functions: !refused.OverMissingFunctions, methods: methods))
            return new FoundRefusal(refused, true);
        if (types && more?.FirstOrDefault(p => p.Why.OverMissingNames) is { } always)
        {
            var named = new NamesWritten();
            definition.Accept(named);
            if (named.Types.All(t => Model.FindUserType(t) is { } type && created(type)))
            {
                // The server gives it where it stands, so only a doubt before it counts, or one that may be anywhere.
                return new FoundRefusal(AfterAny(always.Why, [.. more.Where(p => p.Anywhere || p.At.StartOffset <= always.At.StartOffset)]), true);
            }
        }

        return new FoundRefusal(refused, false);
    }

    /// <summary>
    /// <paramref name="refused"/>, when the error it names is the one SQL Server surely gives: only when everything the definition
    /// names is one the project creates, so that no other error comes first and no part of it waits until it runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SQL Server resolves a view's or inline function's names before it checks its CTEs and columns: over a table, function or column
    /// that doesn't exist, it refuses the definition for that (208, 4121, 207), and the remedy for 239 or 4506 doesn't create it. A
    /// procedure, trigger, or multi-statement or scalar function is resolved only when it runs where a name is missing (deferred name
    /// resolution), and then a CTE named twice in that statement is not checked at CREATE either: the server creates the module, and
    /// it fails only when it runs (all observed: <c>A_module_over_a_missing_object_is_refused_for_that_or_created</c>).
    /// </para>
    /// <para>
    /// So a refusal stands only where the definition names nothing that may be missing: each table, view and function it reads is
    /// the project's (a temporary table, another database, a synonym or a system object counts as missing, and so does an object
    /// the server refuses itself), each type and sequence too, and each column it names is one of a source it reads or a name it
    /// gives. That last is a check of names, not of scopes: a column one source has and another one in scope lacks still counts
    /// (a known gap, decision 0225). A procedure the server would refuse for a name missing elsewhere in it is not warned of either;
    /// fewer warnings is the price of claiming none that is untrue.
    /// </para>
    /// </remarks>
    private FoundRefusal? Sure(ModuleRefusal? refused, TSqlFragment definition, Func<SchemaObject, bool> created, IReadOnlyList<PlacedRefusal>? more, SchemaObject? of = null, IReadOnlySet<TSqlFragment>? methods = null) =>
        refused is not null && (of is null || TypesCreated(TypesOf(of), created)) && NamesOnlyTheProject(definition, null, created, rowsetsFound: true, methods: methods)
            ? new FoundRefusal(AfterAny(refused, more), true) : null;

    /// <summary>A refusal the server comes to after the whole of a module, or in a place that isn't told, which isn't surely the first where one of <paramref name="more"/> goes unsaid.</summary>
    private static ModuleRefusal AfterAny(ModuleRefusal refused, IReadOnlyList<PlacedRefusal>? more) => more?.Any(p => p.Unsaid) == true ? refused.AfterAnother() : refused;

    /// <param name="definition">A module's or query file's text.</param>
    /// <param name="trigger">The trigger it is, or null.</param>
    /// <param name="created">Whether SQL Server surely creates a view or function it names, before it.</param>
    /// <param name="rowsetsFound">
    /// Whether a built-in rowset function the level may lack is a source with its own columns, as in a view or inline function, where one the level
    /// doesn't find is a refusal in its place; otherwise it counts as a name that may be missing.
    /// </param>
    /// <param name="given">Column names the definition gives outside its text, as a multi-statement function's RETURNS table does.</param>
    /// <param name="functions">Whether a scalar function it calls must be there too (<see cref="ModuleRefusal.OverMissingFunctions"/>).</param>
    /// <param name="methods">The calls of XML's methods in it that the server surely takes, none where it isn't given.</param>
    private bool NamesOnlyTheProject(TSqlFragment definition, Trigger? trigger, Func<SchemaObject, bool> created, bool rowsetsFound = false, IReadOnlyList<string>? given = null, bool functions = true, IReadOnlySet<TSqlFragment>? methods = null)
    {
        var named = new NamesWritten { Methods = methods };
        definition.Accept(named);
        if (named.Unmodelled || (named.HasMethods && named.ChangesTables) || (!rowsetsFound && named.Rowsets.Any(r => !(Model.CompatibilityLevel >= RowsetFunctions.LevelOf(r.Function)))))
            return false;

        // A trigger on a table or view that isn't there is refused for that (8197), whatever else is wrong with it.
        if (trigger is not null && !((Model.FindTable(trigger.Parent) ?? Model.FindReadable(trigger.Parent)) is { } on && created(on)))
            return false;

        // What each name of a source stands for, and every column name the definition may take from them or give.
        var sources = new List<(string Exposed, IReadOnlyList<string> Columns)>();
        var columns = new List<string>(named.Given.Concat(given ?? []));
        foreach (var (exposed, rowsetColumns, _) in named.Rowsets)
        {
            // Whether STRING_SPLIT gives ordinal isn't known for every flag, which matters only to what reads a column of that name.
            if (rowsetColumns is null && named.Columns.Any(c => Model.Names.Compare(c[^1].Value, "ordinal") != NameMatch.Different))
                return false;
            sources.Add((exposed, rowsetColumns ?? ["value"]));
        }

        sources.AddRange(named.Nodes);
        foreach (var table in named.Tables)
        {
            var name = table.SchemaObject;
            var exposed = table.Alias?.Value ?? name.BaseIdentifier.Value;
            if (IsOnePart(name) && named.Ctes.Select(c => Model.Names.Compare(c, name.BaseIdentifier.Value)).ToList() is var ctes && ctes.Count > 0 && !ctes.All(m => m == NameMatch.Different))
            {
                if (!ctes.Contains(NameMatch.Same))
                    return false;
                continue;
            }

            // An UPDATE's or DELETE's target that names a source of its own FROM writes that source.
            if (named.Targets.TryGetValue(table, out var from) && DmlTarget.IsSourceOf(from, table, Model.Names))
                continue;

            if (trigger is not null && IsOnePart(name) && name.BaseIdentifier.Value is var pseudo
                && (string.Equals(pseudo, "inserted", StringComparison.OrdinalIgnoreCase) || string.Equals(pseudo, "deleted", StringComparison.OrdinalIgnoreCase)))
            {
                if (Model.FindTable(trigger.Parent) is not { } parent || !created(parent))
                    return false;
                sources.Add((exposed, [.. parent.Columns.Select(c => c.Name)]));
                continue;
            }

            if (Read(name, created) is not { } read)
                return false;
            sources.Add((exposed, read));
        }

        foreach (var call in named.Calls)
        {
            if (BindFunction(call.SchemaObject) is not KnownCallee { Function: var function } || !created(function)
                || FunctionColumns(call, new KnownCallee(function)) is not { } returned)
            {
                return false;
            }

            sources.Add((call.Alias?.Value ?? call.SchemaObject.BaseIdentifier.Value, returned));
        }

        if ((functions && !FunctionsCreated(named, created)) || !named.Types.All(t => Model.FindUserType(t) is { } type && created(type)) || !SequencesCreated(named, created))
            return false;

        columns.AddRange(sources.SelectMany(s => s.Columns));
        return named.Columns.All(column => Taken(column, sources, columns));
    }

    /// <summary>The columns of the project's table or view a name reads; null when it reads anything else, or nothing.</summary>
    private List<string>? Read(SchemaObjectName name, Func<SchemaObject, bool> created)
    {
        if (Written(name) is not { } objectName || Model.FindTableRedefinition(objectName) is not null || Model.Replaced(NameSet.Objects, objectName) is not null)
            return null;
        if (Model.FindReadable(objectName) is View view)
            return created(view) && ViewColumns(view) is { } listed ? [.. listed] : null;

        return Model.FindReadable(objectName) is null && Model.FindTable(objectName) is { } table && created(table) ? [.. table.Columns.Select(c => c.Name)] : null;
    }

    /// <summary>Whether <paramref name="fragment"/> calls a scalar function of a schema's.</summary>
    private static bool CallsAFunction(TSqlFragment fragment)
    {
        var named = new NamesWritten();
        fragment.Accept(named);
        return named.Functions.Count > 0;
    }

    private bool FunctionsCreated(NamesWritten named, Func<SchemaObject, bool> created) => named.Functions.All(f => Model.FindCalled(f) is { } function && created(function));

    private bool SequencesCreated(NamesWritten named, Func<SchemaObject, bool> created) => named.Sequences.All(s => Model.FindSequence(s) is { } sequence && created(sequence));

    /// <summary>Whether each type of the project a declaration outside a module's text names, a parameter's or what a function returns, is surely there; without one the server refuses the module for that (2715).</summary>
    private bool TypesCreated(IEnumerable<SqlType?> declared, Func<SchemaObject, bool> created) =>
        declared.All(t => SchemaRules.OwnNamesake(Model, t) is null
            && (t is not { Kind: SqlTypeKind.Named } || BuiltInType.SystemAlias(t) is not null || BuiltInType.Of(t) is { Family: TypeFamily.Clr } || (SchemaRules.FindUserType(Model, t) is { } type && created(type))));

    /// <summary>
    /// Whether the server surely takes the types a query file's parameters are declared with: each is there (2715), with a length, precision and scale in its range (131).
    /// It looks at them before the file's text.
    /// </summary>
    /// <param name="parameters">The parameters.</param>
    /// <param name="created">Whether SQL Server surely creates a type of the project.</param>
    public bool TakesTypesOf(IReadOnlyList<Parameter> parameters, Func<SchemaObject, bool> created) =>
        TypesCreated(parameters.Select(p => p.Type), created)
            && parameters.All(p => p.Type is { } type && (ScalarType.Of(type) is not { } scalar || SurelyCreatedTable.HasValidArguments(scalar)));

    /// <summary>The types a module's declaration names outside its text: its parameters', and a function's own.</summary>
    private static IEnumerable<SqlType?> TypesOf(SchemaObject module) => module switch
    {
        Procedure procedure => procedure.Parameters.Select(p => p.Type),
        TableFunction table => [.. table.Parameters.Select(p => p.Type), .. table.Returns.Columns.Select(c => c.Type)],
        ScalarFunction scalar => [.. scalar.Parameters.Select(p => p.Type), scalar.Returns],
        Function function => function.Parameters.Select(p => p.Type),
        _ => [],
    };

    /// <summary>What a table's computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s name, which the server resolves as it creates the table.</summary>
    private static NamesWritten InDefinition(Table table)
    {
        var named = new NamesWritten();
        foreach (var expression in table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>().Concat(table.Checks.Select(c => c.Expression)).Concat(table.Defaults.Select(d => d.Expression)))
            expression.Accept(named);
        return named;
    }

    /// <summary>The object of this database a table's or view's name stands for, whether or not the project has it; null for a temporary table, another database's, or where that isn't decided.</summary>
    private ObjectName? Written(SchemaObjectName name)
    {
        if (Temporary(name) is not null || !IsPermanent(name) || name.ServerIdentifier is not null || name.DatabaseIdentifier is not null
            || Model.ServerNames.Taking(name.SchemaIdentifier?.Value, name.BaseIdentifier.Value) is not null)
        {
            return null;
        }

        return name.SchemaIdentifier is not null ? SyntaxReader.Name(name)
            : SchemaNames.Resolve(Readable(), name.BaseIdentifier.Value, search, Model.NameChangesIn(NameSet.Objects), Model.Names) switch
            {
                OneObject one => one.Named.Name,
                NoObject none => none.InDbo,
                _ => null,
            };
    }

    /// <summary>
    /// Whether a column the definition names surely binds: its name is one of the source its qualifier names, or, without a
    /// qualifier or with one that names a CTE or derived table, one the definition takes from a source or gives.
    /// </summary>
    private bool Taken(MultiPartIdentifier column, List<(string Exposed, IReadOnlyList<string> Columns)> sources, List<string> columns)
    {
        bool Among(IEnumerable<string> names) => names.Any(n => Model.Names.Compare(n, column.Identifiers[^1].Value) == NameMatch.Same);
        if (column.Identifiers.Count > 1)
        {
            var qualifier = column.Identifiers[^2].Value;
            var owners = sources.Where(s => Model.Names.Compare(s.Exposed, qualifier) == NameMatch.Same).ToList();
            if (owners.Count > 0)
                return Among(owners.SelectMany(o => o.Columns));
        }

        return Among(columns);
    }

    /// <summary>
    /// The names a definition writes, as SQL Server resolves them at CREATE: the tables and functions it reads, the scalar functions,
    /// types and sequences it names, the columns it names and the names it gives columns; and whether it reads a source of another
    /// kind, whose columns aren't known here.
    /// </summary>
    private sealed class NamesWritten : TSqlFragmentVisitor
    {
        private readonly HashSet<ColumnReferenceExpression> ofKeys = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The types every database has, which an unqualified name in any case means: no schema can have another of one of these names (219;
        /// observed: <c>RefusedExpressionObservationTests.No_type_of_a_system_type_s_name_can_be_created</c>).
        /// </summary>
        private static readonly HashSet<string> SystemTypes = new(StringComparer.OrdinalIgnoreCase) { "sysname", "geography", "geometry", "hierarchyid" };

        /// <summary>
        /// What <c>ISJSON</c> takes as its kind, in brackets too and whatever columns there are. Anything else is refused for that (155; observed:
        /// <c>RefusedExpressionObservationTests.The_kind_isjson_tests_for_is_a_keyword_whatever_columns_there_are</c>).
        /// </summary>
        private static readonly HashSet<string> JsonKinds = new(StringComparer.OrdinalIgnoreCase) { "VALUE", "ARRAY", "OBJECT", "SCALAR" };

        private readonly HashSet<ScalarExpression> keywords = new(ReferenceEqualityComparer.Instance);

        public List<NamedTableReference> Tables { get; } = [];

        public List<SchemaObjectFunctionTableReference> Calls { get; } = [];

        /// <summary>Each built-in rowset function read, by the name it is known by, with its columns where they are known.</summary>
        public List<(string Exposed, IReadOnlyList<string>? Columns, BuiltInFunction Function)> Rowsets { get; } = [];

        public List<ObjectName> Functions { get; } = [];

        public List<ObjectName> Types { get; } = [];

        /// <summary>The types named without a schema, which <see cref="Unmodelled"/> counts too.</summary>
        public List<string> OnePartTypes { get; } = [];

        public List<ObjectName> Sequences { get; } = [];

        public List<string> Ctes { get; } = [];

        public List<string> Given { get; } = [];

        public List<MultiPartIdentifier> Columns { get; } = [];

        public bool Unmodelled { get; private set; }

        /// <summary>The calls of XML's methods the server surely takes, which name nothing that may be missing.</summary>
        public IReadOnlySet<TSqlFragment>? Methods { get; init; }

        /// <summary>Each of them in <c>FROM</c>, by the name it is known by, with its one column.</summary>
        public List<(string Exposed, IReadOnlyList<string> Columns)> Nodes { get; } = [];

        /// <summary>Whether there is one of them.</summary>
        public bool HasMethods { get; private set; }

        /// <summary>Whether the text makes, alters or drops a table, whose columns are then not surely what the project declares.</summary>
        public bool ChangesTables { get; private set; }

        /// <summary>Each UPDATE's or DELETE's target, with its FROM, a source of which it may name.</summary>
        public Dictionary<TableReference, FromClause?> Targets { get; } = new(ReferenceEqualityComparer.Instance);

        public override void Visit(UpdateSpecification node) => Targets[node.Target] = node.FromClause;

        public override void Visit(DeleteSpecification node) => Targets[node.Target] = node.FromClause;

        public override void Visit(CreateTableStatement node) => ChangesTables = true;

        public override void Visit(AlterTableStatement node) => ChangesTables = true;

        public override void Visit(DropTableStatement node) => ChangesTables = true;

        public override void Visit(TableReference node)
        {
            switch (node)
            {
                case TableReferenceWithAliasAndColumns { Alias.Value: var alias } nodes when Methods?.Contains(nodes) == true:
                    HasMethods = true;
                    Nodes.Add((alias, [.. nodes.Columns.Select(c => c.Value)]));
                    break;
                case NamedTableReference table:
                    Tables.Add(table);
                    break;
                case SchemaObjectFunctionTableReference call:
                    Calls.Add(call);
                    break;
                case QueryDerivedTable derived:
                    Given.AddRange(derived.Columns.Select(c => c.Value));
                    break;
                case InlineDerivedTable values:
                    Given.AddRange(values.Columns.Select(c => c.Value));
                    break;
                case JoinTableReference or JoinParenthesisTableReference or VariableTableReference:
                    break;
                case OpenJsonTableReference openJson:
                    Rowsets.Add((openJson.Alias?.Value ?? "OPENJSON", openJson.SchemaDeclarationItems.Count == 0
                        ? ["key", "value", "type"]
                        : [.. openJson.SchemaDeclarationItems.Select(i => i.ColumnDefinition.ColumnIdentifier.Value)], RowsetFunctions.OpenJson));
                    break;
                case GlobalFunctionTableReference { Name.Value: var function } rowset when BuiltInFunctions.Named(function, FunctionForm.Rowset) is { } builtIn
                    && (builtIn == RowsetFunctions.StringSplit || builtIn == RowsetFunctions.GenerateSeries || builtIn == RowsetFunctions.RegexpMatches || builtIn == RowsetFunctions.RegexpSplitToTable):
                    Rowsets.Add((rowset.Alias?.Value ?? function, builtIn == RowsetFunctions.StringSplit ? SplitCall.ColumnsOf(rowset)
                        : builtIn == RowsetFunctions.GenerateSeries ? ["value"]
                        : RegexpTableCall.ColumnsOf(builtIn), builtIn));
                    break;
                default:
                    Unmodelled = true;
                    break;
            }
        }

        public override void Visit(CommonTableExpression node)
        {
            Ctes.Add(node.ExpressionName.Value);
            Given.AddRange(node.Columns.Select(c => c.Value));
        }

        public override void Visit(SelectScalarExpression node)
        {
            if (node.ColumnName is { Value: { } alias })
                Given.Add(alias);
        }

        public override void Visit(ColumnDefinition node) => Given.Add(node.ColumnIdentifier.Value);

        // A key a body's own table declares is over that table's columns, and one it lacks is a fault of the table (1911), not a name that may be missing.
        public override void Visit(UniqueConstraintDefinition node) => ofKeys.UnionWith(node.Columns.Select(c => c.Column));

        public override void Visit(IndexDefinition node) => ofKeys.UnionWith(node.Columns.Select(c => c.Column).Concat(node.IncludeColumns));

        public override void Visit(ColumnReferenceExpression node)
        {
            if (ofKeys.Contains(node))
                return;
            if (keywords.Contains(node))
                return;
            if (node.ColumnType == ColumnType.Regular && node.MultiPartIdentifier is { Count: > 0 } identifier)
                Columns.Add(identifier);
            else if (node.ColumnType != ColumnType.Wildcard)
                Unmodelled = true;
        }

        public override void Visit(FunctionCall call)
        {
            if (Methods?.Contains(call) == true)
            {
                HasMethods = true;
                return;
            }

            switch (call.CallTarget)
            {
                case null when BuiltInFunctions.Named(call.FunctionName.Value)?.KeywordArgument is { } keyword && keyword < call.Parameters.Count:
                    if (call.Parameters[keyword] is ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [var kind] } && JsonKinds.Contains(kind.Value))
                        keywords.Add(call.Parameters[keyword]);
                    else
                        Unmodelled = true;
                    break;
                case null:
                    break;
                case MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [var schema] }:
                    Functions.Add(new ObjectName(schema.Value, call.FunctionName.Value));
                    break;
                default:
                    Unmodelled = true;
                    break;
            }
        }

        public override void Visit(UserDataTypeReference node)
        {
            if (node.Name is { SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var type })
            {
                Types.Add(new ObjectName(schema, type));
            }
            else if (!SystemTypes.Contains(node.Name.BaseIdentifier.Value))
            {
                OnePartTypes.Add(node.Name.BaseIdentifier.Value);
                Unmodelled = true;
            }
        }

        public override void Visit(NextValueForExpression node)
        {
            if (node.SequenceName is { SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var sequence })
                Sequences.Add(new ObjectName(schema, sequence));
            else
                Unmodelled = true;
        }
    }
}
