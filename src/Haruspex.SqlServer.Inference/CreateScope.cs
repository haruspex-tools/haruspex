using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Where a node of a module's text stands when the server creates it: what its names bind to, and what its expressions' types are.</summary>
/// <param name="bound">The scope its columns are read in: a query's sources, or none for a statement's own expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="types">The types of expressions.</param>
/// <param name="written">The table whose columns a <c>SET</c> here assigns, where it is known; null otherwise.</param>
/// <param name="known">The name that table is known by in the write.</param>
/// <param name="names">How the database compares names.</param>
internal sealed class CreateScope(QueryScope bound, Binder binder, OperandTypes types, ITable? written, string? known, NameComparison names)
{
    /// <summary>The scope columns are read in.</summary>
    public QueryScope Bound => bound;

    /// <summary>
    /// The type of the column a <c>SET</c> assigns, which is the written table's, whatever else in the statement has a column of that
    /// name; null where it isn't known exactly.
    /// </summary>
    public OperandType? TypeOfAssigned(ColumnReferenceExpression column) => written is null ? null : types.Of(written, Binder.AssignedColumn(written, column, known, names));

    /// <summary>The type of the variable a <c>DECLARE</c> element declares, or null where it isn't known exactly.</summary>
    public OperandType? TypeOfDeclared(DeclareVariableElement element) => bound.Names.Declarations.Declared(element) is LocalVariable { Type: var type } ? types.Of(type) : null;

    /// <summary>The type of <paramref name="expression"/> here, or null where it isn't known exactly (<see cref="OperandTypes"/>).</summary>
    public OperandType? TypeOf(ScalarExpression? expression) => types.Of(expression, bound, binder);
}
