using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Where a node of a module's text stands when the server creates it: what its names bind to, and what its expressions' types are.</summary>
/// <param name="bound">The scope its columns are read in: a query's sources, or none for a statement's own expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="types">The types of expressions.</param>
/// <param name="assigned">The table's column that a <c>SET</c> here assigns by a name, where it is known; null otherwise.</param>
internal sealed class CreateScope(QueryScope bound, Binder binder, OperandTypes types, Func<ColumnReferenceExpression, StoredColumn?> assigned)
{
    /// <summary>The scope columns are read in.</summary>
    public QueryScope Bound => bound;

    /// <summary>
    /// The type of the column a <c>SET</c> assigns, which is the written table's, whatever else in the statement has a column of that
    /// name, and through a view or the like the one of the table underneath; null where it isn't known exactly.
    /// </summary>
    public OperandType? TypeOfAssigned(ColumnReferenceExpression column) => assigned(column) is { } into ? types.Of(into.Table, into.Column) : null;

    /// <summary>The type of the variable a <c>DECLARE</c> element declares, or null where it isn't known exactly.</summary>
    public OperandType? TypeOfDeclared(DeclareVariableElement element) => bound.Names.Declarations.Declared(element) is LocalVariable { Type: var type } ? types.Of(type) : null;

    /// <summary>Whether a call is surely of a method of a CLR value or type.</summary>
    public bool IsClrMethod(FunctionCall call) => types.Called(call) is null && types.Clr(binder).TypeOf(call, bound) is not null;

    /// <summary>The type of <paramref name="expression"/> here, or null where it isn't known exactly (<see cref="OperandTypes"/>).</summary>
    public OperandType? TypeOf(ScalarExpression? expression) => types.Of(expression, bound, binder);
}
