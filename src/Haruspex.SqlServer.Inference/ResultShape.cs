using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <param name="AbsentBecause">Why the result can arrive with no value at all (see <see cref="IrResult.AbsentBecause"/>).</param>
/// <param name="Cardinality">How many rows its query returns when it runs (see <see cref="IrResult.Cardinality"/>).</param>
internal sealed record ResultShape(IrEncoding Encoding, Shape Shape, EquatableArray<IrNullReason> AbsentBecause, IrCardinality Cardinality = IrCardinality.Many)
{
    /// <summary>
    /// Why the result set may be missing from what arrives (see <see cref="IrResult.MissingBecause"/>): a statement that may not run,
    /// or a declaration that says it may be absent. Empty when every path that reaches its place returns it.
    /// </summary>
    public EquatableArray<IrNullReason> MissingBecause { get; init; } = [];

    /// <summary>
    /// Why the procedure's results can't be listed because of this result, when they can't: a JSON result whose text is not JSON
    /// for some callers, which no reader of the results could parse (<see cref="Typer.Result"/>). Null for every other result.
    /// </summary>
    public UnknownShape? ResultsUnknown { get; init; }

    /// <summary>
    /// The warning that its row has columns without a name (<see cref="Typer.UnnamedWarning"/>), which the walk gives where the rows
    /// reach a client; null for a result without one.
    /// </summary>
    public Diagnostic? Unnamed { get; init; }

    /// <summary>
    /// The note that a scan costs it the claim of one row at most (<see cref="RepeatedRows"/>), which the walk gives where the rows reach a
    /// client; null for any other result.
    /// </summary>
    public Diagnostic? RepeatedBy { get; init; }

    /// <summary>
    /// The <c>FOR JSON</c> clause that writes several objects without an array if the result has more than one row
    /// (<see cref="SeveralObjects"/>), which the walk warns of unless <c>SET ROWCOUNT</c> bounds it; null for any other result.
    /// </summary>
    public SourceLocation? Several { get; init; }
}
