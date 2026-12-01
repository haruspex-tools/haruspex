# The null rule `null-accepted`

A null rule, `IrNullRule.NullAccepted` in the IR's model. A parameter may be null because the body tests it for null, but a null argument may still not fail the call.

## What it means

It is given only to an input parameter (0.43), whose generated schema accepts NULL. A parameter a NULL argument fails every
call of is *refused* instead: `nullable` false, with the errors that end each path the NULL takes, and its schema leaves out
`.nullable()` ([decision 0158](../decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)). This reason says why a
parameter the body tests for NULL, as a guard would, is not refused. Where it points is the first statement that lets the NULL
through, and its detail says which of these it is:

- a path the NULL takes reaches a `RETURN` or the end of the procedure with no error, as after `IF @x IS NULL RETURN`, a
  `RAISERROR` of severity 10 or less, or a `CATCH` that ends without an error;
- a statement that may change something outside the procedure runs before the error: a write to a permanent table, `EXEC`, a
  transaction, or a statement after a `RAISERROR` of severity 16, or after an `IF` whose condition may raise an error (a
  conversion, a division), either of which fails the call but lets the procedure go on. A condition that can't raise, such as a
  comparison of two strings or two integers, lets nothing past;
- the parameter is assigned before it is tested, so the test reads another value than the caller's;
- a `RAISERROR` whose severity is not a literal, or is 19 or more, or a loop or `GOTO`, which the walk doesn't follow.

To make the parameter required, end every path a NULL takes in `THROW` before the procedure does anything else, as in
`IF @x IS NULL THROW 50001, N'x is required', 1;` at the start of the body.

## What it rests on

Observed against SQL Server in `A_write_before_the_throw_stays_at_either_xact_abort_setting_unless_a_callers_transaction_is_rolled_back` (`StatementFlowObservationTests`), and for
the other forms in `Raiserror_on_a_null_argument_carries_on_into_the_statements_after_it`,
`A_catch_that_rethrows_fails_the_call_and_one_that_writes_first_leaves_the_write` and
`A_throw_caught_in_the_same_procedure_lets_the_null_past` (`StatementFlowObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
