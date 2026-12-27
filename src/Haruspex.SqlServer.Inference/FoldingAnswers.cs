using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What the typer has worked out of each expression's folding (<c>Typer.FoldedTypes.cs</c>), so that each is asked once. A CASE's
/// folding asks its conditions about their operands several times over, and an operand may be a CASE: without the answers kept, each
/// level of nesting would multiply the work.
/// </summary>
/// <remarks>
/// An answer depends on nothing but the expression, the document (the model, the session's options and the hints) and what a set of
/// answers is for: a body created with <c>ANSI_NULLS</c> on or off (<see cref="Summaries.Folding"/>), or one reading of a function's
/// body as the server inlines it (<see cref="InlinedBody"/>). So it is the same whatever was asked before.
/// </remarks>
internal sealed class FoldingAnswers
{
    private readonly Dictionary<ScalarExpression, bool> neverFolded = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ScalarExpression, bool> nullConstants = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ScalarExpression, bool> smallNullConstants = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether an expression is never folded, asked of <paramref name="find"/> the first time.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="find">What works it out.</param>
    public bool NeverFolded(ScalarExpression expression, Func<ScalarExpression, bool> find) => Answer(neverFolded, expression, find);

    /// <summary>Whether an expression is a NULL constant, asked of <paramref name="find"/> the first time.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="find">What works it out.</param>
    public bool NullConstant(ScalarExpression expression, Func<ScalarExpression, bool> find) => Answer(nullConstants, expression, find);

    /// <summary>Whether an expression is a NULL constant if no large type is in it, asked of <paramref name="find"/> the first time.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="find">What works it out.</param>
    public bool SmallNullConstant(ScalarExpression expression, Func<ScalarExpression, bool> find) => Answer(smallNullConstants, expression, find);

    private static bool Answer(Dictionary<ScalarExpression, bool> known, ScalarExpression expression, Func<ScalarExpression, bool> find)
    {
        if (!known.TryGetValue(expression, out var answer))
            known[expression] = answer = find(expression);
        return answer;
    }
}
