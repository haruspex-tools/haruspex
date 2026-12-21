using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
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
/// server parses before it resolves; so does a MERGE that sets a variable beside a column (10723, observed:
/// <c>Where_an_assignment_and_a_derived_table_are_refused_the_server_reports_one_first</c>). Then the definition's own refusals as
/// binding finds them, with what its writes refuse in its place among them (<see cref="Binder.Refused(Procedure, IReadOnlyList{PlacedRefusal})"/>,
/// <see cref="Walker.RefusalsAtCreate"/>).
/// </remarks>
internal static class ModuleRefusals
{
    /// <summary>The first refusal of <paramref name="module"/>, or null.</summary>
    /// <param name="summaries">The run's summaries, whose model's declared level counts and whose bindings are used.</param>
    /// <param name="module">A view, function, procedure or trigger.</param>
    public static FoundRefusal? Of(Summaries summaries, SchemaObject module)
    {
        if (summaries.Refusals.TryGetValue(module, out var known))
            return known;
        var model = summaries.Model;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var (placed, parsed) = Writes(summaries, module);
        var found = Level(model, Definition(module)) ?? Parsed(parsed) ?? module switch
        {
            View view => binder.Refused(view, NotFound(model, Definition(view))),
            InlineFunction inline => binder.Refused(inline, NotFound(model, Definition(inline))),
            Function function => binder.Refused(function, placed),
            Procedure procedure => binder.Refused(procedure, placed),
            Trigger trigger => binder.Refused(trigger, placed),
            _ => null,
        };
        summaries.Refusals[module] = found;
        return found;
    }

    /// <summary>The first refusal of <paramref name="file"/>, or null.</summary>
    /// <param name="summaries">The run's summaries.</param>
    /// <param name="file">A query file.</param>
    /// <param name="parameters">Its parameters whose types are decided.</param>
    public static FoundRefusal? Of(Summaries summaries, QueryFile file, IReadOnlyList<Parameter> parameters)
    {
        if (summaries.Refusals.TryGetValue(file, out var known))
            return known;
        var (placed, parsed) = new Walker(summaries.Model, file.Span, SchemaSearch.Caller, summaries).RefusalsAtCreate(parameters, file.Statements, null);
        var found = Level(summaries.Model, file.Statements) ?? Parsed(parsed)
            ?? summaries.Bindings.For(file.Span, SchemaSearch.Caller).Refused(file, placed);
        summaries.Refusals[file] = found;
        return found;
    }

    /// <summary>A refusal found as the text is parsed: sure whatever the definition names.</summary>
    private static FoundRefusal? Parsed(ModuleRefusal? parsed) => parsed is null ? null : new FoundRefusal(parsed, Sure: true);

    /// <summary>What refuses a body among its writes (<see cref="Walker.RefusalsAtCreate"/>); nothing for a view or inline function, which can't write.</summary>
    private static (IReadOnlyList<PlacedRefusal> Placed, ModuleRefusal? Parsed) Writes(Summaries summaries, SchemaObject module)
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

    /// <summary>What the declared level refuses in <paramref name="definition"/> at CREATE (<see cref="Typer.RefusedAtCreate"/>), or null.</summary>
    private static FoundRefusal? Level(DatabaseModel model, TSqlFragment? definition)
    {
        if (definition is null || model.CompatibilityLevel is not { } level || Typer.RefusedAtCreate(definition, level) is not var (construct, needs))
            return null;
        return new FoundRefusal(
            new ModuleRefusal(
                $"{construct} needs compatibility level {needs.Level}; at {Typer.LevelSource(model)}, {level}, SQL Server refuses it (error {needs.Errors})",
                $"raise the database's compatibility level to {needs.Level}, or write it without {construct}"),
            Sure: true);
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
