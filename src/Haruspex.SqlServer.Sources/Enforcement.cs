using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>ALTER TABLE … NOCHECK CONSTRAINT, or … WITH CHECK CHECK CONSTRAINT.</summary>
/// <param name="Table">The table it names; in <c>dbo</c> when <paramref name="Qualified"/> is false.</param>
/// <param name="Qualified">Whether the table's name has its schema.</param>
/// <param name="Validates">True for WITH CHECK CHECK CONSTRAINT; false for NOCHECK.</param>
/// <param name="Constraints">The constraints named, or null for ALL.</param>
/// <param name="At">Where it is.</param>
/// <param name="Order">Its position among all such statements, in reading order.</param>
/// <param name="TopLevel">Whether it is a statement of a batch, rather than inside IF, a block, or a body.</param>
/// <param name="Database">The database its table is named in; null when it names none.</param>
internal sealed record Enforcement(ObjectName Table, bool Qualified, bool Validates, EquatableArray<string>? Constraints, SourceLocation At, int Order, bool TopLevel, string? Database)
{
    /// <summary>
    /// For one that validates, the order from which it runs, and stands, whenever the statement of that order did, and in the same database: that of the first
    /// after the last thing before it that may stop it, undo it or change the database (<see cref="ScriptProgress"/>).
    /// </summary>
    public int CertainSince { get; init; }

    /// <summary>For one that validates, what its script may have run before it that may leave a transaction open, itself included (<see cref="ModuleTransactions.MayUndo(ModuleRuns, ModuleRuns)"/>).</summary>
    public ModuleRuns Before { get; init; }

    /// <summary>For one that validates in a transaction of its script's own, what the script may have run since, itself included, before that was committed.</summary>
    public ModuleRuns Uncommitted { get; init; }

    /// <summary>Whether it may be about this table (<see cref="ObjectsMeant.May"/>).</summary>
    public bool May(Table table, ObjectsMeant objects) => objects.May(Table, Qualified, table.Name);

    /// <summary>
    /// Whether it may name <paramref name="check"/>: ALL, a name that may be its own, or, for a check declared without a name, a
    /// name that surely is none the table declares. SQL Server generates a name for an unnamed constraint (CK__t__c__3A81B327),
    /// which a script copied from a live database can use.
    /// </summary>
    public bool MayName(CheckConstraint check, Table table, ObjectsMeant objects) =>
        Constraints is null
        || (check.Name is { } name
            ? Constraints.Any(n => objects.MayBe(n, name))
            : Constraints.Any(n => !table.Checks.Any(c => c.Name is { } declared && objects.Names.Is(n, declared))));

    /// <summary>
    /// Whether it certainly names <paramref name="check"/>, which a re-enable must, to count: a table may have checks <c>ck</c> and
    /// <c>CK</c>, since reading refuses no such pair.
    /// </summary>
    public bool SurelyNames(CheckConstraint check, NameComparison names) =>
        Constraints is null || (check.Name is { } name && Constraints.Any(n => names.Is(n, name)));
}
