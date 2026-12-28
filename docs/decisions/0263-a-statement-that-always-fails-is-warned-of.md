# A statement that always fails is warned of

**Date:** 27 Dec 2026

**Decision.** A statement that fails whenever it runs, in a procedure or trigger SQL Server creates, gets a warning, [HAR2113](../diagnostics/HAR2113.md), with the error. The message says "every
call" only where a call that misses the statement fails too, and otherwise "each call that reaches it". The results stay as they are, and so does the exit code.

**Context.** A result is listed only where a call that ends well may return it. A procedure whose every path meets such a statement so lists no result set, which reads as a procedure that returns
nothing. No unknown says why, since nothing is unknown, and there was no warning, since the server creates the module.

**Which calls fail** (observed at levels 100, 120, 160 and 170, in procedures and in triggers: `FailingStatementObservationTests`). The server compiles a statement before anything runs where it can find all it
names. An error it finds then ends every call before the first result, reached or not. A name that may be absent has the statement wait until it runs.

- A `CREATE TABLE` with a column twice (2705) names nothing that waits, so it fails every call.
- A `SELECT … INTO` with a column twice (2705), and a `SELECT` that sets variables with `FOR XML` or `FOR JSON` (6819), fail every call where each name is a table, a view or a function the server surely has
  before the module. Over a temporary table, a synonym or a missing table, or with `OPTION (RECOMPILE)`, a call that misses the statement ends well.
- A temporary table's column named twice (264), a variable set beside a column it can't take (425, 426, 4187, 549 or 42204, by the pair) and a rowset function the level lacks (208) fail each call that reaches them.
- An `INSERT … EXEC` fails for what its callee does (13602, 8164). A `TRY` around it takes the error, so the message speaks of the statement and not of the call. It is said only where nothing else
  ends a path of the callee, at any depth, since a callee that may throw fails for that instead.

**What finds them.** `FailingStatements` reads the text of each body, so that a statement no path reaches is found. The walk notes the two kinds that need more than the text: a variable beside a column, which
needs the column's type, and `INSERT … EXEC`. Each is said only where every visit of the walk fails and the walk wasn't stopped: a loop that alters the table runs the second time what fails the first. Neither is said from a visit in which a caller made a temporary table. The project's callers aren't all there may be: an application,
or a procedure the run leaves out, may make a table over which the statement runs. A procedure the run selects is walked by itself too, so what fails without its callers' tables is still said. A trigger isn't walked,
so those are not found in one.

**Where the module isn't created.** Nothing is said of a module that another warning surely says the server refuses. A column the server can't find in the failing statement, or in one after it, isn't looked for, as the
walk ends there, so there the warning stands though the server refuses the module (207). It is still true: no call succeeds, and the message says another error may come first.

**Alternatives.**

- *Make the results unknown.* They are known: no call that ends well returns any.
- *List the results an ending call sends first.* A caller receives an error, not those results.
- *An error.* It would stop a run that passes, for a claim that holds.
- *Say "every call" of them all.* It is untrue where a call takes another path.
- *Warn of `THROW` too.* It is there to fail.
