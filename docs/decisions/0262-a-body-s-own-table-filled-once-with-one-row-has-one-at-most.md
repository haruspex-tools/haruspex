# A body's own table filled once with one row has one at most

**Date:** 27 Dec 2026

**Decision.** A temporary table that the body creates, or a table variable that it declares, is claimed to hold one row at most while one statement at
most has inserted into it, and that statement inserts one row at most whatever a scan does. A read of it counts as any relation of one row at most.
Exactly one row is never claimed of the table.

- **One statement at most.** A second insert makes it any number, on the same path, in a loop, or in a `CATCH` after one in the `TRY`. So does `MERGE`, `OUTPUT … INTO`,
  `INSERT … EXEC`, a write through a CTE or a synonym, an insert by a procedure called, and a write that may fire a trigger the source doesn't have. What may change the table out of
  sight leaves it unknown, as before. Where two paths meet, the greater count holds, so an insert in each branch of an `IF` is one.
- **One row at most.** `VALUES` of one row, `DEFAULT VALUES`, `INSERT TOP (1)`, or a query that is claimed to return one row at most by the same rules as a result
  ([decision 0242](0242-a-scan-can-repeat-or-miss-a-row.md)).
- **The count never goes down.** A `DELETE` or `TRUNCATE` takes nothing off it, since a `ROLLBACK` brings the rows back. A table that is emptied and filled again is any number.
- **A table-valued parameter is any number**, since its rows are the caller's, and so is a global temporary table.

**Context.** The warning HAR2111 counted these rows already ([decision 0240](0240-json-without-its-array-wrapper-is-claimed-as-one-object.md)), and takes a lookup
by a whole key as one row even where a scan may meet it twice. That is right for a warning and wrong for a claim. A table filled by a lookup under a hint
that scans, or by an outer join on a column, held two rows after another session moved the row (`A_lookup_that_meets_its_row_twice_leaves_two_rows_in_the_table`). So the one count
has four levels: none, one at most, one unless a scan repeats it, and any number. The claim takes the third as any number, and the warning takes it as one.

An insert that fails, a `DELETE` or a `ROLLBACK` leaves the table empty (`An_insert_that_fails_inside_try_leaves_no_row`), so "exactly one" would need a proof
that the insert ran and that nothing took the row away. None of these adds a row, so "one at most" needs no such proof.

No other session can write a `#table` or a table variable. One session can run two batches at once under MARS (multiple active result sets), so another batch might write a `#table`
that a query file makes. That is assumed not to happen, as the README says.

**Alternatives.**

- *A second count beside the warning's.* Two rules for one question would come apart as statements are added to one of them.
- *Counting down when the table is emptied.* A `ROLLBACK` makes a `#table` unknown but keeps a table variable's rows, and an error can leave a `TRY` between the
  two statements. It would claim more, and needs a proof of its own.
- *Exactly one row after `IF EXISTS`.* Sound for a table of one row at most, and left out until something needs it.

**In the code:** `HeldRows` and `HeldRowsExtensions` in the Inference project, and its README, "How many rows a body's own table has". Every statement that may add a row to
such a table has to count it there or make the table unknown.
