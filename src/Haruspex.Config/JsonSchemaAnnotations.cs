using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// A JSON Schema named in the SQL, by the extended property <c>haruspex.jsonSchema</c> on a table's column, on a procedure's or
/// function's parameter, on a CLR scalar function or on a CLR table function's column, read from scripts and packages alike
/// (<see cref="DatabaseModel.ExtendedProperties"/>). It declares what <c>columns</c>, <c>parameters</c> or <c>functions</c> in the
/// config file declares, and is recorded the same way: declared, not proven. Where both declare the same thing they must name the
/// same schema; a disagreement is an error, never a choice
/// (docs/decisions/0141-a-column-s-json-schema-may-be-named-in-the-sql.md, docs/decisions/0143-a-parameter-s-json-may-be-declared.md,
/// docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
public static class JsonSchemaAnnotations
{
    /// <summary>The extended property's name, compared ignoring case, as the server compares it in a database that ignores case (observed).</summary>
    public const string PropertyName = "haruspex.jsonSchema";

    /// <summary>
    /// The config file's declarations with the SQL's added, and the problems found. An error stops the run; a warning is an
    /// annotation haruspex doesn't read where it is (an object's, say), which declares nothing. A CLR table function's column,
    /// declared by <c>columns</c> or on the column, is a function's declaration, recorded as one.
    /// </summary>
    /// <param name="config">The config file, whose <c>columns</c>, <c>parameters</c> and folder (the schema's path is relative to it) are used.</param>
    /// <param name="model">The project, with every extended property its source sets.</param>
    /// <param name="viewSources">The table columns a view's column reads, as <see cref="ColumnDeclarationCheck"/> takes them.</param>
    /// <param name="leftOut">
    /// Where the config file is applied to a baseline (<see cref="HaruspexConfig.AppliedToBaseline"/>), each of its declarations that
    /// the baseline's SQL names another schema for: the SQL's stands, as the deployed database's own, and the config file's, which
    /// describes the release, is left out and added here rather than refused (HAR4114).
    /// </param>
    public static (IReadOnlyList<ColumnDeclaration> Columns, IReadOnlyList<ParameterDeclaration> Parameters, IReadOnlyList<FunctionDeclaration> Functions, IReadOnlyList<Diagnostic> Diagnostics) Merge(HaruspexConfig config, DatabaseModel model, Func<ObjectName, string, IReadOnlyList<string>> viewSources, ICollection<BaselineLeftOut>? leftOut = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(viewSources);
        var problems = new List<Diagnostic>();
        var columns = new List<ColumnDeclaration>(config.Columns);
        var parameters = new List<ParameterDeclaration>(config.Parameters);
        var functions = new List<FunctionDeclaration>(config.Functions);
        var files = new SchemaFiles(config.Directory, problems);
        var found = new Dictionary<Column, (ObjectName Table, List<ExtendedProperty> Adds)>(ReferenceEqualityComparer.Instance);
        var foundParameters = new Dictionary<Parameter, (ObjectName Owner, List<ExtendedProperty> Adds)>(ReferenceEqualityComparer.Instance);
        var foundFunctions = new Dictionary<ScalarFunction, List<ExtendedProperty>>(ReferenceEqualityComparer.Instance);

        foreach (var property in model.ExtendedProperties)
        {
            // A name that isn't a literal is no annotation that can be read; descriptions report it (HAR1024) if it is theirs.
            if (property.Name is not { } name || !name.Equals(PropertyName, StringComparison.OrdinalIgnoreCase))
                continue;
            switch (Target(property, model, viewSources, problems))
            {
                case (ObjectName table, Column column):
                    if (!found.TryGetValue(column, out var on))
                        found[column] = on = (table, []);
                    on.Adds.Add(property);
                    break;
                case (ObjectName owner, Parameter parameter):
                    if (!foundParameters.TryGetValue(parameter, out var onParameter))
                        foundParameters[parameter] = onParameter = (owner, []);
                    onParameter.Adds.Add(property);
                    break;
                case (_, ScalarFunction function):
                    if (!foundFunctions.TryGetValue(function, out var onFunction))
                        foundFunctions[function] = onFunction = [];
                    onFunction.Add(property);
                    break;
            }
        }

        foreach (var (column, (table, adds)) in found)
        {
            if (Reference(adds, $"{table}.{column.Name}", problems) is not var (property, reference))
                continue;
            var key = Key(table, column);
            if (ColumnSchema.Declare(files, config.Directory, key, table, column.Name, reference, property.At, problems) is not { } declared)
                continue;

            // The config file's declaration of the same column, found through the model, so that its spelling doesn't matter.
            var configured = config.Columns.FirstOrDefault(c => ReferenceEquals(ColumnDeclarationCheck.Find(c.Table, c.Column, model), column));
            if (configured is null)
            {
                columns.Add(declared);
            }
            else if (Disagreement(key, declared.Record.Schema, declared.Record.Pointer, configured.Record.Schema, configured.Record.Pointer, configured.At, property.At) is { } disagreement)
            {
                if (config.AppliedToBaseline)
                {
                    columns.Remove(configured);
                    columns.Add(declared);
                    leftOut?.Add(new BaselineLeftOut(BaselineDeclarations.Entry(configured.At, $"columns[\"{key}\"]"), configured.Record.Column, Ir.IrOverrideSetting.ColumnJson,
                        $"its SQL declares {key} to hold JSON of {Named(declared.Record.Schema, declared.Record.Pointer)}", Present: true));
                }
                else
                {
                    problems.Add(disagreement);
                }
            }
        }

        foreach (var (parameter, (owner, adds)) in foundParameters)
        {
            if (Reference(adds, $"the parameter {owner}.{parameter.Name}", problems) is not var (property, reference))
                continue;
            if (ColumnSchema.DeclareParameter(files, config.Directory, owner, parameter.Name, reference, property.At, problems) is not { } declared)
                continue;

            // The config file's declaration of the same parameter, found through the model, so that its spelling doesn't matter.
            var configured = config.Parameters.FirstOrDefault(p => ReferenceEquals(ParameterDeclarationCheck.Find(p.Owner, p.Parameter, model).Found, parameter));
            if (configured is null)
            {
                parameters.Add(declared);
            }
            else if (Disagreement(declared.Record.Parameter, declared.Record.Schema, declared.Record.Pointer, configured.Record.Schema, configured.Record.Pointer, configured.At, property.At) is { } disagreement)
            {
                if (config.AppliedToBaseline)
                {
                    parameters.Remove(configured);
                    parameters.Add(declared);
                    leftOut?.Add(new BaselineLeftOut(BaselineDeclarations.Entry(configured.At, $"parameters[\"{declared.Record.Parameter}\"]"), configured.Record.Parameter, Ir.IrOverrideSetting.ParameterJson,
                        $"its SQL declares {declared.Record.Parameter} to hold JSON of {Named(declared.Record.Schema, declared.Record.Pointer)}", Present: true));
                }
                else
                {
                    problems.Add(disagreement);
                }
            }
        }

        foreach (var (function, adds) in foundFunctions)
        {
            if (Reference(adds, function.Name.ToString(), problems) is not var (property, reference))
                continue;
            if (ColumnSchema.DeclareFunction(files, config.Directory, function.Name, reference, property.At, problems) is not { } declared)
                continue;

            // The config file's declaration of the same function, found through the model, so that its spelling doesn't matter.
            var configured = config.Functions.FirstOrDefault(f => ReferenceEquals(model.FindFunction(f.Function), function));
            if (configured is null)
            {
                functions.Add(declared);
            }
            else if (Disagreement(declared.Record.Function, declared.Record.Schema, declared.Record.Pointer, configured.Record.Schema, configured.Record.Pointer, configured.At, property.At) is { } disagreement)
            {
                if (config.AppliedToBaseline)
                {
                    functions.Remove(configured);
                    functions.Add(declared);
                    leftOut?.Add(new BaselineLeftOut(BaselineDeclarations.Entry(configured.At, $"functions[\"{declared.Record.Function}\"]"), configured.Record.Declared, Ir.IrOverrideSetting.FunctionJson,
                        $"its SQL declares {declared.Record.Function} to return JSON of {Named(declared.Record.Schema, declared.Record.Pointer)}", Present: true));
                }
                else
                {
                    problems.Add(disagreement);
                }
            }
        }

        // A CLR table function's column is declared as a column is, and recorded as what its function returns: its key names a
        // function, not a table (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
        var ofFunctions = new List<ColumnDeclaration>();
        foreach (var column in columns)
        {
            if (model.FindTable(column.Table) is not null || model.FindFunction(column.Table) is not TableFunction { Body: ClrBody } function)
                continue;
            var name = ColumnDeclarationCheck.Find(column.Table, column.Column, model)?.Name ?? column.Column;
            if (column.Unknown is null)
                functions.Add(FunctionDeclaration.OfColumn(column, function.Name, name));
            ofFunctions.Add(column);
        }

        return ([.. columns.Except(ofFunctions)], parameters, functions, problems);
    }

    /// <summary>
    /// The one annotation of a column or parameter, and the schema it names; null when there is more than one or it names none, with
    /// the problem reported.
    /// </summary>
    private static (ExtendedProperty Property, string Reference)? Reference(List<ExtendedProperty> adds, string of, List<Diagnostic> problems)
    {
        var property = adds[0];
        if (adds.Count > 1)
        {
            // The server refuses a second add (15233), and two names that differ only in case may be one.
            problems.Add(ConfigCodes.AnnotationNotRead.At(adds[1].At, $"The JSON Schema of {of} is named more than once, so which stands isn't known."));
            return null;
        }

        if (property.Value is not { Length: > 0 } reference || string.IsNullOrWhiteSpace(reference))
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {of} is named by no text: give the schema file's path, relative to the config file's folder."));
            return null;
        }

        return (property, reference);
    }

    /// <summary>HAR4114 where the SQL and the config file name different schemas for what <paramref name="key"/> names; null when they agree.</summary>
    private static Diagnostic? Disagreement(string key, string schema, string? pointer, string configuredSchema, string? configuredPointer, DiagnosticLocation configuredAt, DiagnosticLocation at) =>
        string.Equals(configuredSchema, schema, StringComparison.Ordinal) && string.Equals(configuredPointer, pointer, StringComparison.Ordinal)
            ? null
            : ConfigCodes.AnnotationDisagrees.At(
                at,
                $"{key} is declared to hold JSON of {Named(schema, pointer)} here and of {Named(configuredSchema, configuredPointer)} in the config file{(configuredAt is JsonLocation { Path: var path } ? $", at {path}" : "")}: declare it once, or name the same schema in both.");

    /// <summary>
    /// The table column, or the procedure's or function's parameter, an annotation is on; null when it isn't on one haruspex reads it
    /// on, with the problem reported: an error where it can't be read or what it is on can't hold a declaration, a warning where it is
    /// on something else, such as an object.
    /// </summary>
    private static (ObjectName Owner, object On)? Target(ExtendedProperty property, DatabaseModel model, Func<ObjectName, string, IReadOnlyList<string>> viewSources, List<Diagnostic> problems)
    {
        static bool Is(PropertyLevel level, string type) => level.Type.Equals(type, StringComparison.OrdinalIgnoreCase);
        var levels = property.Levels;
        var named = string.Join(".", levels.Select(l => l.Name));
        if (property.Unread is { } why)
        {
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema named on {(named.Length == 0 ? "the database" : named)} is passed over: {Lower(why)}"));
            return null;
        }

        if (property.Action != PropertyAction.Add)
        {
            var verb = property.Action == PropertyAction.Update ? "updated" : "dropped";
            problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {named} is {verb} here, and what stands depends on the order the scripts run: name it once, with sp_addextendedproperty."));
            return null;
        }

        if (levels is not [var schema, var owner, ..] || !Is(schema, "SCHEMA"))
        {
            problems.Add(ConfigCodes.AnnotationNotDeclarable.At(property.At, $"The JSON Schema named on {(named.Length == 0 ? "the database" : named)} isn't read: haruspex reads one on a table's column, a procedure's or function's parameter, a CLR scalar function, or a CLR table function's column only."));
            return null;
        }

        var name = new ObjectName(schema.Name, owner.Name);
        switch (levels)
        {
            case [_, _, _] when (Is(owner, "TABLE") || Is(owner, "VIEW")) && Is(levels[2], "COLUMN"):
                var column = levels[2].Name;
                if ((Is(owner, "TABLE") && model.FindTable(name) is null) || (Is(owner, "VIEW") && model.FindReadable(name) is not View))
                {
                    problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {name}.{column} is passed over: the source doesn't define {name}."));
                    return null;
                }

                if (Is(owner, "VIEW") && model.FindReadable(name) is View { Columns: { Count: > 0 } viewColumns } && !viewColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {name}.{column} is passed over: the view {name} has no column {column}."));
                    return null;
                }

                if (model.FindTable(name) is { } table && table.Column(column) is null)
                {
                    problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {name}.{column} is passed over: the table {name} has no column {column}."));
                    return null;
                }

                if (ColumnDeclarationCheck.Problem(name, column, model, viewSources) is { } problem)
                {
                    problems.Add(ConfigCodes.ColumnNotDeclarable.At(property.At, $"The JSON Schema of {name}.{column} can't be declared: {problem}"));
                    return null;
                }

                return model.FindTable(name) is { } held && held.Column(column) is { } found ? (held.Name, found) : null;
            case [_, _, var functionPart] when Is(owner, "FUNCTION") && Is(functionPart, "COLUMN"):
                if (model.FindFunction(name) is not { } function)
                {
                    problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {name}.{functionPart.Name} is passed over: the source doesn't define {name}."));
                    return null;
                }

                // A CLR table function's column reads nothing in the project, so a declaration is all that can say what it holds; a
                // T-SQL one's holds what its query returns (decision 0151).
                if (ColumnDeclarationCheck.Problem(name, functionPart.Name, model, viewSources) is { } functionProblem)
                {
                    problems.Add(ConfigCodes.ColumnNotDeclarable.At(property.At, $"The JSON Schema of {name}.{functionPart.Name} can't be declared: {functionProblem}"));
                    return null;
                }

                return ColumnDeclarationCheck.Find(name, functionPart.Name, model) is { } clrColumn ? (function.Name, clrColumn) : null;
            case [_, _] when Is(owner, "FUNCTION") && model.FindFunction(name) is ScalarFunction scalar:
                // A CLR scalar function's value is declared on the function itself: SQL Server has no level for a function's result.
                // A T-SQL one's JSON is inferred from its body, so an annotation there declares nothing (decision 0151).
                switch (FunctionDeclarationCheck.Find(name, model))
                {
                    case ({ } declarable, _):
                        return (declarable.Name, declarable);
                    case (_, var tsql) when scalar.Body is not ClrBody:
                        problems.Add(ConfigCodes.AnnotationNotDeclarable.At(property.At, $"The JSON Schema named on {named} isn't read: {tsql}"));
                        return null;
                    case (_, var notDeclarable):
                        problems.Add(ConfigCodes.FunctionNotDeclarable.At(property.At, $"The JSON Schema of {name} can't be declared: {notDeclarable}"));
                        return null;
                }
            case [_, _, var parameter] when (Is(owner, "PROCEDURE") || Is(owner, "FUNCTION")) && Is(parameter, "PARAMETER"):
                var defined = Is(owner, "PROCEDURE")
                    ? model.FindProcedure(name)?.Parameters.Any(p => p.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase))
                    : model.FindFunction(name)?.Parameters.Any(p => p.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase));
                if (defined is not true)
                {
                    problems.Add(ConfigCodes.AnnotationNotRead.At(property.At, $"The JSON Schema of {name}.{parameter.Name} is passed over: the source doesn't define {(defined is null ? name.ToString() : $"{name}.{parameter.Name}")}."));
                    return null;
                }

                var (taking, refusal) = ParameterDeclarationCheck.Find(name, parameter.Name, model);
                if (taking is null)
                {
                    problems.Add(ConfigCodes.ParameterNotDeclarable.At(property.At, $"The JSON Schema of the parameter {name}.{parameter.Name} can't be declared: {refusal}"));
                    return null;
                }

                return (model.FindProcedure(name)?.Name ?? model.FindFunction(name)?.Name ?? name, taking);
            default:
                problems.Add(ConfigCodes.AnnotationNotDeclarable.At(property.At, $"The JSON Schema named on {named} isn't read: haruspex reads one on a table's column, a procedure's or function's parameter, a CLR scalar function, or a CLR table function's column only."));
                return null;
        }
    }

    /// <summary>The column as the IR records it, <c>schema.table.column</c>, each part as the source names it, in brackets when it holds a dot or a bracket.</summary>
    private static string Key(ObjectName table, Column column) => $"{Part(table.Schema)}.{Part(table.Name)}.{Part(column.Name)}";

    private static string Part(string name) =>
        name.AsSpan().IndexOfAny('.', '[', ']') < 0 ? name : $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

    /// <summary>A declaration's schema, as its reference names it: the file, and the pointer inside it.</summary>
    private static string Named(string schema, string? pointer) => pointer is not null ? $"{schema}#{pointer}" : schema;

    private static string Lower(string sentence) => sentence.Length == 0 ? sentence : char.ToLowerInvariant(sentence[0]) + sentence[1..];
}
