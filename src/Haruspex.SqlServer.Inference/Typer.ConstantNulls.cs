using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Whether SQL Server may fold a column a query returns to a constant NULL, which WITH RESULT SETS converts to any type where every
// other value of the column's type fails the call (11538). For that warning alone, so what isn't known to be folded or not may be, and
// nothing is said of it (observed: ResultSetGridTests.A_constant_null_and_a_path_not_taken_fail_no_call_and_any_other_null_does and
// A_constant_that_fails_to_convert_is_a_constant_null_and_a_column_that_fails_to_is_not).
internal sealed partial class Typer
{
    /// <summary>
    /// Whether an expression may be one. A variable never is, and a column is where
    /// <see cref="MayBeConstantNull(Resolution, ReadScope)"/> says. A conversion of either, or a <c>json_query</c> or <c>json_modify</c>
    /// of one with literals, is as what it reads. A <c>TRY_</c> conversion makes a NULL of any constant that doesn't convert. A CASE or
    /// an IIF may be one where a result may, and COALESCE or ISNULL where every argument may. An aggregate and a window function never
    /// are, even of a constant NULL.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it is read in.</param>
    private bool MayBeConstantNull(ScalarExpression expression, ReadScope scope) => Strip(expression) switch
    {
        VariableReference => false,
        Literal literal => literal is NullLiteral,
        ColumnReferenceExpression column => MayBeConstantNull(binder.Resolve(column, scope.Bound), scope),
        CaseExpression or IIfCall => ResultsOf(expression).Any(r => r is null || MayBeConstantNull(r, scope)),
        CoalesceExpression coalesce => coalesce.Expressions.All(e => MayBeConstantNull(e, scope)),
        CastCall cast => MayBeConstantNull(cast.Parameter, scope),
        ConvertCall convert => MayBeConstantNull(convert.Parameter, scope),
        TryCastCall cast => MayBeConstant(cast.Parameter, scope),
        TryConvertCall convert => MayBeConstant(convert.Parameter, scope),
        FunctionCall { CallTarget: null } call when call.OverClause is not null || BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is not null => false,
        FunctionCall call when ScalarNamed(call) == ScalarFunctions.IsNull => call.Parameters.All(p => MayBeConstantNull(p, scope)),
        FunctionCall { Parameters: [var document, ..] } call when ScalarNamed(call) is { } function && (function == ScalarFunctions.JsonQuery || function == ScalarFunctions.JsonModify) =>
            MayBeConstant(document, scope) || call.Parameters.Skip(1).Any(p => Strip(p) is not Literal or NullLiteral),
        _ => true,
    };

    /// <summary>
    /// Whether a column may be one. A stored or computed column, and one of a variable, a view or a function, never is, whatever it
    /// holds. One of a derived table, a CTE or a VALUES list is only where nothing gives it a type
    /// (<see cref="IsUntyped(ScalarExpression, ReadScope)"/>): its NULL is then the outer query's own.
    /// </summary>
    /// <param name="column">What the column's name resolves to.</param>
    /// <param name="scope">The scope it is read in.</param>
    private static bool MayBeConstantNull(Resolution column, ReadScope scope) => column switch
    {
        TableColumn => false,
        RelationColumn { Relation: DerivedTable or CommonTable or ValuesTable, Ordinal: >= 0 and var ordinal } read =>
            scope.Of(read.Source).Untyped is not { } untyped || ordinal >= untyped.Count || untyped[ordinal],
        // A pivot passes its input's other columns on as they are.
        RelationColumn { Relation: DerivedTable or CommonTable or ValuesTable or PivotTable or UnpivotTable } => true,
        RelationColumn => false,
        _ => true,
    };

    /// <summary>Whether it may be a constant of any value: not where it is a column or a variable, or made of them alone.</summary>
    private bool MayBeConstant(ScalarExpression expression, ReadScope scope) => Strip(expression) switch
    {
        VariableReference => false,
        ColumnReferenceExpression column => MayBeConstantNull(binder.Resolve(column, scope.Bound), scope),
        CaseExpression or IIfCall => ResultsOf(expression).Any(r => r is null || MayBeConstant(r, scope)),
        CoalesceExpression coalesce => coalesce.Expressions.Any(e => MayBeConstant(e, scope)),
        CastCall cast => MayBeConstant(cast.Parameter, scope),
        ConvertCall convert => MayBeConstant(convert.Parameter, scope),
        TryCastCall cast => MayBeConstant(cast.Parameter, scope),
        TryConvertCall convert => MayBeConstant(convert.Parameter, scope),
        _ => true,
    };

    /// <summary>
    /// Whether nothing in an expression gives it a type: a NULL written bare, or one through an operator, a CASE or a function that is of
    /// its operands' type. A conversion gives one, and so does a subquery (observed, with the forms it says nothing of).
    /// </summary>
    private bool IsUntyped(ScalarExpression expression, ReadScope scope) => Strip(expression) switch
    {
        Literal literal => literal is NullLiteral,
        VariableReference or CastCall or ConvertCall or TryCastCall or TryConvertCall or ScalarSubquery => false,
        ColumnReferenceExpression column => MayBeConstantNull(binder.Resolve(column, scope.Bound), scope),
        UnaryExpression unary => IsUntyped(unary.Expression, scope),
        BinaryExpression binary => IsUntyped(binary.FirstExpression, scope) && IsUntyped(binary.SecondExpression, scope),
        CaseExpression or IIfCall => ResultsOf(expression).All(r => r is null || IsUntyped(r, scope)),
        CoalesceExpression coalesce => coalesce.Expressions.All(e => IsUntyped(e, scope)),
        NullIfExpression nullIf => IsUntyped(nullIf.FirstExpression, scope),
        FunctionCall call => ScalarNamed(call) == ScalarFunctions.IsNull ? call.Parameters.All(p => IsUntyped(p, scope)) : call.Parameters.Any(p => IsUntyped(p, scope)),
        _ => true,
    };

    /// <summary>A CASE's or an IIF's results, null for the NULL of an <c>ELSE</c> that isn't written.</summary>
    private static IEnumerable<ScalarExpression?> ResultsOf(ScalarExpression expression) => Strip(expression) switch
    {
        SearchedCaseExpression searched => [.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression],
        SimpleCaseExpression simple => [.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression],
        IIfCall iif => [iif.ThenExpression, iif.ElseExpression],
        _ => [null],
    };

    private static BuiltInFunction? ScalarNamed(FunctionCall call) => call.CallTarget is null ? BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) : null;
}
