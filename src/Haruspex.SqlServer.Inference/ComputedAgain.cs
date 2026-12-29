using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The call that makes a value one the server may compute again (<see cref="Value.ComputedAgain"/>): a CLR scalar function's, or a
/// T-SQL scalar function's that reaches one. The server copies such a call into a filter and the select list, and runs it for each,
/// when the method is marked deterministic, whether it is or not, so a filter that tested the value proves nothing of what is read
/// (decision 0150; observed in <c>ComputedAgainObservationTests</c>).
/// </summary>
/// <param name="Call">The call as written, <c>inv.next_reading(m.id)</c>.</param>
/// <param name="At">Where it is written.</param>
/// <param name="Reaches">
/// The CLR scalar function it reaches when it isn't one itself, through the T-SQL functions, views and tables it reads; or why a
/// body can't be read. Null when the call is a CLR function's.
/// </param>
internal sealed record ComputedAgain(string Call, SourceLocation At, string? Reaches)
{
    /// <summary>Whether the source doesn't hold the function called, or the one reached, which may then be a CLR function.</summary>
    public bool IsUnread { get; init; }

    /// <summary>Whether it is no CLR function's, but any call that may give another value each time, in a list that reads no table (<see cref="Value.Differs"/>).</summary>
    public bool IsListed { get; init; }

    /// <summary>The reason a value tested by a filter, a branch or <c>COALESCE</c> is still nullable, naming the call.</summary>
    public IrNullReason Reason => new(IrNullRule.ComputedAgain, At.ToString())
    {
        Detail = IsListed
            ? $"{Call} isn't known to give the same value each time. SQL Server may compute a value of a UNION ALL or a VALUES list that reads no table again after a filter or test of the value, so the test proves nothing of what is read."
            : Reaches is null && IsUnread
            ? $"{Call} calls a function the source doesn't hold, which may be a CLR function. SQL Server may run one again after a filter or test of the value, so the test proves nothing of what is read."
            : IsUnread
            ? $"{Call} reaches {Reaches}. SQL Server may run one again after a filter or test of the value, so the test proves nothing of what is read."
            : Reaches is null
            ? $"{Call} calls a CLR function, which SQL Server may run again after a filter or test of the value, so the test proves nothing of what is read."
            : $"{Call} reaches the CLR function {Reaches}, which SQL Server may run again after a filter or test of the value, so the test proves nothing of what is read.",
    };
}
