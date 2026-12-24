# A warning over a table needs SQL Server to surely create it

**Date:** 22 Dec 2026

**Decision.** A definition with an error of its own is warned of ([HAR2109](../diagnostics/HAR2109.md)) only where SQL Server surely
creates every table, type and sequence it rests on. One is sure only where everything in its definition is of a form seen to be
created. Any other form is a doubt, and a doubt silences the warning. This replaces the gap
[decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) left, where a table counted as created unless one of a few
errors was found in it.

**Context.** SQL Server defers a procedure's statement over a table that isn't there, so a procedure over a refused table is created
and fails when it runs. "Cannot be created" is then untrue of it. The server refuses a table for some hundreds of reasons: two primary
keys, a key too wide, a foreign key to a table that comes later, a `CHECK` that compares `text`, a name an index has. Only a
few of them were looked for.

**What follows from it.**

- The list is of what is accepted, in three places: `SurelyCreatedTable` for columns, types, keys, foreign keys, names, clauses and
  sizes, `AcceptedExpressions` for computed columns, `CHECK`s and `DEFAULT`s, and `SurelyCreatedType` for alias types and sequences. A
  reader notes the first clause it doesn't know (`TableCreation.NotRead`), so a clause ScriptDom or DacFx adds is a doubt until it is
  observed.
- What stands around a definition in its script is asked too (`ScriptCreations`). A statement that doesn't bind stops its whole batch, so
  a `SELECT`, or a second `CREATE TABLE` or `CREATE TYPE` that is refused, can keep a table from being made though it stands after it. Only
  a few statements are known to be harmless, and the definitions of one batch are sure only together. A type isn't there yet for the rest
  of the batch that makes it (2715), while a table or sequence is.
- A `CHECK` written before a `DEFAULT` that is a sequence's next number is refused (11719), and one after it isn't. A package doesn't say which
  comes first, so there a table with both is a doubt.
- A transaction, a change of user, a `SET NOEXEC`, a `USE` between definitions, a rename, a drop and what comes later in the same script are
  doubts too, in dynamic SQL written as a literal as well. SQL built at run time, and what a procedure does that a script runs, aren't known. A `SET NOEXEC ON` under an `IF`,
  as an install script guards itself with, stops the script's procedures with its tables. So it is a doubt only to other files, unless
  the script says `SET NOEXEC OFF` anywhere. The order of two scripts isn't known, so nothing is made of it.
- Two foreign keys with actions are accepted where the tables they reach back through actions share none (1785).
- A table type is read by a table's rules, with less allowed: its expressions may call no function of the project and
  name no column of a CLR type such as `hierarchyid` (2785), and may draw from no sequence (11719).
- A project's schemas are part of the question. A table in a schema that the project doesn't create may be refused (2760), so it
  counts only in `dbo` or in the schema of the definition that reads it. A schema is created only where its own script surely creates it.
- A DACPAC's tables are held to the same list, whoever built or extracted it, from the properties DacFx writes. A package without a
  property didn't have the clause: a zero is written.
- Every form listed is run on a server at 100, 160 and 170, and so are tables made at random of the forms, from a seed that the
  failure names. One that haruspex is sure of and the server refuses fails the test, whatever the reason.

**What it costs.** A definition over a sound table gets no warning where the table uses a form that isn't listed: a `PERSISTED`
column, whose expression must be deterministic, a table with `WITH`, a filegroup or an index's `WHERE`. So does one over a table that shares its batch with a query or an `INSERT`. The definition is still left
unknown to its readers, for the same reason.

**Alternatives.**

- *Look for more reasons to refuse a table.* Each reason missed gives an untrue warning, and there is no list of them to finish.
- *Warn, and say the table may be refused.* The warning would then be of two things, and the more common one, a sound table, would
  read as doubtful.
- *Ask a server.* A run needs none, and has none to ask.
