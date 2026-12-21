using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A refusal of a body that binding doesn't find itself, such as a variable set beside a column it can't hold, and where it stands in
/// the order SQL Server reports them: as a check at <paramref name="Offset"/> in the clause <paramref name="At"/> is in
/// (<see cref="Binder.Refused(Procedure, Func{SchemaObject, bool}, IReadOnlyList{PlacedRefusal})"/>).
/// </summary>
/// <param name="At">The fragment it is found at, whose statement and clauses place it.</param>
/// <param name="Offset">Where in the text it is checked: after <paramref name="At"/>'s contents, its end; before them, its start.</param>
/// <param name="Why">The refusal.</param>
public sealed record PlacedRefusal(TSqlFragment At, int Offset, ModuleRefusal Why);
