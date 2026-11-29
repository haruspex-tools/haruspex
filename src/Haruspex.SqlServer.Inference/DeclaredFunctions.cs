using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The CLR functions' values and table functions' columns declared to return JSON of a schema, as shapes, each read recorded as its
/// reader's (<see cref="DeclarationReads"/>), so that an object's claims list every declaration its results may rest on
/// (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
/// <remarks>
/// Only a CLR function's are kept: the config layer refuses any other, and a T-SQL function's JSON is inferred from its body, which a
/// declaration could only contradict. A declared value is <c>nvarchar</c>, the one string type a CLR function was observed to return
/// (<c>ClrJsonObservationTests</c>), so no code page changes what it holds.
/// </remarks>
internal sealed class DeclaredFunctions
{
    private readonly Dictionary<ScalarFunction, Entry> byFunction = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Column, Entry> byColumn = new(ReferenceEqualityComparer.Instance);
    private readonly DeclarationReads reads;

    /// <summary>A declaration, and its shape once worked out.</summary>
    private sealed record Entry(DeclaredFunction Declared, SourceLocation At)
    {
        public Shape? Content { get; set; }
    }

    /// <param name="model">The model the functions are looked up in: a declaration of a function it doesn't have is never read.</param>
    /// <param name="functions">The declarations.</param>
    /// <param name="reads">Where each read is recorded.</param>
    public DeclaredFunctions(DatabaseModel model, IReadOnlyList<DeclaredFunction> functions, DeclarationReads reads)
    {
        this.reads = reads;
        foreach (var declared in functions)
        {
            switch (model.FindFunction(declared.Function))
            {
                case ScalarFunction { Body: ClrBody } scalar when declared.Column is null:
                    byFunction.TryAdd(scalar, new Entry(declared, scalar.Span.Start));
                    break;
                case TableFunction { Body: ClrBody } table when declared.Column is { } name
                    && table.Returns.Columns.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } column:
                    byColumn.TryAdd(column, new Entry(declared, column.At));
                    break;
                default:
                    // Refused by the config layer (FunctionDeclarationCheck, ColumnDeclarationCheck): never read.
                    break;
            }
        }
    }

    /// <summary>
    /// What a non-null value of <paramref name="function"/> parses to, when it is declared, and the declaration as a claim names it;
    /// null when it isn't. The read is recorded as <paramref name="reader"/>'s, the body whose query calls it.
    /// </summary>
    public (Shape Content, string Declared)? Content(ScalarFunction function, SourceSpan reader) =>
        byFunction.TryGetValue(function, out var entry) ? Read(entry, reader) : null;

    /// <summary>
    /// What a non-null value of a CLR table function's <paramref name="column"/> parses to, when it is declared; null when it isn't.
    /// The read is recorded as <paramref name="reader"/>'s, the body whose query reads it.
    /// </summary>
    public Shape? Content(Column column, SourceSpan reader) =>
        byColumn.TryGetValue(column, out var entry) ? Read(entry, reader).Content : null;

    private (Shape Content, string Declared) Read(Entry entry, SourceSpan reader)
    {
        var name = entry.Declared.Record.Declared;
        reads.Read(reader, IrOverrideSetting.FunctionJson, name);
        entry.Content ??= IrShapes.ToShape(entry.Declared.Content, entry.Declared.Types, $"The JSON {name} is declared to return", entry.At);
        return (entry.Content, name);
    }
}
