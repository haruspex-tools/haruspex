# A scan can repeat or miss a row, so a key read by one proves nothing

**Date:** 23 Dec 2026

**Decision.** A key bounds the rows of a query only where the source shows nothing that has SQL Server scan the table. A hint that chooses an
index, a scan or the order of joins (`INDEX`, `FORCESCAN`, `FORCESEEK` with an index, `HASH JOIN`, `MERGE JOIN`, `FORCE ORDER`, any hint on a join), on the table, on a join or in the statement's `OPTION`, leaves no key,
and a hint haruspex doesn't know counts as one that scans. So does `NOEXPAND` on a view, which reads one of the view's own indexes: haruspex doesn't read those, and one that isn't on the key was seen to return a row twice. A view or an inline function whose query has `TOP`, `OFFSET` or a window function (`OVER`) passes on no key: SQL Server computes any of these before it applies the filter on the view. What rested on such a key goes with it: "at most one
row", and, after a guard that holds the row, "exactly one row" and a value that is never null.

**Context.** [Decision 0016](0016-visible-read-uncommitted-drops-key-claims.md) took a repeated row to need read uncommitted. It doesn't. At `READ COMMITTED`, SQL Server's default, a
scan of an index lets go of each row as it passes. When another session changes the column the index is ordered by, the row moves: ahead of the scan, and it is
read again; behind it, and it is missed. Both are observed (`GuaranteeObservationTests`), and a lock that a guard holds on the row's key doesn't
prevent either, since the update changes nothing there.

**What keeps the key:**

- A hint that names only the index of the key the query fixes. The rows that match a key have one place in the key's own index, whatever else of
  them changes.
- `HOLDLOCK` or `SERIALIZABLE` on the table, or a body at `SERIALIZABLE`, since the range read stays locked; and a body at `SNAPSHOT`, which reads what was
  committed when it began. `READCOMMITTED` and `READCOMMITTEDLOCK` on the table undo the level, and a view, a function or a derived table may read its tables with either, so for one of those no level counts. `UPDLOCK` and `REPEATABLE READ` stop a row from being read twice but not from being
  missed, and they aren't told apart: they keep nothing here.
- A temporary table or a table variable, whose rows no other session can move.

**What is still assumed.** That SQL Server seeks where the source shows no such hint. The assumption is observed for a key compared with a variable or a literal:
18 bodies in which a second session moved the row, and a plan for each of the ways to lay out a table that seemed likely to matter (its width, the columns of its key, whether that key is
clustered, what other index covers the read, and 0 to 10,000 rows). Every one sought the whole key (`A_key_compared_with_a_variable_or_a_literal_is_sought_whatever_the_table`), so
a later server that scans one fails a test. A comparison that converts the key does scan, and no row is claimed by one.
A plan guide can make any lookup a scan, and no source shows one. Dropping every claim by key would take 106 of the 125 results of at most one row that haruspex finds in
the public corpora.

It isn't true of every join on another table's column. An inner join or a `CROSS APPLY` of three tables was seen to scan, with no hint, and to return a row twice
(`An_inner_join_of_three_tables_can_return_a_row_twice`). The README lists it.

**Alternatives.**

- *Assume it all, and list the hints as a gap.* A hint is in the source, so the claim would be wrong where haruspex could see that it is.
- *Drop the claims only where the project declares that `READ_COMMITTED_SNAPSHOT` is off.* The setting helps only a read that takes no locks, and a wrong
  declaration would bring every wrong claim back.

**In the code:** `ScanHint`, `BoundSource.Scan`, `FlowState.Scans`, `Cardinality.IsScanned`, `Typer.ViewKeys`; `ScannedReadTests`, `GuaranteeObservationTests`.
