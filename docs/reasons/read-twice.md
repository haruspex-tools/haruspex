# The null rule `read-twice`

A null rule, `IrNullRule.ReadTwice` in the IR's model. A value may be null, or a result missing, because it is read a second time after it was tested, and may then be null.

## What it means

It is a `COALESCE` one of whose arguments, a subquery or a call, is tested and then read again: the second read may be NULL (another statement changed the rows between them, or the call gives another value). Before 0.12 the argument's own reasons were given instead. No seed reaches it; it is observed.

It is also an inline function's parameter that the function tests, as in `RETURN SELECT @v AS v WHERE @v IS NOT NULL`, where the caller gives it a subquery or a call that may give another value each
time, such as one over `NEWID()`. SQL Server writes the argument out for each place the parameter is, so the value tested and the value read are computed apart. The reason is at the argument, beside the argument's own reasons.

It is also a subquery that reads, by its key, a row the body tested for first, as in `IF NOT EXISTS (SELECT 1 FROM lib.book WHERE id = @id) RETURN;` before `SELECT (SELECT title FROM lib.book WHERE id = @id) AS title`.
Another session may delete the row between the two, so the read may find none. The reason is at the guard.

## What to do about it

- **For `COALESCE`:** `ISNULL` reads its first argument once.
- **For a parameter:** compute the value first, in a derived table's column or a variable, and give the function that.
- **For a row tested for first:** hold it until the read. Put both in one transaction the body begins, with `WITH (UPDLOCK, HOLDLOCK)` on the test and `WITH (HOLDLOCK)` on the read, which may otherwise miss the row in a caller's snapshot transaction. Or read it once, into variables, and test `@@ROWCOUNT`.

The transaction needs two more things:

- **Commit before the test's `RETURN` too**, as in `BEGIN COMMIT; RETURN; END`. A `RETURN` alone leaves the transaction open: the call raises error 266, and its locks stay.
- **Be ready for a deadlock** (error 1205) where the key's index is nonclustered. A `DELETE` that finds the row by another index can lock the row and wait for the key, while the read waits for the row. The error undoes the whole transaction, the caller's included, so that is what to run again.

## What it rests on

Observed against SQL Server in `Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot` (`ExpressionObservationTests`), for a parameter in
`A_test_proves_nothing_of_an_inline_functions_parameter_given_an_argument_that_differs_each_time` (`ComputedForEachUseObservationTests`), and for a row tested for first in `A_row_an_existence_guard_saw_may_be_gone_when_a_later_statement_reads_it` (`StatementFlowObservationTests`).

What to do about a row tested for first is observed in `A_guard_and_a_read_that_both_hold_the_row_find_it_and_one_alone_may_not`,
`A_guard_that_returns_without_a_commit_leaves_the_transaction_open` and
`A_guarded_read_by_a_nonclustered_key_can_deadlock_with_a_delete_by_another_index` (`StatementFlowObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
