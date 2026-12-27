using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The scalar functions the server puts in their caller's place, which it then folds as if their body's expression were written there.
internal sealed partial class Typer
{
    /// <summary>The compatibility level from which the server inlines a scalar function.</summary>
    private const int InlinedFunctionsLevel = 150;

    /// <summary>
    /// Whether <paramref name="call"/>, one of whose arguments is never folded, may be folded all the same, as a call of a user's
    /// scalar function the server inlines. Only a body of one RETURN, after nothing but DECLAREs that give no value, is ever folded:
    /// there a parameter stands for its argument and a variable is NULL. Any other statement stops the folding, even before
    /// <c>RETURN 2</c>, and a CLR function is never inlined. A function the project doesn't show may be folded, as may one called with
    /// its database's name (<c>A_scalar_function_called_with_its_databases_name_is_folded_too</c>), which can't be told here from a column's method (observed:
    /// <c>A_scalar_function_the_server_inlines_is_folded_from_level_150_where_its_one_return_is</c>). The server inlines from
    /// <see cref="InlinedFunctionsLevel"/>, by the level of the query that calls it (<see cref="QueryLevels"/>). The describe functions don't show it: they give the type of
    /// the call as if it weren't inlined.
    /// </summary>
    private bool MayFoldInlined(FunctionCall call)
    {
        if (call.CallTarget is not MultiPartIdentifierCallTarget)
            return false;
        if (summaries.Levels.Inlining(call) is { NeverInlines: true } or { Level: < InlinedFunctionsLevel })
            return false;
        if (summaries.OperandTypes.Called(call) is not { } function)
            return true;
        if (function.Body is ClrBody)
            return false;
        if (function.Body is not SqlBody body)
            return true;
        if (OnlyReturned(body.Statements) is not { } returned)
            return false;

        // The arguments are read before the body's variables are set, since they are the caller's.
        var given = new Dictionary<LocalName, InlinedVariable>();
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            given[new LocalName(function.Parameters[i].Name)] = i >= call.Parameters.Count ? InlinedVariable.MayFold
                : NeverFolded(call.Parameters[i]) ? InlinedVariable.NeverFolded
                : NeverFoldedOrNotNullLiteral(call.Parameters[i]) ? InlinedVariable.NotNullLiteral
                : InlinedVariable.MayFold;
        }

        summaries.Inlined = new InlinedBody(given);
        try
        {
            return !NeverFolded(returned);
        }
        finally
        {
            summaries.Inlined = null;
        }
    }

    /// <summary>
    /// What <paramref name="variable"/> is: never folded, but in the body of a function being inlined what its argument is, and one
    /// the body declares, and never sets, a NULL that may be folded.
    /// </summary>
    private InlinedVariable InlinedAs(VariableReference variable) =>
        summaries.Inlined is not { } inlined ? InlinedVariable.NeverFolded
        : inlined.Parameters.TryGetValue(new LocalName(variable.Name), out var given) ? given
        : InlinedVariable.MayFold;

    /// <summary>
    /// Whether <paramref name="call"/> is in the body of a function being inlined and calls another the project shows: never folded
    /// there, whatever its arguments (observed: <c>RETURN dbo.two(2)</c>).
    /// </summary>
    private bool CalledWhileInlined(FunctionCall call) => summaries.Inlined is not null && summaries.OperandTypes.Called(call) is not null;

    /// <summary>
    /// Whether <paramref name="expression"/> is the current time, or a cast of it, in the body of a function being inlined: the server
    /// doesn't inline one that reads the time, unless constants decide past it (observed:
    /// <c>A_scalar_function_that_compares_with_the_time_is_never_folded</c>).
    /// </summary>
    private bool TimeWhileInlined(ScalarExpression expression) => summaries.Inlined is not null && Strip(expression) switch
    {
        CastCall cast => TimeWhileInlined(cast.Parameter),
        ConvertCall { Style: null } convert => TimeWhileInlined(convert.Parameter),
        ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentTimestamp } => true,
        FunctionCall { CallTarget: null } call => BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } named
            && (named == ScalarFunctions.GetDate || named == ScalarFunctions.GetUtcDate || named == ScalarFunctions.SysDateTime
                || named == ScalarFunctions.SysUtcDateTime || named == ScalarFunctions.SysDateTimeOffset),
        _ => false,
    };

    /// <summary>What a body returns that is one RETURN after nothing but DECLAREs with no value, in blocks or not; null for any other.</summary>
    private static ScalarExpression? OnlyReturned(StatementList body)
    {
        var statements = Flat(body).ToList();
        return statements is [.. var before, ReturnStatement { Expression: { } returned }]
            && before.All(s => s is DeclareVariableStatement declare && declare.Declarations.All(d => d.Value is null)) ? returned : null;

        static IEnumerable<TSqlStatement> Flat(StatementList list) =>
            list.Statements.SelectMany(s => s is BeginEndBlockStatement block ? Flat(block.StatementList) : [s]);
    }
}
