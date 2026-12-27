# A scan can repeat or miss a row, so a key read by one proves nothing

**Date:** 23 Dec 2026

**Decision.** A key bounds the rows of a query only where the source shows nothing that has SQL Server scan the table. A hint that chooses an
index, a scan or the order of joins (`INDEX`, `FORCESCAN`, `FORCESEEK` with an index, `HASH JOIN`, `MERGE JOIN`, `FORCE ORDER`, any hint on a join), on the table, on a join or in the statement's `OPTION`, leaves no key,
and a hint haruspex doesn't know counts as one that scans. So does `NOEXPAND` on a view, which reads one of the view's own indexes: haruspex doesn't read those, and one that isn't on the key was seen to return a row twice. A view or an inline function whose query has `TOP`, `OFFSET` or a window function (`OVER`) passes on no key: SQL Server computes any of these before it applies the filter on the view. What rested on such a key goes with it: "at most one
row", and, after a guard that holds the row, "exactly one row" and a value that is never null.

Nor does a key bound the rows where it is compared with a column of another query's or table's row: in a join, inner or outer, in an
`APPLY`, or in a query nested in another, whose outer query then has no bound. A nested query is safe only in a form that was observed to be:
`TOP (1)` or `FETCH NEXT 1 ROW`; the tables an `EXISTS` or `IN` itself reads; a `FOR JSON` or `FOR XML` subquery, for the outer row; a table whose rows are held; and an aggregate
that is the whole query, that reads nothing of the outer row, or that sums up many rows for each. Any other table in a nested query counts as looked up when every column of one of its keys is named in a condition, at any depth and whatever the comparison, and so does a view, a CTE or a function whose own query has such a lookup:
under an aggregate, a `DISTINCT` or a `GROUP BY`, in an inline function or its CTE, in a scalar function, or in a join between the subquery's own tables. A source that isn't understood counts as one too.
A lookup by a variable or a literal alone keeps its bound, unless a hint has the table scanned or it is read uncommitted.
A `GROUP BY` in the outer query is no protection either, since the server drops it over a key. Where such a lookup is a `FOR JSON` subquery, the outer row stays one and the array it writes has no most items; in a function's body,
a key compared with a parameter counts as compared with a column, since the function may be called with one.
So what a key still bounds is a lookup by a variable or a literal.

**Context.** [Decision 0016](0016-visible-read-uncommitted-drops-key-claims.md) took a repeated row to need read uncommitted. It doesn't. At `READ COMMITTED`, SQL Server's default, a
scan of an index lets go of each row as it passes. When another session changes the column the index is ordered by, the row moves: ahead of the scan, and it is
read again; behind it, and it is missed. When it gives the row's key to another row ahead of the scan, or deletes the row and inserts one there with its key, the scan returns two
different rows for one key (`A_scan_returns_two_rows_for_a_key_that_another_session_gives_to_another_row`). All are observed (`GuaranteeObservationTests`), and a lock that a guard holds on the row's key doesn't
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

It isn't true of every join. An inner join or a `CROSS APPLY` of three tables was seen to scan, with no hint, and to return a row twice
(`An_inner_join_of_three_tables_can_return_a_row_twice`). One of two tables wasn't, but only because its plan stopped at the first match, so it isn't told apart.

**Why the safe forms are listed, and not the others.** The server reads a query and everything nested in it as one, an inline or scalar function's body too, and moves a lookup of one row to wherever it is cheapest: out of an aggregate, a filter or a
function. This decision first listed the shapes that repeat a row, and each time it was checked the list lacked some: an aggregate that runs for an outer row
(`An_aggregate_that_runs_for_an_outer_row_gives_that_row_twice`), an inline function's own key (`An_inline_function_read_by_its_own_key_gives_the_row_twice`), its CTE (`A_lookup_in_an_inline_functions_cte_gives_the_callers_row_twice`),
a scalar function (`A_scalar_function_whose_value_is_a_lookup_gives_the_callers_row_twice`) and a join inside a scalar subquery (`A_join_inside_a_scalar_subquery_gives_the_outer_row_twice`), all with no hint. One more, a query nested in
an `EXISTS` or `IN`, repeated the row only where a hint had it scan (`A_lookup_nested_in_exists_or_in_gives_the_outer_row_twice`); it is dropped with them, since nothing but the plan keeps it a seek.

Listing the safe forms wasn't enough while a second list, of what counts as a lookup, could lack one: a source, a comparison or a relation the rule didn't know was taken for many rows, or for no lookup. Each of these returned the outer row twice too: a view or a function that joins
its own tables, read by a literal (`A_relation_whose_row_the_caller_fixes_gives_the_outer_row_twice`, `A_scalar_function_with_a_lookup_of_its_own_gives_the_callers_row_twice_whatever_it_is_given`); a key in a condition other than an equality, or
under another name (`A_key_named_in_any_condition_gives_the_outer_row_twice`); a key compared with a column of a source of one row (`A_lookup_by_a_column_of_a_source_of_one_row_gives_the_outer_row_twice_under_an_aggregate`); and a hint on a nested lookup by a variable
(`A_nested_lookup_that_a_hint_has_scanned_gives_the_outer_row_twice`). A relation the rule doesn't know loses the claim now.

A lookup written out could still lose its claim and keep it behind a name. Each of these returned the outer row twice (`A_lookup_behind_a_name_gives_the_outer_row_twice_as_it_does_written_out`): a view, a synonym, a CTE, a derived table or an inline
function joined by its key to a source of one row; one with the hint inside it, whose key the caller fixes; and a table whose key a `CROSS APPLY (VALUES …)` hands on before the join. A relation's keys aren't known here, so it counts as looked up
whenever its query has another source or a condition names a column of it, and a table in it that a hint scans, or that is read uncommitted, counts whether its key is named there or not. The rule is that a query behind a name claims no more than
the same query written out, and `WrappedLookupTests` holds every kind of lookup to it, wrapped up to two deep. Two things keep a claim without being listed as safe: a table whose key no condition names, and one whose key is compared with a column
of which there may be many rows.

**Claims given up.** Some forms lose their bound though none was seen to repeat a row: a scalar function that reads a table under an aggregate, an `IF`, a `WHILE`, an `ISNULL` or a `TOP (1)`, by `SELECT @v = …`, or `WITH INLINE = OFF`; an `EXISTS` over a
table-valued function given a column; an inner join inside a scalar subquery by a column of the outer row; a condition that names a key and doesn't fix it, such as `s.code + 0 = p.code`, a `LIKE` or a `CASE`; a recursive CTE, or a relation with
`DISTINCT` or `UNION ALL`, that has a lookup in it; an aggregate over `OPENJSON` or another rowset function joined by a key; a subquery that reads a view, a CTE, a derived table or a function beside any
other source, though its key is compared with a variable; and any subquery over a relation with a hint inside it, a `COUNT(*)` among them. They are given up, not known to be wrong: telling them apart would take the server's own rules for what it inlines and moves.
No result in the fixtures or the public corpora has such a form.

A nested lookup under `NOLOCK` or `READ UNCOMMITTED`, by a variable or a literal too, is given up on other grounds: a page split may show such a read a row twice. That is documented, as decision 0016 says, and it wasn't observed here,
since the tests move a row by an update and not by a split. No result in the fixtures or the public corpora has one either.

**Alternatives.**

- *Assume it all, and list the hints as a gap.* A hint is in the source, so the claim would be wrong where haruspex could see that it is.
- *Count only the comparisons seen to repeat a row.* It would have kept no more claims in the fixtures or the public corpora, and it kept a wrong one, for `NOT (s.code IS DISTINCT FROM p.code)`.
- *Drop them for a key compared with a variable too.* The maintainer kept those on 23 December 2026: none had scanned in any form tried by then, and dropping them would lose "never null after a guard", which is what a guard is
  for.
- *Drop the claims only where the project declares that `READ_COMMITTED_SNAPSHOT` is off.* The setting helps only a read that takes no locks, and a wrong
  declaration would bring every wrong claim back.

**In the code:** `ScanHint`, `BoundSource.Scan`, `FlowState.Scans`, `Cardinality.IsScanned`, `Cardinality.RepeatedBySubquery`, `Cardinality.LookedUp`, `Cardinality.OutsideLookups`, `Typer.ViewKeys`; `ScannedReadTests`, `RepeatedLookupTests`, `GuaranteeObservationTests`.
