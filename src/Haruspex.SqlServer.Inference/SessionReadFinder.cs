using System.Collections.Frozen;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds the current time and the values of the session (<c>@@ROWCOUNT</c>), which the server has only when a statement runs and so never folds a <c>NULLIF</c>
/// over when it derives a type (observed: <c>A_nullif_over_the_time_or_a_value_of_the_session_is_never_folded</c>).
/// </summary>
internal sealed class SessionReadFinder : TSqlFragmentVisitor
{
    private static readonly FrozenSet<BuiltInFunction> Time = new[]
    {
        ScalarFunctions.GetDate, ScalarFunctions.GetUtcDate, ScalarFunctions.SysDateTime, ScalarFunctions.SysUtcDateTime, ScalarFunctions.SysDateTimeOffset,
    }.ToFrozenSet();

    private bool found;
    private bool chooses;

    /// <summary>
    /// Whether <paramref name="expression"/> computes its value from one of these. One that chooses between values may take another, which is
    /// a constant, so none is said to.
    /// </summary>
    public static bool Computes(ScalarExpression expression)
    {
        var finder = new SessionReadFinder();
        expression.Accept(finder);
        return finder.found && !finder.chooses;
    }

    /// <inheritdoc/>
    public override void Visit(GlobalVariableExpression node) => found = true;

    /// <inheritdoc/>
    public override void Visit(ParameterlessCall node) => found |= node.ParameterlessCallType == ParameterlessCallType.CurrentTimestamp;

    /// <inheritdoc/>
    public override void Visit(FunctionCall node)
    {
        var named = node.CallTarget is null ? BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar) : null;
        found |= named is not null && Time.Contains(named);
        chooses |= named is null || named == ScalarFunctions.IsNull || named == ScalarFunctions.Choose;
    }

    /// <inheritdoc/>
    public override void Visit(CaseExpression node) => chooses = true;

    /// <inheritdoc/>
    public override void Visit(IIfCall node) => chooses = true;

    /// <inheritdoc/>
    public override void Visit(CoalesceExpression node) => chooses = true;

    /// <inheritdoc/>
    public override void Visit(NullIfExpression node) => chooses = true;
}
