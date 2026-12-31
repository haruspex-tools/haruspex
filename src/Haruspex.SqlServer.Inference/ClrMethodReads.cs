using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using CallTarget = Microsoft.SqlServer.TransactSql.ScriptDom.CallTarget;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds the calls of the methods of <c>geography</c>, <c>geometry</c> and <c>hierarchyid</c>, and the reads of their properties, and what type each gives (<see cref="TypeMethods"/>;
/// observed: <c>ClrValueObservationTests</c>; docs/decisions/0301).
/// </summary>
/// <remarks>
/// The instance is a value whose type is known, a column among them. Where a function has the name and the number of arguments of a method that the column's type has, in a schema named like the column, or in a
/// database named like its source, the server refuses the call as ambiguous (327; observed: <c>A_method_hides_a_function_only_by_its_exact_name_and_arguments</c>), so it is the method's or nothing.
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="model">The database.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="read">
/// What gives the type of a column that <paramref name="types"/> doesn't know, by where it is read: one of a temporary table, whose columns are the walk's to know. It is null where the answer is for a refusal, which rests on the
/// project's text alone.
/// </param>
internal sealed class ClrMethodReads(OperandTypes types, DatabaseModel model, Binder binder, Func<ColumnReferenceExpression, BuiltInType?>? read = null)
{
    /// <summary>The type of a call or a property; null for one that isn't known to be of a CLR value or type.</summary>
    /// <param name="value">The call or property.</param>
    /// <param name="scope">The scope it stands in.</param>
    public ScalarType? TypeOf(PrimaryExpression value, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(scope);
        return value switch
        {
            FunctionCall { CallTarget: UserDefinedTypeCallTarget type } call => TypeMethods.Named(type.SchemaObjectName) is { } on && TypeMethods.IsStatic(on, call.FunctionName.Value, call.Parameters.Count) ? ScalarType.Of(on) : null,
            FunctionCall call => CallClauses.Of(call) == Clause.None && Instance(call.CallTarget, scope) is { } on ? TypeMethods.GivenBy(on, call.FunctionName.Value, call.Parameters.Count) : null,
            UserDefinedTypePropertyAccess { CallTarget: UserDefinedTypeCallTarget type, PropertyName.Value: "Null" } => TypeMethods.Named(type.SchemaObjectName) is { } on ? ScalarType.Of(on) : null,
            UserDefinedTypePropertyAccess property => Instance(property.CallTarget, scope) is { } on ? TypeMethods.GivenBy(on, property.PropertyName.Value) : null,
            _ => null,
        };
    }

    /// <summary>The type of an expression, a temporary table's column and what its methods give among them; null where it isn't known.</summary>
    /// <param name="value">The expression.</param>
    /// <param name="scope">The scope it stands in.</param>
    public ScalarType? Of(ScalarExpression value, QueryScope scope) => types.Of(value, scope, binder)?.Type ?? (read is null ? null : Typer.Strip(value) switch
    {
        ColumnReferenceExpression column => read(column) is { } type ? ScalarType.Of(type) : null,
        FunctionCall call => types.Called(call) is null ? TypeOf(call, scope) : null,
        UserDefinedTypePropertyAccess property => TypeOf(property, scope),
        _ => null,
    });

    /// <summary>
    /// Whether <c>FOR JSON</c> may refuse a value of no known type for the CLR type it is of, so that nothing is known of what it writes.
    /// <list type="bullet">
    /// <item>What a method that isn't known gives of a <c>geography</c>, <c>geometry</c> or <c>hierarchyid</c>, which the server refuses to call (6506).</item>
    /// <item>What a method that gives a spatial value of either type does (13604), of a column of a source whose columns aren't known. A call written like it may be of a function in another database,
    /// whose value is written (observed: <c>SeveralObjectsObservationTests.A_function_named_like_a_spatial_method_gives_what_for_json_writes</c>).</item>
    /// <item>A value of a CLR type of the project's own (13604), and what any method or property of one gives, which only the assembly says the type of (observed:
    /// <c>SeveralObjectsObservationTests.What_a_method_of_the_project_s_own_type_gives_may_be_refused_by_for_json</c>).</item>
    /// </list>
    /// </summary>
    /// <param name="value">The value, without brackets around it.</param>
    /// <param name="scope">The scope it stands in.</param>
    public bool MayBeRefused(ScalarExpression value, QueryScope scope) => value switch
    {
        FunctionCall { CallTarget: { } target } call => types.Called(call) is null && TypeOf(call, scope) is null
            && (target is UserDefinedTypeCallTarget || Instance(target, scope) is { Family: TypeFamily.Clr } || IsOwnTypes(target, scope)
                || (TypeMethods.GivesSpatial(call.FunctionName.Value, call.Parameters.Count) && MayBeSpatial(target, scope))),
        UserDefinedTypePropertyAccess property => TypeOf(property, scope) is null && (property.CallTarget is UserDefinedTypeCallTarget || IsOwnTypes(property.CallTarget, scope)),
        _ => DeclaredType(value, scope) is { } type && SchemaRules.ResolveClrType(model, type) is not null,
    };

    /// <summary>Whether a call is on a value of a CLR type of the project's own, as far as is known: only such a type, <c>xml</c> and the system's have methods, so it is of one where the type isn't known.</summary>
    private bool IsOwnTypes(CallTarget? target, QueryScope scope)
    {
        var instance = target switch
        {
            ExpressionCallTarget { Expression: var expression } => Typer.Strip(expression),
            MultiPartIdentifierCallTarget { MultiPartIdentifier: var parts } => Typer.AsColumn(parts),
            _ => null,
        };
        if (instance is null || Of(instance, scope) is not null)
            return false;
        return DeclaredType(instance, scope) is not null
            || (model.UserTypes.Any(t => t is ClrType) && (instance is not ColumnReferenceExpression column || binder.Resolve(column, scope) is TableColumn or RelationColumn));
    }

    /// <summary>The type a table's column or a variable is declared with; null for any other value.</summary>
    private SqlType? DeclaredType(ScalarExpression value, QueryScope scope) => value switch
    {
        ColumnReferenceExpression column => binder.Resolve(column, scope) is TableColumn { Column.Type: var type } ? type : null,
        VariableReference variable => Binder.Resolve(variable, scope.Names) switch
        {
            LocalVariable local => local.Type,
            ParameterVariable parameter => parameter.Parameter.Type,
            _ => null,
        },
        _ => null,
    };

    /// <summary>Whether an instance is a column of a source whose columns aren't known, or what a method gives of one that <see cref="MayBeRefused"/> holds of.</summary>
    private bool MayBeSpatial(CallTarget target, QueryScope scope) => target switch
    {
        MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: > 1 } parts } => Typer.AsColumn(parts) is { } column && IsOfUnknownSource(column, scope),
        ExpressionCallTarget { Expression: var instance } => Typer.Strip(instance) is ColumnReferenceExpression column ? IsOfUnknownSource(column, scope) : MayBeRefused(Typer.Strip(instance), scope),
        _ => false,
    };

    private bool IsOfUnknownSource(ColumnReferenceExpression column, QueryScope scope) => binder.Resolve(column, scope) is UnlistedColumn or UnboundSource;

    /// <summary>Whether a call is an aggregate of a CLR type, <c>geography::UnionAggregate(…)</c>.</summary>
    /// <param name="call">A call.</param>
    public static bool IsAggregate(FunctionCall call) => call.CallTarget is UserDefinedTypeCallTarget && TypeMethods.IsAggregate(call.FunctionName.Value);

    /// <summary>The column a call is written on, <c>p.place</c> in <c>p.place.STBuffer(1)</c>; null for any other instance.</summary>
    /// <param name="call">A call.</param>
    public static ColumnReferenceExpression? Column(FunctionCall call) => call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: 1 or 2 } parts } ? Typer.AsColumn(parts) : null;

    private ScalarType? Instance(CallTarget? target, QueryScope scope) => target switch
    {
        ExpressionCallTarget { Expression: var instance } => Of(instance, scope),
        MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: 1 or 2 } parts } => Typer.AsColumn(parts) is { } column ? Of(column, scope) : null,
        _ => null,
    };
}
