# A write through a join is typed from the one table its columns name

**Date:** 6 Dec 2026

**Extends** the reading of a write through a CTE or a derived table of one table (Inference README, "OUTPUT"), which left
`inserted` and `deleted` unknown wherever a level's query joined.

**Decision.** An `UPDATE`, an `INSERT` or a `MERGE` without a `DELETE` action, through CTEs or derived tables at any depth
whose queries read several sources, changes one table: the one source every column it names belongs to. Its `inserted`
and `deleted` are typed from that table's declared columns, as for one table. Three rules:

1. **The columns the write names choose the table.** An `UPDATE`'s `SET`, an `INSERT`'s column list, a `MERGE`'s
   `UPDATE` and `INSERT`. The server takes that table even when it is not the join's first, and refuses a write that names
   two (4405). A `DELETE` through a join is refused (4405), and a `MERGE`'s `DELETE` removes the row of the join's first
   table, whatever the source's columns or the `OUTPUT` name: both stay unknown.
2. **An outer join never makes the written table's columns null.** A row the join null-extends on that table's side has no
   row of the table to write, so it is not written and not returned.
3. **Another source's column is unknown in `inserted` and `deleted` alike.** The server refuses it in `inserted` (404).
   In `deleted` it allows it, and returns the joined row's value: one of several where several rows match, and null where
   an outer join extends that source, even when the column is declared NOT NULL. Under `OUTER APPLY` the server's own
   description of the result set, `sys.dm_exec_describe_first_result_set`, says such a column is not null while the rows
   hold null in it; sqlcmd fails reading that result set.

**Context.** Slice P26 observed every form on SQL Server 2025 RTM-CU10 at levels 160 and 170, with the same results
(`DmlObservationTests`' OutputThroughJoin part). Rule 3's metadata finding is
`An_outer_join_never_nulls_the_written_tables_columns_but_may_null_the_others_where_described_not_null`: under `OUTER APPLY`
the description gives `qty int` not null, and `OUTPUT … INTO` a table variable holds null in it.

**Alternatives.**
- *Type another source's column in `deleted` from its declared column, nullable under an outer join.* Sound if the join's
  null extension is followed through every level, but no corpus reads such a column, and rule 3's finding shows that the
  server's metadata can't be the check for it. A later slice that types it must take nullability from the join, never
  from the description.
- *Choose the table from the source's columns alone.* A CTE may list both tables' columns, and the write takes the one its
  `SET` names, so the columns listed don't decide it.

**Consequences.** The claim idiom through a join (a batch of one table's rows chosen through a join to another) is typed.
`deleted.c` of a source not written, a write through a join of a view, a temporary table, a table variable or a function,
and a column without its source's qualifier among several sources stay unknown, each with the reason.
