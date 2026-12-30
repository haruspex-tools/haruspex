using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript;

/// <summary>What an <c>OUTPUT</c> parameter gives back, where that is less than what may be sent to it.</summary>
public static class OutputParameterTypes
{
    /// <summary>
    /// The type of the value an <c>OUTPUT</c> parameter gives back: its declared type, but a <c>binary(n)</c> or an <c>nchar(n)</c> at most n long. The server doesn't pad a short
    /// value of the parameter's own type that the procedure gives it, such as a column of <c>OPENJSON … WITH</c>, where it pads a <c>char(n)</c> (observed:
    /// <c>An_output_parameter_gives_back_a_short_binary_or_nchar_as_it_is</c>).
    /// Why: docs/decisions/0285-an-exact-length-is-a-fact-of-the-value.md.
    /// </summary>
    public static IrType Returned(IrParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return parameter.Type is IrScalar { Sql: { } sql, Facets: { Length: { IsFixed: true } length } facets } scalar
            && (sql.StartsWith("binary", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("nchar", StringComparison.OrdinalIgnoreCase))
                ? scalar with { Facets = facets with { Length = length with { IsFixed = false } } }
                : parameter.Type;
    }
}
