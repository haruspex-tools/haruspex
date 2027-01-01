using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A refusal of a body that binding doesn't find itself, such as a variable set beside a column it can't hold, and where it stands in
/// the order SQL Server reports them: as a check at <paramref name="Offset"/> in the clause <paramref name="At"/> is in
/// (<see cref="Binder.Refused(Procedure, Func{SchemaObject, bool}, IReadOnlyList{PlacedRefusal}, IReadOnlySet{TSqlFragment}, IReadOnlySet{TSqlFragment})"/>).
/// </summary>
/// <param name="At">The fragment it is found at, whose statement and clauses place it.</param>
/// <param name="Offset">Where in the text it is checked: after <paramref name="At"/>'s contents, its end; before them, its start.</param>
/// <param name="Why">The refusal.</param>
public sealed record PlacedRefusal(TSqlFragment At, int Offset, ModuleRefusal Why)
{
    /// <summary>
    /// The INSERT, UPDATE or MERGE whose storing of a value it refuses, or null for any other refusal. The server looks at what each
    /// column is given once it has bound every value, and before the <c>OUTPUT</c> (observed: <c>RefusedConversionObservationTests</c>).
    /// </summary>
    public DataModificationSpecification? StoredBy { get; init; }

    /// <summary>
    /// Whether the server gives it though it reads nothing else of the clause it is in, as an <c>UPDATE</c>'s <c>SET</c> of columns of two tables (observed:
    /// <c>RefusedVariableBesideColumnObservationTests</c>).
    /// </summary>
    public bool OfAnUnreadClause { get; init; }
}
