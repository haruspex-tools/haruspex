using System.Diagnostics.CodeAnalysis;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Config;

/// <summary>
/// JSON a CLR function is declared to return, translated into the IR: a scalar function's value (<c>functions["rest.get_plan"].jsonSchema</c>,
/// or the extended property <c>haruspex.jsonSchema</c> on the function), or a table function's column (<c>columns</c>, or the
/// property on the column). The .NET code is not in the project, so this is a claim about it, which every call takes as what the
/// text holds and the generated code checks (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
/// <param name="Function">The function, as the key names it.</param>
/// <param name="Column">The table function's column, as the key writes it; null for a scalar function's value.</param>
/// <param name="Content">What a non-null value parses to.</param>
/// <param name="Types">The object types <paramref name="Content"/> refers to.</param>
/// <param name="Record">The declaration as the IR records it: what it declares, the schema file and pointer, and every file's hash.</param>
/// <param name="At">Where the declaration is written: in the config file, or in the SQL (<see cref="JsonSchemaAnnotations"/>).</param>
public sealed record FunctionDeclaration(ObjectName Function, string? Column, IrType Content, EquatableMap<string, IrObjectType> Types, IrFunctionDeclaration Record, DiagnosticLocation At)
{
    /// <summary>
    /// The function a key of <c>functions</c> names, as <c>schema.function</c>, each part in brackets when it holds a dot or a
    /// bracket, as for <c>columns</c> (<see cref="ColumnDeclaration.TryParseKey"/>); or why the key is not one.
    /// </summary>
    public static bool TryParseKey(string key, out ObjectName function, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(key);
        function = default;
        if (!ColumnDeclaration.TryParseParts(key, out var parts, out problem))
            return false;
        if (parts.Count != 2 || parts.Any(p => p.Length == 0))
        {
            problem = $"'{key}' is not a function named schema.function; write a part that holds a dot in brackets, as [a.b].";
            return false;
        }

        function = new ObjectName(parts[0], parts[1]);
        return true;
    }

    /// <summary>The key the IR records a function by, <c>schema.function</c>, each part as given, in brackets when it holds a dot or a bracket.</summary>
    public static string Key(ObjectName function) => $"{Part(function.Schema)}.{Part(function.Name)}";

    /// <summary>The declaration of a CLR table function's column a <c>columns</c> entry or an annotation on the column makes.</summary>
    /// <param name="declared">The column's declaration, its schema read as a column's.</param>
    /// <param name="function">The function, as the model names it.</param>
    /// <param name="column">The column, as the function's declaration names it.</param>
    internal static FunctionDeclaration OfColumn(ColumnDeclaration declared, ObjectName function, string column) =>
        new(function, column, declared.Content, declared.Types, new IrFunctionDeclaration(Key(function), column, declared.Record.Schema, declared.Record.Pointer, declared.Record.Files), declared.At);

    private static string Part(string name) =>
        name.AsSpan().IndexOfAny('.', '[', ']') < 0 ? name : $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";
}
