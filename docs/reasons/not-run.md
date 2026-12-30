# The null rule `not-run`

A null rule, `IrNullRule.NotRun` in the IR's model. A value may be null, or a result missing, because the statement that returns it may not run.

## What it means

It is a result whose statement may not run (it is in a branch, or after a `RETURN` that may be taken), so the result set may be missing altogether rather than empty. Only a result after which every result may be missing too has it, so the result sets a client receives are always the first ones listed.

It is also a result set that a call declares, with `EXEC … WITH RESULT SETS`, and that SQL Server may refuse. The reason then has a detail that says so. SQL Server refuses a set that doesn't match
the declaration, with an error. A `TRY` in the called procedure may take that error, and then the call succeeds without the set. That is said in two cases:

- **The procedure sends a set there, inside a `TRY`, that doesn't match or isn't known to.** Correct the declaration, or the query.
- **What the call runs can't be read**, such as dynamic SQL, which may hold such a `TRY`.

The sets after a refused one arrive in its place. So where a call declares several, the type of the first is a union of those that may arrive first.

**The way out of the second case** is to leave out `WITH RESULT SETS`, so that nothing refuses the set, and declare the results under
[`results`](../configuration.md#declared-results-results) in the config file: those of the procedure that is called or, for `EXEC (N'…')` and `sp_executesql`, which have no name to declare, those of the
procedure that runs them. The set is then always there, and the generated validator checks it. The server no longer converts its values to the types the call declared.

Declaring results while the call keeps `WITH RESULT SETS` doesn't settle it, since they say what a direct call returns ([decision 0287](../decisions/0287-declared-results-say-what-a-direct-call-returns.md)). A JSON Schema names no SQL type: a `json` or an `xml` column is truthfully declared a string, and the server refuses it for a `varchar`.


## What it rests on

Observed against SQL Server in `A_result_set_whose_statement_does_not_run_is_not_handed_over` (`MssqlDriverObservationTests`), and, for a set that is refused,
in `A_set_whose_error_the_callee_takes_does_not_arrive_and_keeps_its_place` (`ExecObservationTests`). Why: [decision 0276](../decisions/0276-a-try-may-take-a-declaration-s-error.md).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
