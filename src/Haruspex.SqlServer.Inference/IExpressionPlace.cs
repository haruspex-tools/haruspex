using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Where an expression stands, in a table's definition or a clause of a query, for what the server takes there and not elsewhere (<see cref="AcceptedExpressions"/>).</summary>
internal interface IExpressionPlace
{
    /// <summary>Whether a column may surely be read here.</summary>
    /// <param name="column">The reference to it.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="read">What it was resolved to.</param>
    bool MayRead(ColumnReferenceExpression column, QueryScope scope, Resolution read);

    /// <summary>Whether a subquery is surely accepted here.</summary>
    /// <param name="subquery">The subquery.</param>
    /// <param name="scope">The scope it stands in.</param>
    /// <param name="ofOneColumn">Whether it must give one column, as it must anywhere but in an <c>EXISTS</c>.</param>
    bool IsAccepted(ScalarSubquery subquery, QueryScope scope, bool ofOneColumn);

    /// <summary>Whether an aggregate or a ranking function is surely accepted here; null for any other call, which is the same in every place.</summary>
    /// <param name="call">The call, of a built-in function.</param>
    /// <param name="around">What reads the expression around it.</param>
    bool? IsAccepted(FunctionCall call, AcceptedExpressions around);
}
