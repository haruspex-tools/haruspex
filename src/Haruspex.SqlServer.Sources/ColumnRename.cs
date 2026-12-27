using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// An <c>sp_rename</c> that may rename a column of a table or a view (<see cref="Renaming"/>): the object's columns are no longer known to
/// be those its definition lists.
/// </summary>
/// <param name="Table">The table or view it names, null when it may be any; in <c>dbo</c> when <paramref name="Qualified"/> is false.</param>
/// <param name="Qualified">Whether the table's name has its schema, or can only be <c>dbo</c>'s.</param>
/// <param name="Column">The column, or the index: without a kind, the name may be of either.</param>
/// <param name="IsColumn">Whether its kind says it is a column.</param>
/// <param name="Change">The change it makes of the table it names.</param>
internal sealed record ColumnRename(ObjectName? Table, bool Qualified, string Column, bool IsColumn, Redefinition Change)
{
    /// <summary>
    /// Whether it may rename a column of the object <paramref name="name"/>, whose columns are <paramref name="columns"/>, or null when they
    /// aren't listed. A name without a kind that is no column of a table's is an index's.
    /// </summary>
    /// <param name="name">A table or a view the source declares.</param>
    /// <param name="columns">Its columns' names.</param>
    /// <param name="objects">Which object a name written may be.</param>
    public bool May(ObjectName name, IEnumerable<string>? columns, ObjectsMeant objects) =>
        (Table is not { } table || objects.May(table, Qualified, name)) && (IsColumn || columns is null || columns.Any(c => NameComparison.Folds(Column, c) || objects.MayBe(Column, c)));

    /// <summary>
    /// The change it makes of the object <paramref name="name"/>, which it may rename a column of (<see cref="May"/>). Where a variable is part of a name, only some value of it does.
    /// </summary>
    public Redefinition Of(ObjectName name) => Change with
    {
        Name = name,
        IsThroughVariable = WrittenName.HoldsVariable(name) || SqlcmdVariableReference.IsIn(Column) || (Table is { } table && WrittenName.HoldsVariable(table)),
    };

    /// <summary>The names of a view's columns, as its column list or its query's first select list writes them; null where one can't be told from the view alone, as a star's can't.</summary>
    public static IEnumerable<string>? Columns(View view)
    {
        if (view.Columns.Count > 0)
            return view.Columns;
        var first = view.Query?.QueryExpression;
        while (first is BinaryQueryExpression or QueryParenthesisExpression)
            first = first is BinaryQueryExpression both ? both.FirstQueryExpression : ((QueryParenthesisExpression)first).QueryExpression;
        List<string?> names = first is not QuerySpecification query ? [null] :
        [
            .. query.SelectElements.Select(e => e switch
            {
                SelectScalarExpression { ColumnName: { } named } => named.Value,
                SelectScalarExpression { Expression: ColumnReferenceExpression { ColumnType: ColumnType.Regular, MultiPartIdentifier.Identifiers: [.., var last] } } => last.Value,
                _ => null,
            }),
        ];
        return names.Contains(null) ? null : names.OfType<string>();
    }
}
