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
/// server parses before it resolves. Then the definition's own refusals as binding finds them (<see cref="Binder.Refused(Procedure)"/>).
/// </remarks>
internal static class ModuleRefusals
{
    /// <summary>The first refusal of <paramref name="module"/>, or null.</summary>
    /// <param name="model">The project, whose declared level counts.</param>
    /// <param name="binder">A binder of the run, which binds the module's own text.</param>
    /// <param name="module">A view, function, procedure or trigger.</param>
    public static FoundRefusal? Of(DatabaseModel model, Binder binder, SchemaObject module) =>
        Level(model, Definition(module)) ?? module switch
        {
            View view => binder.Refused(view),
            Function function => binder.Refused(function),
            Procedure procedure => binder.Refused(procedure),
            Trigger trigger => binder.Refused(trigger),
            _ => null,
        };

    /// <summary>The first refusal of <paramref name="file"/>, or null.</summary>
    /// <param name="model">The project, whose declared level counts.</param>
    /// <param name="binder">The file's binder.</param>
    /// <param name="file">A query file.</param>
    public static FoundRefusal? Of(DatabaseModel model, Binder binder, QueryFile file) =>
        Level(model, file.Statements) ?? binder.Refused(file);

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
