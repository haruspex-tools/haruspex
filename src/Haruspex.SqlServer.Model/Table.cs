using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>A table: its columns as declared, its keys and its CHECK constraints.</summary>
/// <remarks>
/// The model holds what the source declares and nothing it implies. Whether a column can be null, for example,
/// follows from its declaration, its key and its identity together; that interpretation belongs to whoever reads
/// the model (in haruspex, Haruspex.SqlServer.Semantics), not to the model.
/// </remarks>
/// <param name="Name">Its name.</param>
/// <param name="Span">Where its definition is; its columns and constraints are positions in its file.</param>
/// <param name="Columns">Its columns, in declaration order.</param>
/// <param name="PrimaryKey">
/// The names of its primary key's columns, in key order, whether it is declared on the table or on a column. Empty when there
/// is none.
/// </param>
/// <param name="Checks">Its CHECK constraints, whether declared on the table or on a column, in declaration order.</param>
/// <param name="UniqueKeys">
/// Its primary key, unique constraints and unique indexes, each a set of columns no two rows share (SQL Server counts NULLs as
/// equal there, so one NULL at most). Only what the table's definition declares; see <see cref="UniqueKey.DisabledAt"/>.
/// </param>
public sealed record Table(
    ObjectName Name,
    SourceSpan Span,
    EquatableArray<Column> Columns,
    EquatableArray<string> PrimaryKey,
    EquatableArray<CheckConstraint> Checks,
    EquatableArray<UniqueKey> UniqueKeys) : SchemaObject(Name, Span), ITable
{
    /// <summary>
    /// The expressions of its columns' <c>DEFAULT</c>s, as its <c>CREATE TABLE</c> writes them. Read only for whether the server creates the
    /// table; what an insert stores is read as any value of the column's type (<see cref="Column.HasDefault"/>). One added by
    /// <c>ALTER TABLE</c> isn't here: the table is there without it.
    /// </summary>
    public EquatableArray<ColumnDefault> Defaults { get; init; } = [];

    /// <summary>
    /// What else its <c>CREATE TABLE</c> declares, which is read only for whether the server creates the table; null for a table whose
    /// source doesn't give it, as another database's (<see cref="TableCreation"/>).
    /// </summary>
    public TableCreation? Creation { get; init; }

    /// <summary>What kind of graph table it is (<c>AS NODE</c> or <c>AS EDGE</c>), or none.</summary>
    public GraphKind Graph { get; init; }

    /// <summary>
    /// Whether it is a graph table (<c>AS NODE</c> or <c>AS EDGE</c>), whose <c>SELECT *</c> includes pseudo-columns the
    /// definition does not list.
    /// </summary>
    public bool IsGraph => Graph != GraphKind.None;

    /// <summary>
    /// Whether it was created with <c>ANSI_NULLS</c> off, under which its computed columns compare with NULL whatever the
    /// reader's setting (observed: A_computed_column_compares_with_null_by_its_tables_ansi_nulls_whatever_the_readers).
    /// </summary>
    public bool AnsiNullsOff { get; init; }

    /// <summary>
    /// Its full-text index's key, as each statement that creates one names it, in the order read: none when it has no full-text
    /// index. A table has one full-text index at most, so more than one is a source that creates it again, after a drop that may
    /// or may not run; a reader that needs the key takes it only when they all name the same index.
    /// </summary>
    public EquatableArray<FullTextKey> FullTextKeys { get; init; } = [];

    /// <summary>What may have SQL Server scan the table for a key that isn't clustered, or null when the source shows nothing that does.</summary>
    public KeyScanCause? KeyScan { get; init; }

    /// <summary>
    /// What may have SQL Server scan the table for its clustered key too, or null when the source shows nothing that does: an indexed view that reads another table beside
    /// it, which the server may scan in place of both, or an indexed view whose text the source doesn't hold.
    /// </summary>
    public KeyScanCause? ClusteredKeyScan { get; init; }

    /// <summary>
    /// A security policy that names the table, on or off, or null when the source shows none. The server adds its predicate to every query of the table, so one that reads
    /// another table makes a query of this one a query of both.
    /// </summary>
    public ObjectName? SecurityPolicy { get; init; }

    /// <summary>
    /// The column with this name, ignoring case, or null. Ignoring case is an assumption, which a table whose columns differ only in
    /// case would break: reading refuses one (HAR1022, decision 0119), and the binder reads either column of a pair it is given as
    /// unknown (decision 0107). Two that some change of case makes one are both read as declared; a name written as neither leaves the
    /// table unknown (decision 0265).
    /// </summary>
    public Column? Column(string name) =>
        Columns.FirstOrDefault(c => NameComparison.Folds(c.Name, name));

    /// <summary>Whether the column is part of the primary key, ignoring case.</summary>
    public bool IsInPrimaryKey(string column) => PrimaryKey.Contains(column, NameComparison.Folded);
}
