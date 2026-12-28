# A definition counts only where it is surely committed

**Date:** 28 Dec 2026

**Decision.** A script's definition, or its drop of an object, that is in a transaction counts only where the script surely commits it. Where it may be rolled back, the
object is unknown, with the reason `redefined` and the place where the transaction begins, whether another definition stood before it or not. The older definition is never
claimed in its place. That covers a procedure, a function, a view, a table, a type, a synonym, a sequence, an XML schema collection and an assembly, and
`ALTER COLUMN … DROP MASKED`, which leaves the mask where it isn't surely committed.

**Context.** SQL Server rolls back a transaction that is still open when its connection ends. So a script that begins one and never commits it leaves the database as it was, and
haruspex described the script's definition: `ALTER PROCEDURE` in such a script gave the results of a procedure that isn't there.

**How it is read.**

- **One reading, with a script's keys.** Which `COMMIT` surely runs, which `ROLLBACK` may, and what a procedure or a trigger that the script runs may undo are as
  [decision 0217](0217-what-the-project-s-code-does-counts-wherever-it-is-written.md) says of a key that a script adds. A `COMMIT` under a guard on `@@TRANCOUNT`, `@@ERROR` or
  `XACT_STATE()` counts by what the guard surely is.
- **A later definition that surely stands ends the doubt:** an `ALTER`, a `CREATE OR ALTER`, or a drop and a `CREATE`. A plain `CREATE` doesn't, since the server refuses it
  where the older definition stands.
- **An object that the transaction doesn't name** keeps its definition.
- **Each file has a connection of its own,** as `sqlcmd` gives it when it is run once for each. So a transaction ends with its file. Were all the files run on one connection, a
  file left open would put every later one in doubt, and a later file's `COMMIT` would keep it.
- **Whether the statement runs at all** stays the README's assumption: "**Every script deploys without an error** … The same goes for a `CREATE` that a script skips by a `RETURN` or a
  `GOTO`". The sentence went on "or rolls back", and no longer does. It covers a `ROLLBACK` that runs only after an error, as in `IF @@ERROR <> 0 ROLLBACK`, and one in a `CATCH`
  that raises the error again to the script's caller. It says nothing of a `CATCH` that keeps the error to itself, or of one inside a `TRY` that does, so what is around such a one is in doubt.
- **What ran before the definition** may have left a transaction open, outside one of the script's own or inside it, where the script's `COMMIT` then ends one level of two. A procedure is taken to have done so only where the project's code turns `IMPLICIT_TRANSACTIONS` on. A trigger, or a
  procedure run inside `TRY`, that has a `BEGIN TRAN` may leave it open with no error too. It nearly always commits it, and nothing tells the two apart. To count it would cost every definition after an `INSERT` in
  AdventureWorks, 8 of its 10 procedures. So it isn't followed, and the README says so.
- **What claims less counts wherever it is,** rolled back or not: `NOCHECK`, `ADD MASKED`, an `ALTER TABLE` that changes a column, a foreign key with an action, a trigger.
- **The procedures that write extended properties** run no code of the project's but a trigger on the database, so a call of one between a definition and its `COMMIT` costs nothing.

**Why unknown, and not the older definition.** Which of the two stands is known where a `ROLLBACK` surely runs. But a script that does that on purpose is rare, one that was
meant to commit is likelier, and the reason with its place says what to mend.

**What it costs.** A script with one object and no transaction, and the forms `BEGIN TRAN … COMMIT`, `IF @@ERROR <> 0 ROLLBACK ELSE COMMIT` and the script that a schema comparison writes with
`SET NOEXEC ON`, cost nothing. In doubt though a script without an error commits them are definitions under `IMPLICIT_TRANSACTIONS`, after a `ROLLBACK` to a savepoint, after a transaction that an `IF` or a `WHILE` both begins and commits, and in a script that keeps its errors in a temporary table, as SqlPackage's does.

**Observed** on SQL Server 2025 RTM-CU10 (`UncommittedDefinitionObservationTests`): each kind of object, left open, rolled back and committed; a name without a schema that finds
`dbo`'s object where the module's own schema has one only in such a transaction; and the drop of a mask, after which a caller without `UNMASK` still reads the mask's value.

In code: `ScriptProgress.Definitions`; `ScriptDefinitions`; `SchemaDeclarations.MayBeUndone`; `RedefiningStatement.Transaction`.
