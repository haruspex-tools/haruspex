using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// JSON text a CLR function returns, declared to be of a schema (0.40): a CLR scalar function's value, by the config file's
/// <c>functions</c> or the extended property <c>haruspex.jsonSchema</c> on the function, or a CLR table function's column, by
/// <c>columns</c> or the extended property on the column. The function's code is not in the project, so nothing else can say what
/// the text holds: a claim about the .NET method, which the generated code checks on every value. It says nothing of NULL, which
/// stays the value's own. Recorded so that a reader can tell what was declared from what was inferred, and so that a change to a
/// schema file is a change to the document. Why: docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md.
/// </summary>
/// <param name="Function">
/// The function, as <c>schema.function</c>, each part as the source names it, in brackets when it holds a dot or a bracket.
/// </param>
/// <param name="Column">The table function's column, as the source names it; null for a scalar function's value.</param>
/// <param name="Schema">
/// The schema file, relative to the folder of the config file that declares it and <c>/</c>-separated, so the same on every machine.
/// </param>
/// <param name="Pointer">The JSON Pointer into the file of the schema used (<c>/$defs/plan</c>), or null for the whole file.</param>
/// <param name="Files">
/// The SHA-256 of every schema file the declaration read, by path, as <see cref="IrColumnDeclaration.Files"/> gives them.
/// </param>
public sealed record IrFunctionDeclaration(string Function, string? Column, string Schema, string? Pointer, EquatableMap<string, string> Files)
{
    /// <summary>
    /// What it declares, as a claim's <see cref="IrOverride.Via"/> names it: <c>schema.function</c> for a scalar function's value,
    /// <c>schema.function.column</c> for a table function's column, the column in brackets when it holds a dot or a bracket.
    /// </summary>
    public string Declared => Column is null
        ? Function
        : $"{Function}.{(Column.AsSpan().IndexOfAny('.', '[', ']') < 0 ? Column : $"[{Column.Replace("]", "]]", StringComparison.Ordinal)}]")}";
}
