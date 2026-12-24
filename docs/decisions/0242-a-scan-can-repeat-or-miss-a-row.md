# A scan can repeat or miss a row, so a key read by one proves nothing

**Date:** 23 Dec 2026

**Decision.** A key bounds the rows of a query only where the source shows nothing that has SQL Server scan the table. A hint that chooses an
index, a scan or the order of joins (`INDEX`, `FORCESCAN`, `FORCESEEK` with an index, `HASH JOIN`, `MERGE JOIN`, `FORCE ORDER`, any hint on a join), on the table, on a join or in the statement's `OPTION`, leaves no key,
and a hint haruspex doesn't know counts as one that scans. So does `NOEXPAND` on a view, which reads one of the view's own indexes: haruspex doesn't read those, and one that isn't on the key was seen to return a row twice. A view or an inline function whose query has `TOP`, `OFFSET` or a window function (`OVER`) passes on no key: SQL Server computes any of these before it applies the filter on the view. What rested on such a key goes with it: "at most one
row", and, after a guard that holds the row, "exactly one row" and a value that is never null.

Nor does a key bound the rows where it is compared with a column of another query's or table's row and the row it finds is optional: on an outer join's optional side, in an
`OUTER APPLY`, or in a scalar subquery, whose outer query then has no bound. An aggregate, a `DISTINCT` or a `GROUP BY` over the one row is no protection, in a `CROSS APPLY` too.
Nor is a `GROUP BY` in the outer query, which the server drops over a key. Where such a lookup is a `FOR JSON` subquery, the outer row stays one and the array it writes has no most items; in a function's body,
a key compared with a parameter counts as compared with a column, since the function may be called with one.
A key compared with a variable or a literal keeps its bound there.

**Context.** [Decision 0016](0016-visible-read-uncommitted-drops-key-claims.md) took a repeated row to need read uncommitted. It doesn't. At `READ COMMITTED`, SQL Server's default, a
scan of an index lets go of each row as it passes. When another session changes the column the index is ordered by, the row moves: ahead of the scan, and it is
read again; behind it, and it is missed. Both are observed (`GuaranteeObservationTests`), and a lock that a guard holds on the row's key doesn't
prevent either, since the update changes nothing there.

The optimiser picks such a scan by itself in the lookups above, over a small table with another index that covers the query. The server knows from the key that one row matches at most, so it
neither checks for a second nor computes the aggregate, and each match gives the outer row again. Over many outer rows it reads the other index once and keeps what it read, a moved row
twice, so one array of a `FOR JSON` subquery holds the row twice though each outer row would have been read by a seek alone.

**What keeps the key:**

- `TOP (1)` or `FETCH NEXT 1 ROW`, in the lookup or in the query it is in, which stops at the first match.

- A hint that names only the index of the key the query fixes. The rows that match a key have one place in the key's own index, whatever else of
  them changes.
- `HOLDLOCK` or `SERIALIZABLE` on the table, or a body at `SERIALIZABLE`, since the range read stays locked; and a body at `SNAPSHOT`, which reads what was
  committed when it began. `READCOMMITTED` and `READCOMMITTEDLOCK` on the table undo the level, and a view, a function or a derived table may read its tables with either, so for one of those no level counts. `UPDLOCK` and `REPEATABLE READ` stop a row from being read twice but not from being
  missed, and they aren't told apart: they keep nothing here.
- A temporary table or a table variable, whose rows no other session can move.

**What is still assumed.** That SQL Server seeks where the source shows no such hint. The assumption is observed for a key compared with a variable or a literal:
18 bodies in which a second session moved the row, and a plan for each of the ways to lay out a table that seemed likely to matter (its width, the columns of its key, whether that key is
clustered, what other index covers the read, and 0 to 10,000 rows). Every one sought the whole key (`A_key_compared_with_a_variable_or_a_literal_is_sought_whatever_the_table`), so
a later server that scans one fails a test. Two kinds of table are the exception: one with a columnstore index, and one that an indexed view reads. There a query that is more than a plain lookup, such as
one with a subquery over another table, was seen to scan for a key that isn't clustered, with no hint, and to return a row twice or miss it
(`A_columnstore_index_or_an_indexed_view_has_a_key_compared_with_a_variable_scanned`). The source shows both, so this is a gap and no assumption: the claim is wrong there, and the README lists it. A comparison that converts the key does scan, and no row is claimed by one.
A plan guide can make any lookup a scan, and no source shows one. Dropping every claim by key would take 106 of the 125 results of at most one row that haruspex finds in
the public corpora.

It isn't true of every inner join on another table's column. One or a `CROSS APPLY` of three tables was seen to scan, with no hint, and to return a row twice
(`An_inner_join_of_three_tables_can_return_a_row_twice`). The README lists it.

An inline function given a column is no protection either: the server reads its body as a part of the caller's query, and a scalar subquery in it by the parameter repeated the caller's row
(`An_inline_function_that_looks_a_row_up_by_its_argument_gives_the_callers_row_twice`). A scalar function whose value is a lookup never did, over 5 to 5,000 rows, with a hint inside that has it scan or
without one (`A_scalar_function_whose_value_is_a_lookup_gives_the_callers_row_once`). So a call of one drops nothing.

**Alternatives.**

- *Assume it all, and list the hints as a gap.* A hint is in the source, so the claim would be wrong where haruspex could see that it is.
- *Drop them for a key compared with a variable too.* The maintainer kept those on 23 December 2026: none had scanned in any form tried by then, and dropping them would lose "never null after a guard", which is what a guard is
  for.
- *Drop the claims only where the project declares that `READ_COMMITTED_SNAPSHOT` is off.* The setting helps only a read that takes no locks, and a wrong
  declaration would bring every wrong claim back.

**In the code:** `ScanHint`, `BoundSource.Scan`, `FlowState.Scans`, `Cardinality.IsScanned`, `Cardinality.RepeatedBySubquery`, `Cardinality.RepeatsItsCaller`, `Cardinality.LookedUp`, `Typer.ViewKeys`; `ScannedReadTests`, `RepeatedLookupTests`, `GuaranteeObservationTests`.
