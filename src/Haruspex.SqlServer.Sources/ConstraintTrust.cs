using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A pass over what the scripts declare: which of a table's CHECK constraints and unique keys a later statement may have
/// disabled or dropped, so that the model doesn't claim what they guarantee.
/// </summary>
/// <remarks>
/// A constraint guarantees nothing unless SQL Server trusts it: while disabled it checks no row, and rows written then stay
/// after a plain re-enable. So a NOCHECK that may be about the check disables it, wherever it is, since whether a statement in
/// a body or under IF runs is not knowable. Only <c>WITH CHECK CHECK CONSTRAINT</c> validates every row, and it undoes a
/// disable only when both are statements of batches in the same script, the re-enable after it, naming the table with its
/// schema and the check by name (or ALL), in the same database, with nothing between them that may stop it, undo it or change the database: then it certainly runs after it on that check. Nor does it count where a procedure the script runs, or a trigger it fires, may undo it (<see cref="ModuleTransactions"/>). One that dynamic SQL runs isn't recorded: its text may return before it, or run in another database. Across scripts the order isn't known.
/// A CHECK added later by ALTER TABLE, with or without WITH NOCHECK, is not read at all (<see cref="ScriptReader"/>, "only
/// tightens"); a key it adds is (<see cref="AddedKey"/>), and is marked here as one the table declares. A key a statement anywhere
/// may disable or drop (<see cref="KeyDisable"/>) is marked too, for the same reason: whether it runs is not knowable.
/// </remarks>
internal static class ConstraintTrust
{
    /// <summary>The table with each check a NOCHECK may have left untrusted, and each key a disable or a drop may leave unenforced, marked so.</summary>
    public static Table Trusted(Table table, IEnumerable<Enforcement> changes, IEnumerable<KeyDisable> disables, ObjectsMeant objects, ModuleTransactions modules)
    {
        var keys = Keys(table, disables, objects);
        var relevant = changes.Where(c => c.May(table, objects)).ToList();
        if (relevant.Count == 0)
            return keys == table.UniqueKeys ? table : table with { UniqueKeys = keys };

        var checks = table.Checks.Select(check =>
        {
            var disabled = relevant.FirstOrDefault(d => !d.Validates && d.MayName(check, table, objects) && !ValidatedLater(d, check, table, relevant, objects, modules));
            return disabled is null ? check : check with { DisabledAt = disabled.At };
        });
        return table with { Checks = [.. checks], UniqueKeys = keys };
    }

    /// <summary>Whether a <c>WITH CHECK CHECK CONSTRAINT</c> certainly runs after <paramref name="disable"/> on the check (see the remarks).</summary>
    private static bool ValidatedLater(Enforcement disable, CheckConstraint check, Table table, List<Enforcement> relevant, ObjectsMeant objects, ModuleTransactions modules) =>
        disable.TopLevel && relevant.Any(v => v.Validates && v.TopLevel && v.Qualified && objects.Surely(v.Table, table.Name) && v.SurelyNames(check, objects.Names)
            && v.At.File == disable.At.File && v.Order > disable.Order && v.CertainSince <= disable.Order && !modules.MayUndo(v.Before, v.Uncommitted)
            && IsSame(v.Database, disable.Database));

    /// <summary>Whether two statements surely name their tables in one database: neither names one, or both name the same, which the server's collation compares.</summary>
    private static bool IsSame(string? one, string? other) => one is null ? other is null : other is not null && NameComparison.Server.Is(one, other);

    /// <summary>
    /// The table's keys, each one a disable or a drop may name marked as possibly not enforced: ALL, a name that may be its own (a key's index has
    /// the constraint's name, so DROP INDEX and DROP CONSTRAINT name it alike), or, for a key declared without a name, any name
    /// the table doesn't declare, since SQL Server generates one. Re-enabling (a rebuild) or adding it again is not followed,
    /// which only claims less.
    /// </summary>
    private static EquatableArray<UniqueKey> Keys(Table table, IEnumerable<KeyDisable> disables, ObjectsMeant objects)
    {
        var relevant = disables.Where(d => d.May(table, objects)).ToList();
        if (relevant.Count == 0)
            return table.UniqueKeys;

        bool Names(KeyDisable d, UniqueKey key) =>
            d.Key is null
            || (key.Name is { } name
                ? objects.MayBe(d.Key, name)
                : !table.UniqueKeys.Any(k => k.Name is { } declared && objects.Names.Is(d.Key, declared)));

        return [.. table.UniqueKeys.Select(key => relevant.FirstOrDefault(d => Names(d, key)) is { } disable ? key with { DisabledAt = disable.At } : key)];
    }
}
