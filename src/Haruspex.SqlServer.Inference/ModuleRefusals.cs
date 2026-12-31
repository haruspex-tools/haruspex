using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The first refusal of a view, function, procedure, trigger or query file, in the order SQL Server reports them, and whether it
/// is sure: one place, so that the warning (<see cref="RefusedObjects"/>) and every reader of the object say the same
/// (decision 0232).
/// </summary>
/// <remarks>
/// A construct the declared level refuses at CREATE comes first, whatever it stands in the text (observed:
/// <c>What_a_level_refuses_is_refused_at_create_before_anything_else</c>), and is sure over a name the project lacks too, since the
/// server parses before it resolves; so does a MERGE that takes one action twice (10714) or sets a variable beside a column (10723, observed:
/// <c>Where_an_assignment_and_a_derived_table_are_refused_the_server_reports_one_first</c>). Then the definition's own refusals as
/// binding finds them, with what its writes refuse in its place among them (<see cref="Binder.Refused(Procedure, Func{SchemaObject, bool}, IReadOnlyList{PlacedRefusal}, IReadOnlySet{TSqlFragment}, IReadOnlySet{TSqlFragment})"/>,
/// <see cref="Walker.RefusalsAtCreate"/>).
/// </remarks>
internal static class ModuleRefusals
{
    /// <summary>The first refusal of <paramref name="module"/>, or null.</summary>
    /// <param name="summaries">The run's summaries, whose model's declared level counts and whose bindings are used.</param>
    /// <param name="module">
    /// A view, function, procedure, trigger, table, type or sequence.
    /// </param>
    public static FoundRefusal? Of(Summaries summaries, SchemaObject module)
    {
        if (summaries.Refusals.TryGetValue(module, out var known))
            return known;
        var model = summaries.Model;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var (writes, parsed) = Writes(summaries, module);
        var (expressions, pass) = Expressions(summaries, module, binder);
        IReadOnlyList<PlacedRefusal> placed = [.. writes.Where(w => w.OfAnUnreadClause || !pass.Unread.Contains(w.At)), .. expressions, .. AutoWithoutTable(model, Definition(module), module.Span)];
        bool Created(SchemaObject named) => summaries.Created.Before(named, module);
        var text = Definition(module);
        var found = Parsed(model, text, parsed, module is TableFunction { Returns: var returns } ? returns : module as ITable, module switch { Function function => [.. function.Parameters.Select(p => p.Name)], Procedure procedure => [.. procedure.Parameters.Select(p => p.Name)], _ => [] })
            ?? (text is null ? null : binder.RefusedForADeclaredType(module, text, Created, type => IsRefused(summaries, type)));
        found ??= module switch
        {
            View view => binder.Refused(view, Created, [.. NotFound(model, Definition(view)), .. placed], pass.Methods),
            InlineFunction inline => binder.Refused(inline, Created, [.. NotFound(model, Definition(inline)), .. placed], methods: pass.Methods),
            Function function => binder.Refused(function, Created, placed, pass.Skipped, pass.Methods),
            Procedure procedure => binder.Refused(procedure, Created, placed, pass.Skipped, pass.Methods),
            Trigger trigger => binder.Refused(trigger, Created, placed, pass.Skipped, pass.Methods),
            Table or TableType when placed is [var first, ..] => new FoundRefusal(first.Why, Sure: true),
            AliasType alias when RefusedType.Of(model, alias) is { } why => new FoundRefusal(why, Sure: true),
            Sequence sequence when RefusedType.Of(model, sequence, Created) is { } why => new FoundRefusal(why, Sure: true),
            _ => null,
        };
        if (found is null && text is not null)
            found = binder.RefusedForACastsType(module, text, Created, type => IsRefused(summaries, type), [.. pass.Unread, .. pass.UnreadOutputs], placed, pass.Methods);
        summaries.Refusals[module] = found;
        return found;
    }

    /// <summary>The first refusal of <paramref name="file"/>, or null.</summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="file">A query file.</param>
    /// <param name="parameters">Its parameters whose types are decided.</param>
    public static FoundRefusal? Of(Summaries summaries, QueryFile file, IReadOnlyList<Parameter> parameters)
    {
        if (!summaries.Refusals.TryGetValue(file, out var known))
            summaries.Refusals[file] = known = Of(summaries, file, parameters, own: false);
        return known;
    }

    /// <summary>
    /// The first refusal of <paramref name="file"/>, or null, a statement's own <c>FOR JSON</c> and <c>FOR XML</c> among what may be refused. The server checks those as it compiles a
    /// file, and as it creates a module it doesn't. Only the warnings say so (<see cref="RefusedFiles"/>, <see cref="NotFoundColumns"/>): the results of such a file are read as they are written.
    /// </summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="file">A query file.</param>
    /// <param name="parameters">Its parameters whose types are decided.</param>
    public static FoundRefusal? WithItsDocuments(Summaries summaries, QueryFile file, IReadOnlyList<Parameter> parameters) =>
        ForQueries.Of(file.Statements, own: true).Count == ForQueries.Of(file.Statements).Count ? Of(summaries, file, parameters) : Of(summaries, file, parameters, own: true);

    private static FoundRefusal? Of(Summaries summaries, QueryFile file, IReadOnlyList<Parameter> parameters, bool own)
    {
        var (writes, parsed) = new Walker(summaries.Model, file.Span, SchemaSearch.Caller, summaries).RefusalsAtCreate(parameters, file.Statements, null);
        var binder = summaries.Bindings.For(file.Span, SchemaSearch.Caller);
        var pass = Pass(summaries, binder, file.Span, summaries.Created.ForAFile, inFunction: false, returns: null);
        var expressions = pass.Of(file.Statements, NameEnvironment.Empty.WithDeclarations(binder.Declarations(parameters, file.Statements)), own);
        return Parsed(summaries.Model, file.Statements, parsed, table: null, parameters: null)
            ?? binder.RefusedForADeclaredType(null, file.Statements, summaries.Created.ForAFile, type => IsRefused(summaries, type))
            ?? binder.Refused(file, summaries.Created.ForAFile, [.. writes.Where(w => w.OfAnUnreadClause || !pass.Unread.Contains(w.At)), .. expressions, .. AutoWithoutTable(summaries.Model, file.Statements, file.Span, own)], pass.Skipped, own, pass.Methods)
            ?? binder.RefusedForACastsType(null, file.Statements, summaries.Created.ForAFile, type => IsRefused(summaries, type), [.. pass.Unread, .. pass.UnreadOutputs], expressions, pass.Methods);
    }

    /// <summary>Whether SQL Server surely refuses to create <paramref name="type"/>, so that a module that names it is refused as well.</summary>
    private static bool IsRefused(Summaries summaries, UserType type) => RefusedObjects.IsAsWritten(type) && Of(summaries, type) is { Sure: true };

    /// <summary>
    /// The first of what SQL Server refuses as it parses <paramref name="definition"/>, before anything is bound and in the text's
    /// order (observed: <c>What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order</c>): a construct the declared level
    /// refuses (<see cref="Typer.RefusedAtCreate"/>), a MERGE that sets a variable beside a column (10723) or takes one action twice
    /// (10714) (<paramref name="merge"/>), FOR XML or FOR JSON on a query of a set operation (1086, <see cref="SetOperationFor.First"/>), a WITH on
    /// a SELECT of values alone (422, <see cref="ConstantSelect.First"/>), a minus before a string or binary literal (403, <see cref="SignedLiteral.First"/>), which
    /// a table, or the one a function returns, may hold too (<paramref name="table"/>), a FOR BROWSE out of place (<see cref="BrowseClause.First"/>), a call by a name in brackets (<see cref="BracketedCall.First"/>), FOR XML or FOR JSON
    /// where rows are taken (6819, 13602, <see cref="DocumentForRows.First"/>) and a subquery in a PRINT or an OUTPUT (<see cref="MisplacedSubquery.First"/>).
    /// So is a variable the module doesn't declare (<see cref="UndeclaredName.First"/>), given its <paramref name="parameters"/>, null for a query file, whose undeclared names are parameters.
    /// Sure whatever the definition names, but for a call by a name in brackets that may be two statements.
    /// </summary>
    private static FoundRefusal? Parsed(DatabaseModel model, TSqlFragment? definition, PlacedRefusal? merge, ITable? table, IReadOnlyList<string>? parameters)
    {
        var found = new List<(int Offset, ModuleRefusal Why)>();
        (FoundRefusal Found, int Offset)? bracketed = null;
        if (Level(model, definition) is { } level)
            found.Add(level);
        if (definition is not null && SetOperationFor.First(definition) is var (why, offset))
            found.Add((offset, why));

        if (ModuleRefusal.ObservedAt(model.CompatibilityLevel))
        {
            // Before a 422 whose statement ends with it.
            List<TSqlFragment?> held = [definition, .. (table?.Columns ?? []).SelectMany(c => new[] { c.ComputedExpression, c.Default }), .. (table?.Checks ?? []).Select(c => c.Expression), .. Defaults(table).Select(d => d.Expression)];
            foreach (var fragment in held.OfType<TSqlFragment>())
            {
                if (SignedLiteral.First(fragment) is var (sign, ends))
                    found.Add((ends, sign));
            }

            if (definition is StatementList && DocumentForRows.First(definition) is var (rows, at))
                found.Add((at, rows));
            if (definition is StatementList body && ConstantSelect.First(body) is var (unread, end))
                found.Add((end, unread));
            if (definition is not null && BrowseClause.First(definition) is var (browse, clause))
                found.Add((clause, browse));
            if (definition is not null && BracketedCall.First(definition, table as DeclaredTable, model.CompatibilityLevel) is { } call)
            {
                bracketed = call;
                found.Add((call.Offset, call.Found.Why));
            }

            // A query file's undeclared names are its parameters.
            if (definition is not null && parameters is not null && UndeclaredName.First(definition, parameters, table as DeclaredTable) is var (undeclared, used))
                found.Add((used, undeclared));

            if (definition is not null && MisplacedSubquery.First(definition) is var (misplaced, start))
                found.Add((start, misplaced));
        }

        // After what stands in the clause it refuses, which ends where that does.
        if (merge is not null)
            found.Add((merge.Offset, merge.Why));
        if (found.Count == 0)
            return null;
        var first = found.MinBy(f => f.Offset).Why;
        return bracketed is { } possible && ReferenceEquals(first, possible.Found.Why) ? possible.Found : new FoundRefusal(first, Sure: true);
    }

    /// <summary>The <c>DEFAULT</c>s a table keeps beside its columns.</summary>
    private static EquatableArray<ColumnDefault> Defaults(ITable? table) => table switch
    {
        Table permanent => permanent.Defaults,
        TableType type => type.Defaults,
        _ => [],
    };

    /// <summary>What refuses a body among its writes (<see cref="Walker.RefusalsAtCreate"/>); nothing for a view or inline function, which can't write.</summary>
    private static (IReadOnlyList<PlacedRefusal> Placed, PlacedRefusal? Parsed) Writes(Summaries summaries, SchemaObject module)
    {
        (IReadOnlyList<Parameter> Parameters, StatementList Body, DeclaredTable? Returns)? body = module switch
        {
            TableFunction { Redefinition: null, Body: SqlBody { Statements: var statements } } table => (table.Parameters, statements, table.Returns),
            ScalarFunction { Redefinition: null, Body: SqlBody { Statements: var statements } } scalar => (scalar.Parameters, statements, null),
            Procedure { Redefinition: null, Body: SqlBody { Statements: var statements } } procedure => (procedure.Parameters, statements, null),
            Trigger { Body: SqlBody { Statements: var statements } } => ([], statements, null),
            _ => null,
        };
        return body is var (parameters, list, returns)
            ? new Walker(summaries.Model, module.Span, SchemaSearch.Within(module), summaries).RefusalsAtCreate(parameters, list, returns)
            : ([], null);
    }

    /// <summary>What refuses a module for its expressions (<see cref="ExpressionsAtCreate"/>), wherever they stand in it, and the pass, which knows what of its writes the server doesn't read.</summary>
    private static (IReadOnlyList<PlacedRefusal> Placed, ExpressionsAtCreate Pass) Expressions(Summaries summaries, SchemaObject module, Binder binder)
    {
        var pass = Pass(summaries, binder, module.Span, named => summaries.Created.Before(named, module), inFunction: module is Function, returns: module switch
        {
            ScalarFunction function => summaries.OperandTypes.Of(function.Returns),
            Procedure => new OperandType(ScalarType.Of(BuiltInType.Int), true),
            _ => null,
        });
        var none = NameEnvironment.Empty;
        IReadOnlyList<Parameter> parameters = module switch { Function function => function.Parameters, Procedure procedure => procedure.Parameters, _ => [] };
        var defaults = Definition(module) is null ? [] : pass.Of(parameters);
        var held = module switch
        {
            View { Redefinition: null, Query: { } query } => pass.Of(query, none, NotFound(summaries.Model, query)),
            InlineFunction { Redefinition: null } inline => pass.Of(inline.Query, none.WithDeclarations(binder.Declarations(inline.Parameters)), NotFound(summaries.Model, inline.Query)),
            TableFunction { Redefinition: null, Body: SqlBody { Statements: var body } } table => [.. pass.Of(table.Returns, table.Parameters), .. pass.Of(body, none.WithDeclarations(binder.Declarations(table.Parameters, body, table.Returns)))],
            ScalarFunction { Redefinition: null, Body: SqlBody { Statements: var body } } scalar => pass.Of(body, none.WithDeclarations(binder.Declarations(scalar.Parameters, body))),
            Procedure { Redefinition: null, Body: SqlBody { Statements: var body } } procedure => pass.Of(body, none.WithDeclarations(binder.Declarations(procedure.Parameters, body))),
            Trigger { Body: SqlBody { Statements: var body } } trigger => pass.Of(body, binder.WithChangedRows(trigger, none.WithDeclarations(binder.Declarations([], body)))),
            ITable table => pass.Of(table),
            _ => [],
        };
        return ([.. defaults, .. held], pass);
    }

    private static ExpressionsAtCreate Pass(Summaries summaries, Binder binder, SourceSpan span, Func<SchemaObject, bool> created, bool inFunction, OperandType? returns)
    {
        var reads = new ColumnReads(summaries.OperandTypes, binder);
        var methods = new XmlMethodReads(summaries.Model, binder);
        return new(
            summaries.OperandTypes,
            binder,
            new WrittenColumns(summaries, summaries.OperandTypes),
            new ConversionRefusals(summaries.OperandTypes, binder, summaries.Model.CompatibilityLevel, returns),
            new ComparedRefusals(summaries.OperandTypes, binder, summaries.Model, summaries.Model.CompatibilityLevel),
            new SetOperationRefusals(summaries.OperandTypes, summaries.OperandCollations, binder, summaries.Model.CompatibilityLevel),
            new ClauseRefusals(summaries.OperandTypes, binder, reads, summaries.Model, inFunction),
            new GroupRefusals(summaries.OperandTypes, reads, binder, summaries.Model),
            new DocumentRefusals(summaries.OperandTypes, binder, span, summaries.Model.CompatibilityLevel),
            new CollationRefusals(summaries.OperandCollations, summaries.OperandTypes, binder, summaries.Model),
            reads,
            summaries.Model.Names,
            new DefinitionRefusals(summaries.OperandTypes, binder, summaries.Model, created),
            new RowsetRefusals(summaries.Model),
            methods,
            new XmlMethodRefusals(methods, summaries.Model.CompatibilityLevel),
            [new OperatorRefusals(summaries.Model.CompatibilityLevel), new CastRefusals(summaries.OperandTypes, summaries.Model.CompatibilityLevel), new ArgumentRefusals(summaries.OperandTypes, summaries.Model.CompatibilityLevel), new CallRefusals(binder, summaries.Model.CompatibilityLevel)]);
    }

    /// <summary>What the declared level refuses in <paramref name="definition"/> at CREATE (<see cref="Typer.RefusedAtCreate"/>) and where, or null.</summary>
    private static (int Offset, ModuleRefusal Why)? Level(DatabaseModel model, TSqlFragment? definition)
    {
        if (definition is null || model.CompatibilityLevel is not { } level || Typer.RefusedAtCreate(definition, level) is not var (construct, needs, offset))
            return null;
        return (offset, new ModuleRefusal(
            $"{construct} needs compatibility level {needs.Level}; at {Typer.LevelSource(model)}, {level}, SQL Server refuses it (error {needs.Errors})",
            $"raise the database's compatibility level to {needs.Level}, or write it without {construct}"));
    }

    /// <summary>
    /// Each rowset function in a view's or inline function's query that the declared level doesn't find, which refuses it (208)
    /// where its query binds it (observed: <c>A_view_or_inline_function_over_a_rowset_the_level_lacks_is_refused_and_any_other_module_fails_when_it_reaches_it</c>,
    /// <c>Where_a_rowset_and_a_derived_table_are_refused_the_server_reports_one_first</c>). In any other module the server defers the
    /// statement, which fails when it runs (<see cref="Walker"/>).
    /// </summary>
    private static IReadOnlyList<PlacedRefusal> NotFound(DatabaseModel model, TSqlFragment? definition) =>
        definition is null
            ? []
            : [.. Typer.NotFound(definition, model).Select(f => new PlacedRefusal(
                f.At,
                f.At.StartOffset + f.At.FragmentLength,
                new ModuleRefusal(
                    $"{f.Name} needs compatibility level {f.Needs.Level}; at {Typer.LevelSource(model)}, {model.CompatibilityLevel}, SQL Server doesn't find it (error {f.Needs.Errors})",
                    $"raise the database's compatibility level to {f.Needs.Level}, or write it without {f.Name}")))];

    /// <summary>
    /// Each <c>FOR XML AUTO</c> and <c>FOR JSON AUTO</c> that SQL Server checks at CREATE and whose query reads no table (6800, 13600), after
    /// what its query holds. A rowset function the declared level doesn't find is a missing object there (208), so where one is
    /// all it reads and the level lacks it, or isn't known, nothing is said.
    /// </summary>
    private static IReadOnlyList<PlacedRefusal> AutoWithoutTable(DatabaseModel model, TSqlFragment? definition, SourceSpan span, bool own = false) =>
        definition is null || !ModuleRefusal.ObservedAt(model.CompatibilityLevel)
            ? []
            : [.. ForQueries.Of(definition, own)
                .Where(q => !q.Combined && ForQueries.IsAuto(q.Clause) && ForQueries.NoTables(q.Query) is { } rowsets
                    && rowsets.All(r => model.CompatibilityLevel is { } level && !Typer.NotFoundAt(r, level)))
                .Select(q => new PlacedRefusal(
                    q.Syntax,
                    q.Syntax.StartOffset + q.Syntax.FragmentLength,
                    ModuleRefusal.AutoWithoutTable(q.Shown(span.At(q.Syntax)), q.Clause is XmlForClause)))];

    /// <summary>The text a module is created from, or null when the source lacks it or it is defined more than once.</summary>
    private static TSqlFragment? Definition(SchemaObject module) => module switch
    {
        View { Redefinition: null, Query: { } query } => query,
        InlineFunction { Redefinition: null } inline => inline.Query,
        TableFunction { Redefinition: null, Body: SqlBody { Statements: var body } } => body,
        ScalarFunction { Redefinition: null, Body: SqlBody { Statements: var body } } => body,
        Procedure { Redefinition: null, Body: SqlBody { Statements: var body } } => body,
        Trigger { Body: SqlBody { Statements: var body } } => body,
        _ => null,
    };
}
