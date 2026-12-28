namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a table hint on a CTE's name does to the tables its query reads, which it reaches, those of its columns' subqueries too (observed:
/// A_scan_hint_on_a_cte_s_name_reaches_a_lookup_in_its_columns). Whatever the hint, a row that an existence guard holds may be missed there (<see cref="FoundRow"/>).
/// </summary>
/// <param name="Any">Whether the name has a hint at all.</param>
/// <param name="Uncommitted">
/// Whether it reads what isn't committed (observed: Nolock_on_a_cte_s_name_reads_what_is_not_committed_in_its_columns). That a row may then come twice is documented and not
/// observed, as for a table (docs/decisions/0016-visible-read-uncommitted-drops-key-claims.md).
/// </param>
/// <param name="Scans">
/// Whether it has them scanned (<see cref="Cardinality.IsScanned"/>). An index named there is taken to, as on a table, though the server was seen to ignore it (observed:
/// A_lookup_through_a_cte_is_the_lookup_written_out), which only claims less.
/// </param>
internal readonly record struct NameHint(bool Any, bool Uncommitted, bool Scans)
{
    public NameHint And(NameHint other) => new(Any || other.Any, Uncommitted || other.Uncommitted, Scans || other.Scans);
}
