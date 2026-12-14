using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// The number a procedure is defined or called by (<c>dbo.p;2</c>). No number and number 1, however it is written (<c>;01</c>), are
/// one procedure, which <c>dbo.p</c> names; every other number is a procedure of its own with its own parameters and results
/// (observed: <c>NumberedProcedureObservationTests</c>).
/// </summary>
public static class ProcedureNumber
{
    /// <summary>The number <paramref name="reference"/> gives, as written, when it isn't number 1; null when it means the procedure itself.</summary>
    public static string? Other(ProcedureReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.Number is { Value: var written } && !IsOne(written) ? written : null;
    }

    /// <summary>Whether a number as written is 1.</summary>
    public static bool IsOne(string number) => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value == 1;
}
