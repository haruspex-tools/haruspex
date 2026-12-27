# What the project's code does counts wherever it is written

**Date:** 15 Dec 2026

**Amended by** [decision 0255](0255-what-a-script-renames-is-doubted-not-followed.md): a database script's own renames and transfers count too, and in a script or a deployment script so
does an `sp_rename` whose arguments are variables.

**Decision.** A statement that may make a project's definitions untrue counts wherever the project writes it: in a body, a query file or
a deployment script, and in dynamic SQL whose text is all literals, which is parsed and read as the statements it runs, its names the
caller's. Such statements are those that drop, create, transfer or rename an object or a type, disable or drop a key or a check, or load
rows past a check. Where one may change what a name means, a read of the name that it may come before or after is unknown, with the
statement and where it is as the reason. DDL built at run time, `sp_rename` with variable arguments included, is not seen, and haruspex
assumes it keeps the project's definitions true.

**It extends [decision 0216](0216-a-ddl-trigger-counts-where-the-project-has-it.md)'s rule to what the project's code does:** what
haruspex can see counts, and what it can't is assumed not to be there. A string built when the procedure runs has no text to read. To
count it would be to assume it may do anything, and so doubt every name in any project that builds dynamic SQL, for a case that is rare
in an application's database: a body that builds the name of a table it then drops or renames.

**What follows from it.**

- A name with its schema is doubted only where something may both take it away and make it again, since only then may it mean another
  object rather than none. A name without one is doubted where any such statement may make it in a schema searched before the one it
  means, or take that one away.
- A body's target without a schema is in the executing user's default schema (the `EXECUTE AS` user's, where there is one), and a drop or
  rename falls back to `dbo`. So it may be in any schema, and is counted in each.
- A database script's own top-level statements are the deployment, not something that runs later: its `DROP … ; CREATE` and its stub made by
  `EXEC` and then altered record nothing.
- **Dynamic SQL that such a script runs itself (added 25 Dec 2026)** defines nothing, as above, but what it does to a table counts: a check
  it turns off, a load past the checks, a key it drops, a column it alters. It never turns a check on again: the text may return
  before it does, or run in another database, and so may the batch that runs it. Its text may be in quotation marks or brackets, which the
  parser takes for a name, and an `INSERT … EXEC` runs it too. This costs a script that validates through a string what the check proves, a deployment script's
  included, where it counted before. Write the `ALTER TABLE … WITH CHECK CHECK CONSTRAINT` in the script itself instead.
- **A script's own statement turns a check on again only where it certainly runs, on the same database's table (added 25 Dec 2026).** So not after a `USE`, or a `SET` of an option
  that may stop what follows (`NOEXEC`, `FMTONLY`, a `SHOWPLAN`), that comes between it and the `NOCHECK`; nor after a `RETURN`, `GOTO` or `THROW` between them in its own batch; nor before a `ROLLBACK`; nor in a
  transaction begun between them that no statement of a batch's own commits; nor after one
  begun in a loop, by a `WHILE` or a `GOTO` back, since each pass may begin another; nor in a loop that also turns `IMPLICIT_TRANSACTIONS` or `ANSI_DEFAULTS` on, wherever it does; nor after a string the script runs leaves a transaction open, or before one that rolls back; nor after such a `USE` or `SET` in a loop, though it is written before the `NOCHECK`; nor where the two name different databases, the one a procedure is called in included (`stock.sys.sp_executesql`).
- **What a procedure or a trigger does to the script's transaction isn't followed (added 25 Dec 2026).** One that leaves `IMPLICIT_TRANSACTIONS` to begin a
  transaction, or that rolls the script's back and begins another, undoes a validation without an error, and the check is claimed all the same (observed:
  A_procedure_or_a_trigger_can_undo_what_a_script_validated). Its body is often in another file, and this reads one script at a time. To doubt
  every `EXEC` between a `NOCHECK` and its validation would cost the ordinary script, which loads the rows through a procedure between the two. SQL built
  at run time, as in `EXEC (@s)`, can do the same, and is assumed not to, as above.
- **`sp_MSforeachtable` and `sp_MSforeachdb` (added 25 Dec 2026)** run each command written as a literal, and `?` in it, or the character
  `@replacechar` gives, may be any table. They only ever weaken: a table that `@whereand` leaves out is not checked again.
- **A name through a SQLCMD variable that nothing sets (added 25 Dec 2026)** may be any that the rest of it allows. `ALTER TABLE
  [$(Schema)].stock` counts for every table called `stock`, `dbo.[$(Prefix)_stock]` for each of `dbo`'s whose name ends in `_stock`, and
  `[$(Schema)].[$(Table)]` for them all. In a string, a name such as `$(Schema).stock` is read as if it were in brackets: the parser refuses it as
  written, and a string that doesn't parse gets no message, as the same name in a statement of its own does (HAR1001). The alternative was to count it for every table whatever else is written, as a deployment script's is
  ([HAR1021](../diagnostics/HAR1021.md)). That loses the claims of tables the statement can't be about. It takes the
  value to be part of one name, as the README's assumption about a variable's value says.
- A deployment script that can't be read may hold any of these and any trigger; it counts as a trigger only where it may say `TRIGGER`,
  for the same reason as above: only DDL built at run time could create one without the word.
- A test framework that fakes a table at run time, as tSQLt's FakeTable does with a renamed table and a copy with nullable columns and no
  checks, makes the claims of the procedure under test untrue for the length of the test. The claims describe the deployed database,
  not a test's transaction.
- In the 13 public corpora, no figure changes between this and the alternatives below, measured on the day: the projects that build
  dynamic SQL write their tables with a schema, and those that build the most already have unknown results.

**Alternatives.**

- *Any dynamic SQL built at run time in a body doubts every name without a schema.* It is sound for names without one and simple. It costs
  every such read in any project that builds dynamic SQL anywhere, and still misses the faked table, which is named with its schema.
- *The same, only where the body holds a string literal that may say `DROP`, `CREATE`, `TRANSFER`, `sp_rename` or `RENAME`.* It costs less,
  and misses the same case; the words may also be built from parts.
- *Doubt every name, with or without a schema, wherever a body builds dynamic SQL.* It would catch the faked table, and leave every claim
  that rests on a definition unknown in any project that holds a test framework or a maintenance tool.

**In the code:** `WeakeningStatements`, the one walk that reads these statements; `NameChanges`; `LiteralDynamicSql`;
`ForEachCommands`; `WrittenName`; `NameChange`;
`ChangedName`; `UnreadTriggers`.
