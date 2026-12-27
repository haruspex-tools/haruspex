using Haruspex.SqlServer.Model;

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
        (Table is not { } table || objects.May(table, Qualified, name)) && (IsColumn || columns is null || columns.Any(c => NameComparison.Folds(Column, c) || objects.Names.May(Column, c)));
}
