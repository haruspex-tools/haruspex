# The unknown reason `trigger-results`

An unknown reason, `IrUnknownReason.TriggerResults` in the IR's model. A value or a result is unknown because a trigger it fires may return results of its own.

## What it means

A statement fires a trigger that may return result sets of its own, which arrive among the procedure's: one of the project, on a table or for DDL, or one of another database a DDL statement names, which can't be seen. SQL Server allows it unless the server's `disallow results from triggers` option is on, which it is not by default.

A trigger `ON ALL SERVER` that the project has always counts for the events it is for. One it doesn't have can't be seen, and is assumed not to return results ([decision 0216](../decisions/0216-a-ddl-trigger-counts-where-the-project-has-it.md)).

## What to do

To change it, make the trigger return nothing. Or, for one value, override its type under `"paths"` in the config file, with `"type"` and `"import"`; for all that a procedure returns, declare the results in the config file's `"results"`.

## What it rests on

Observed against SQL Server in `Results_from_triggers_are_allowed_by_default` (`DmlObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
