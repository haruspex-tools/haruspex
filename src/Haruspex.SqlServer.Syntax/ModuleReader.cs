using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// Reads the definitions ScriptDom parsed into the model's modules and synonyms: a procedure, a function of each kind, a
/// view, a trigger. What each keeps of the syntax is its body and its expressions; its name, parameters, return type and
/// options become model values, so that no reader of the model needs ScriptDom to know what an object is.
/// </summary>
public static class ModuleReader
{
    /// <summary>A procedure, from its <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER PROCEDURE</c>.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static Procedure Procedure(ProcedureStatementBody definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var span = SyntaxReader.Span(file, definition);
        var name = SyntaxReader.Name(definition.ProcedureReference.Name);
        return new Procedure(
            name,
            span,
            Parameters(definition.Parameters, span, name.Schema),
            Body(definition.StatementList, definition.MethodSpecifier))
        {
            RunsAsAnother = RunsAsAnother(definition.Options, definition.StatementList),
            Numbered = definition.ProcedureReference.Number is not null,
            IsSchemaBound = definition.Options?.Any(o => o.OptionKind == ProcedureOptionKind.SchemaBinding) == true,
        };
    }

    /// <summary>
    /// A function, from its <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER FUNCTION</c>: scalar, inline or
    /// multi-statement, by what it returns.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static Function Function(FunctionStatementBody definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var span = SyntaxReader.Span(file, definition);
        var name = SyntaxReader.Name(definition.Name);
        var parameters = Parameters(definition.Parameters, span, name.Schema);
        Function function = definition.ReturnType switch
        {
            ScalarFunctionReturnType scalar => new ScalarFunction(name, span, parameters, SyntaxReader.Type(scalar.DataType, name.Schema), Body(definition.StatementList, definition.MethodSpecifier))
            {
                ReturnsNullOnNullInput = definition.Options?.Any(o => o.OptionKind == FunctionOptionKind.ReturnsNullOnNullInput) == true,
            },
            SelectFunctionReturnType inline => new InlineFunction(name, span, parameters, inline.SelectStatement)
            {
                Options = new(
                    definition.Options?.Any(o => o.OptionKind == FunctionOptionKind.SchemaBinding) == true,
                    definition.Options?.Any(o => o.OptionKind != FunctionOptionKind.SchemaBinding) == true),
            },
            TableValuedFunctionReturnType table => new TableFunction(name, span, parameters, ReturnTable(name, table.DeclareTableVariableBody, span), Body(definition.StatementList, definition.MethodSpecifier)),

            // ScriptDom's three kinds of return are all T-SQL has.
            _ => throw new ArgumentException($"{name} returns {definition.ReturnType?.GetType().Name ?? "nothing"}, which is not a kind of function.", nameof(definition)),
        };
        return function with
        {
            RunsAsAnother = RunsAsAnother(definition.Options, definition.StatementList),
            IsSchemaBound = definition.Options?.Any(o => o.OptionKind == FunctionOptionKind.SchemaBinding) == true,
        };
    }

    /// <summary>A view, from its <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER VIEW</c>.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static View View(ViewStatementBody definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new View(
            SyntaxReader.Name(definition.SchemaObjectName),
            SyntaxReader.Span(file, definition),
            [.. definition.Columns.Select(c => c.Value)],
            definition.SelectStatement)
        {
            IsSchemaBound = definition.ViewOptions.Any(o => o.OptionKind == ViewOptionKind.SchemaBinding),
            Options = new(
                definition.ViewOptions.Any(o => o.OptionKind == ViewOptionKind.SchemaBinding),
                definition.IsMaterialized // cspell:disable-line (ScriptDom's name)
                    || definition.ViewOptions.Any(o => o.OptionKind != ViewOptionKind.SchemaBinding),
                definition.WithCheckOption),
        };
    }

    /// <summary>
    /// A DML trigger, from its <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER TRIGGER</c>; null for a DDL or logon trigger
    /// (<see cref="DdlTrigger"/>), which no DML fires.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static Trigger? Trigger(TriggerStatementBody definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.TriggerObject is not { TriggerScope: TriggerScope.Normal, Name: { } on })
            return null;
        var events = DmlEvents.None;
        foreach (var action in definition.TriggerActions)
        {
            events |= action.TriggerActionType switch
            {
                TriggerActionType.Insert => DmlEvents.Insert,
                TriggerActionType.Update => DmlEvents.Update,
                TriggerActionType.Delete => DmlEvents.Delete,
                _ => DmlEvents.None,
            };
        }

        var parent = SyntaxReader.Name(on);

        // A trigger is in its table's schema, whatever its own name says.
        var name = new ObjectName(parent.Schema, definition.Name.BaseIdentifier.Value);
        return new Trigger(name, SyntaxReader.Span(file, definition), parent, definition.TriggerType == TriggerType.InsteadOf, events, Body(definition.StatementList, definition.MethodSpecifier))
        {
            RunsAsAnother = RunsAsAnother(definition.Options, definition.StatementList),
            IsSchemaBound = definition.Options?.Any(o => o.OptionKind == TriggerOptionKind.SchemaBinding) == true,
        };
    }

    /// <summary>
    /// A trigger on the database or the server, from its <c>CREATE</c>, <c>CREATE OR ALTER</c> or <c>ALTER TRIGGER</c>; null for a
    /// DML trigger (<see cref="Trigger"/>).
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static DdlTrigger? DdlTrigger(TriggerStatementBody definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.TriggerObject is not { TriggerScope: TriggerScope.Database or TriggerScope.AllServer } on)
            return null;
        var events = DdlEvents.None;
        foreach (var action in definition.TriggerActions)
        {
            events |= action switch
            {
                { TriggerActionType: TriggerActionType.LogOn } => DdlEvents.None,
                { EventTypeGroup: EventTypeContainer named } => DdlEventTypes.Covered((int)named.EventType),
                { EventTypeGroup: EventGroupContainer group } => DdlEventTypes.Covered((int)group.EventGroup),
                _ => DdlEvents.Any,
            };
        }

        return new DdlTrigger(definition.Name.BaseIdentifier.Value, SyntaxReader.Span(file, definition), on.TriggerScope == TriggerScope.AllServer, events, Body(definition.StatementList, definition.MethodSpecifier))
        {
            RunsAsAnother = RunsAsAnother(definition.Options, definition.StatementList),
        };
    }

    /// <summary>
    /// Whether a module's options include <c>EXECUTE AS</c> anyone but the caller, or its body runs an <c>EXECUTE AS</c>
    /// statement of anyone but the caller (<see cref="Module.RunsAsAnother"/>). A package keeps the clause in the module's
    /// header, which is read here too.
    /// </summary>
    private static bool RunsAsAnother(IEnumerable<TSqlFragment>? options, StatementList? body) =>
        options?.Any(o => o switch
        {
            ExecuteAsProcedureOption procedure => procedure.ExecuteAs.ExecuteAsOption != ExecuteAsOption.Caller,
            ExecuteAsFunctionOption function => function.ExecuteAs.ExecuteAsOption != ExecuteAsOption.Caller,
            ExecuteAsTriggerOption trigger => trigger.ExecuteAsClause.ExecuteAsOption != ExecuteAsOption.Caller,
            _ => false,
        }) == true || (body is not null && Impersonations.In(body));

    /// <summary>Finds an <c>EXECUTE AS</c> statement of anyone but the caller in a body.</summary>
    private sealed class Impersonations : TSqlFragmentVisitor
    {
        private bool found;

        public static bool In(StatementList body)
        {
            var visitor = new Impersonations();
            body.Accept(visitor);
            return visitor.found;
        }

        public override void Visit(ExecuteAsStatement node) => found |= node.ExecuteContext.Kind != ExecuteAsOption.Caller;
    }

    /// <summary>A synonym, from its <c>CREATE SYNONYM</c>.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in, relative to the source root.</param>
    public static Synonym Synonym(CreateSynonymStatement definition, string file)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var target = definition.ForName;
        return new Synonym(
            SyntaxReader.Name(definition.Name),
            SyntaxReader.Span(file, definition),
            new SynonymTarget(target.ServerIdentifier?.Value, target.DatabaseIdentifier?.Value, target.SchemaIdentifier?.Value, target.BaseIdentifier.Value, FragmentText.OneLine(target)));
    }

    /// <summary>A procedure's or function's parameters, in declaration order.</summary>
    /// <param name="parameters">The parameters as ScriptDom parsed them.</param>
    /// <param name="within">The span of the definition they are in.</param>
    /// <param name="moduleSchema">
    /// The schema of the procedure or function, where a type named without a schema is looked for before <c>dbo</c>; null for a
    /// query file's declared parameters, which have no module.
    /// </param>
    public static EquatableArray<Parameter> Parameters(IEnumerable<ProcedureParameter> parameters, SourceSpan within, string? moduleSchema)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return
        [
            .. parameters.Select(p => new Parameter(p.VariableName.Value, SyntaxReader.Type(p.DataType, moduleSchema), p.Modifier == ParameterModifier.Output, p.Value, within.At(p))
            {
                IsReadOnly = p.Modifier == ParameterModifier.ReadOnly,
                IsNotNull = p.Nullable is { Nullable: false },
            }),
        ];
    }

    /// <summary>What a definition runs: its statements, a CLR method, or nothing when it has neither.</summary>
    private static ModuleBody Body(StatementList? statements, MethodSpecifier? method) => (statements, method) switch
    {
        (_, { } clr) => new ClrBody(clr.AssemblyName.Value, clr.ClassName.Value, clr.MethodName?.Value),
        ({ } sql, null) => new SqlBody(sql),
        (null, null) => new NoBody(),
    };

    /// <summary>
    /// The table a multi-statement function returns: its variable's declaration, read as any table variable's is. A CLR
    /// function declares its table with no variable, so its table is named as the function is.
    /// </summary>
    private static DeclaredTable ReturnTable(ObjectName function, DeclareTableVariableBody declaration, SourceSpan within) =>
        SyntaxReader.Declared(declaration.VariableName?.Value ?? function.ToString(), declaration.Definition, within.Within(declaration), function.Schema);
}
