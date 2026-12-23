using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// An operand's type as SQL Server checks it when it creates a module (<see cref="OperandTypes"/>): a built-in type, or the NULL
/// literal, which has none.
/// </summary>
/// <param name="Type">The type; null for the NULL literal.</param>
/// <param name="Declared">
/// Whether its length, precision and scale are the server's too: a column's, a variable's or a cast's. Another's may be a bound,
/// except that <c>max</c> is always <c>max</c>.
/// </param>
internal sealed record OperandType(ScalarType? Type, bool Declared)
{
    /// <summary>The NULL literal.</summary>
    public static OperandType Null { get; } = new(null, true);

    /// <summary>The type as a message names it: <c>decimal(9,2)</c> where that is known, else <c>decimal</c>.</summary>
    public string Text => Type switch
    {
        null => "NULL",
        _ when Declared => Type.Text,
        { IsMax: true } => $"{Type.Type.Name}(max)",
        _ => Type.Type.Name,
    };

    /// <summary>The types <c>CAST</c> converts it to; a NULL literal to any.</summary>
    public IEnumerable<ScalarType> Converted() =>
        BuiltInType.All
            .Where(to => Type is not { Type: var from } || ConversionChart.Of(from, to) is ConversionKind.Implicit or ConversionKind.Explicit)
            .Select(ScalarType.Of);
}
