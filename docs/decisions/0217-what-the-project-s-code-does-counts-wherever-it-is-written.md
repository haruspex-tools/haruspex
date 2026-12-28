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
- **What such a script does to another definition by its plain name (added 26 Dec 2026)** counts in two cases that its own `ALTER` or `DROP` doesn't cover.
  - *A string that it runs* and that alters or drops a view, a function or a procedure, or makes a trigger. A string that only creates one is a stub, or is refused.
  - *A name that passes to another object:* tables, views, synonyms, procedures, functions and sequences share one set of names, so after `DROP VIEW dbo.stock` a `CREATE SYNONYM dbo.stock` reads another object without an error (observed:
    A_name_that_a_script_gives_to_an_object_of_another_kind_reads_that_object). It takes a statement that takes the name away, by a drop, a rename or a transfer, and one that makes it again.

  - *A name written without a schema* needs only one of the two. A procedure of `arch` that reads `stock` finds `arch.stock` before `dbo.stock`, so a `DROP SYNONYM arch.stock` leaves it
    `dbo`'s, and a string that creates `arch.stock` takes it from `dbo`'s (observed: A_name_without_a_schema_reads_what_a_script_leaves_in_the_modules_own_schema).

  A write through a name that a view may take is unknown where the project doesn't define that view, since the triggers of the tables underneath fire
  (observed: A_write_to_a_name_that_a_script_gives_to_a_view_fires_the_triggers_underneath). A foreign key with an action counts wherever it is added, as a trigger does (observed: A_foreign_key_a_string_adds_fires_the_triggers_of_its_table).

  Nothing that a script does before the definition in the same script counts, so a stub that an `ALTER` fills and a `DROP` before a `CREATE` cost nothing.
- **Dynamic SQL that such a script runs itself (added 25 Dec 2026)** defines nothing, as above, but what it does to a table counts: a check
  it turns off, a load past the checks, a key it drops, a column it alters. It never turns a check on again: the text may return
  before it does, or run in another database, and so may the batch that runs it. Its text may be in quotation marks or brackets, which the
  parser takes for a name, and an `INSERT … EXEC` runs it too. This costs a script that validates through a string what the check proves, a deployment script's
  included, where it counted before. Write the `ALTER TABLE … WITH CHECK CHECK CONSTRAINT` in the script itself instead.
- **A script's own statement turns a check on again only where it certainly runs, on the same database's table (added 25 Dec 2026).** So not after a `USE`, or a `SET` of an option
  that may stop what follows (`NOEXEC`, `FMTONLY`, a `SHOWPLAN`), that comes between it and the `NOCHECK`; nor after a `RETURN`, `GOTO` or `THROW` between them in its own batch; nor before a `ROLLBACK`; nor in a
  transaction begun between them that no statement of a batch's own commits; nor after one
  begun in a loop, by a `WHILE` or a `GOTO` back, since each pass may begin another; nor in a loop that also turns `IMPLICIT_TRANSACTIONS` or `ANSI_DEFAULTS` on, wherever it does; nor after a string the script runs leaves a transaction open, or before one that rolls back; nor after such a `USE` or `SET` in a loop, though it is written before the `NOCHECK`; nor where the two name different databases, the one a procedure is called in included (`stock.sys.sp_executesql`).
- **Nor does a validation count where a procedure or a trigger of the project may undo it without an error (added 26 Dec 2026).** One that leaves a
  transaction open keeps the script's own statement from being committed, and one that rolls back takes away what isn't committed yet (observed:
  A_procedure_or_a_trigger_can_undo_what_a_script_validated). Two questions are asked of the whole project: whether any of its modules may do the one, and whether any may do
  the other. They are asked only where the script runs something that may lead to one:
  - An `EXEC` may lead to a procedure that turns `IMPLICIT_TRANSACTIONS` or `ANSI_DEFAULTS` on. One that leaves its own `BEGIN TRAN` open, or fails before its
    `COMMIT`, raises an error (266, or its own), and every script is assumed to deploy without one ([decision 0080](0080-the-last-definition-in-a-script-stands.md)).
    So a `BEGIN TRAN` counts only where the `EXEC` is inside the script's `TRY`, which keeps the error from the caller.
  - A write may fire a trigger on a table. The validation itself, an `ALTER TABLE`, may fire one on the database, so where the project has one that is always asked. A trigger
    that leaves a transaction open raises nothing, so its `BEGIN TRAN` always counts. One kind may fire the other, so what a trigger may do is asked of both kinds, and
    of every procedure where a trigger runs any.
  - A `ROLLBACK` counts only from the validation to the script's own `COMMIT`.

  No call is followed by its name: a synonym, a variable, a cascade, a view's `INSTEAD OF` trigger or a trigger inside a trigger can hide it, and each one missed would
  be a wrong claim. That costs two scripts their claims though the procedure they run is harmless: one that runs it inside `TRY` before the validation, where any module begins a
  transaction, and one that runs it before the `COMMIT` of the validation, where any rolls one back. To doubt every `EXEC` would cost the ordinary script, which loads the
  rows through a procedure between the `NOCHECK` and the validation. SQL built at run time, as in `EXEC (@s)`, a module of another database, even one whose package the project references, a CLR module and one the project doesn't have are assumed
  to do none of this, as above. A module or a string that doesn't parse does what its words say, and one encrypted in an extract may do anything.
- **A key that a script adds to a table counts only where the script surely leaves it (added 27 Dec 2026).** That holds of a primary key, a unique constraint and a
  unique index alike, and an `ALTER TABLE` or a `CREATE UNIQUE INDEX` after its table is how AdventureWorks writes each of its keys. A script that runs without an error may still not
  add one (observed: `SkippedKeyObservationTests`), so these don't count:
  - one after a `RETURN`, `GOTO` or `THROW` in its batch, at any depth;
  - one in a transaction that is rolled back, or that no statement that surely runs commits. A key added before the transaction began stays;
  - one after a `SET` that turns on `NOEXEC`, `FMTONLY` or a `SHOWPLAN`, in a block, a `TRY` or a loop too, until a batch's own statement turns it off. Under an `IF`, unless both its
    arms have one, or in a `CATCH`, such a `SET` is a guard, and haruspex assumes that it didn't stop the script, as the README says: what it claims is of a script that ran to its end, and
    a database where the guard stopped it wasn't deployed whole. The server skips the key there without an error. A `RETURN`, `GOTO` or `THROW` under an `IF` counts all the same.
    That costs no key of the corpora, and to count the `SET` would cost AdventureWorks every key its script adds, since it has two such guards before them and turns neither off;
  - one in a batch that is only parsed. `SET PARSEONLY` works when its batch is parsed, whether or not it is reached, so the last one written in a batch, under an `IF` that is
    false or after a `RETURN` too, says whether the whole of that batch runs, what stands before it included, and those after it. An `OFF` ends it in the same way. One in a
    string that `EXEC` runs is that string's alone, and SQL Server refuses one in a procedure;
  - one that a procedure or a trigger may undo, as for a validation above, but for a module that the same script creates after the key, and after the `COMMIT` of its transaction.

  That exception is what keeps AdventureWorks' keys: it writes rows before them, and creates its triggers and procedures after. The module's `CREATE` must be a plain one that
  surely runs. That the `CREATE` would fail on a database that had the module isn't why it holds, since a script goes on after a failed
  statement. It holds because on such a database the script's own key is there from the run before, and the older key stands when the second `ADD` fails. So a script
  run twice was observed, with a module that leaves a transaction open or rolls one back
  (`SkippedKeyObservationTests.A_script_run_again_with_a_module_it_creates_after_the_key`):

  | The script, with its module created after the key | After one run | After two |
  |---|---|---|
  | creates the table and adds the key | key | key |
  | the same, with a `DROP TABLE IF EXISTS` first | key | none |
  | the same, with a `DROP CONSTRAINT IF EXISTS` first | key | none |
  | creates the table and adds the key, on a database that had the table and the module and no key | none | none |

  So there is no exception where any script of the project, in a body too, may drop, rename or move the key's own table, or drop a constraint or an index of it (`DROP_EXISTING`
  does), nor where any of them may do so to the module or to the table or view its trigger is on, since a script may run
  another's procedure before the `CREATE`. Nor is there one for a module whose `CREATE` a guard after the key may skip, as `IF OBJECT_ID(…) IS NOT NULL SET NOEXEC ON` does, or a `USE` after it may
  send to another database. A guard or a `USE` before the key counts too where it may run again after it: in a loop, before a `GOTO` back, or in a batch with a `GO 2`. Names are compared by the project's collation. One without a schema may be of any schema.
  A variable in a name, `sp_MSforeachtable`, a `DROP SCHEMA`, and an `sp_rename` whose old name isn't a literal may each mean any object. A
  file that doesn't parse counts by its words outside its comments, and a script that runs a string that doesn't parse has no exception. A string that says `DROP`
  counts too, since SQL built when the script runs may hold it: by the names in it where it parses, the last of which may go on where no `;` ends it, and otherwise as any object of the kind that the word after `DROP` says, a module only in the script itself. A `DROP DATABASE` takes the
  modules with it. The order of a folder's scripts isn't known, so a module of another script always counts. The last row rests on the README's assumption that every script
  deploys without an error: the module's `CREATE` fails there. So does a trigger that ran a procedure not yet created, so dropping the one of the two that does nothing to
  a transaction itself costs no key.

  One under an `IF` never counted, `IF NOT EXISTS (…)` over its own name among them. A `USE` changes nothing: a folder's scripts are read into one database, whichever they
  switch to ([Sources](../../src/Haruspex.SqlServer.Sources/README.md), "One database").
- **A `COMMIT` or a `ROLLBACK` under a guard counts by what the guard surely is (added 28 Dec 2026),** for a key. Before, a `COMMIT` under an `IF` was none, which cost a script that ends in
  `IF @@ERROR <> 0 ROLLBACK ELSE COMMIT` its keys. A guard is known where it tests only these:
  - *`@@TRANCOUNT`,* which is 1 or more while a transaction is open. So `IF @@TRANCOUNT > 0 COMMIT` commits, one level: after two `BEGIN TRAN`, one of them leaves the
    transaction open. `WHILE @@TRANCOUNT > 0 COMMIT` ends every level, as a `ROLLBACK` does. One that is true at some depths alone, as `@@TRANCOUNT > 1`, says nothing.
  - *`@@ERROR`,* which is 0 in a script that raises no error. The README's assumption covers that: "**Every script deploys without an error** … A statement the server
    refuses leaves the definition that stood before it, and haruspex describes the one in the script." So `IF @@ERROR <> 0 ROLLBACK` isn't taken, and its `ELSE` is. The assumption doesn't cover
    `RAISERROR … WITH SETERROR`, which sets `@@ERROR` with a message that is no error, in a procedure or in a trigger that nothing names too. So where anything of the project has one, no guard on `@@ERROR` counts.
    Nor does the assumption cover an error that a `CATCH` keeps to itself. In that `CATCH`, `@@ERROR` is the error's number, so a guard on it there says nothing. After it `@@ERROR` is 0 again, unless
    the `CATCH` is left at once by a `RETURN` without a value, a `GOTO` or a `BREAK`, before anything that sets it to 0. A declaration without a value, a label, a string or a procedure that does nothing, `LINENO`, and a `SET` that works when its batch is parsed, as `SET QUOTED_IDENTIFIER`, don't. Then the number stays, for the next batch and
    for the caller of a procedure too, so such a `CATCH` anywhere in the project counts as `SETERROR` does. A `ROLLBACK`, an `IF`, a `PRINT`, a query or a write before the exit sets it to 0. A statement that haruspex doesn't know to do so is taken not to.
  - *`XACT_STATE()`,* which is 1 in such a transaction, and anything but 0 in any. An error that a `CATCH` keeps to itself may leave it at -1 until the batch ends, and the
    assumption doesn't cover that either. So in such a `CATCH`, and after a `TRY` or an `EXEC` in its batch, only a test that is the same for 1 and -1 counts. In a loop, or before a `GOTO` back, that goes for a test written before the `TRY` too.

  A guard that tests anything else beside them, a variable, a query or a temporary table of errors, says nothing. A `COMMIT` in a `TRY` counts, and the `ROLLBACK` in its `CATCH` doesn't, where the `CATCH` surely raises an error of its own, by `THROW` or a
  `RAISERROR` whose severity is written as 11 or more: a script without an error didn't come there. That holds only where no `TRY` around it may keep that error. Where a `CATCH` may keep the error to itself, no error says that it ran, so both are in doubt. After a `THROW` or such a `RAISERROR` that
  surely runs, the script isn't one without an error, so nothing after it commits a key for certain, a plain `COMMIT` included.

  All of it was observed (`GuardedCommitObservationTests`). Twelve ways were found in which a script commits a key that wasn't claimed. Seven are claimed now. Two raise error 266, a
  string that begins the transaction and one that commits it, so they stay in doubt. So do the other three, though they raise none: a transaction that `IMPLICIT_TRANSACTIONS`
  begins, a `ROLLBACK` to a savepoint, and SqlPackage's script, whose guards read a temporary table. A check validated in
  a transaction keeps the stricter rule above.
- **`sp_MSforeachtable` and `sp_MSforeachdb` (added 25 Dec 2026)** run each command written as a literal, and `?` in it, or the character
  `@replacechar` gives, may be any table. They only ever weaken: a table that `@whereand` leaves out is not checked again.
- **A name through a SQLCMD variable that nothing sets (added 25 Dec 2026)** may be any that the rest of it allows. `ALTER TABLE
  [$(Schema)].stock` counts for every table called `stock`, `dbo.[$(Prefix)_stock]` for each of `dbo`'s whose name ends in `_stock`, and
  `[$(Schema)].[$(Table)]` for them all. In a string, a name such as `$(Schema).stock` is read as if it were in brackets: the parser refuses it as
  written, and a string that doesn't parse gets no message, as the same name in a statement of its own does (HAR1001). The alternative was to count it for every table whatever else is written, as a deployment script's is
  ([HAR1021](../diagnostics/HAR1021.md)). That loses the claims of tables the statement can't be about. It takes the
  value to be part of one name, as the README's assumption about a variable's value says. The one exception is `sp_rename` of a column or
  an index with a variable in the last part of its name, as `'$(Column)'`, `'dbo.$(Column)'` or `'$(Table)price'`: the value may hold the
  table's name too, so the rename counts for every table. In `'$(Database).dbo.$(Column)'` the schema is written, and it counts for that schema's.
- **So may every other object's (added 26 Dec 2026).** `ALTER VIEW [$(Schema)].stock` may change `dbo.stock`, and `ALTER VIEW dbo.stock` a view the
  project defines as `[$(Schema)].stock` (observed: A_statement_through_a_variable_changes_the_object_its_value_names). Two names written alike are
  one object, so a project that writes one variable throughout loses nothing.
  - A procedure, a function or a view is doubted by an `ALTER`, a `CREATE OR ALTER` or a `DROP` of its kind that may be about it. A `CREATE` alone isn't
    counted: the server refuses it where the object is there. Nor is a `DROP` that its script runs before the object's own `CREATE`.
  - A synonym, a sequence, a type or an XML schema collection is doubted where such statements may both take it away and make it again, by the rule above for a name with its schema.
  - A trigger is on each table or view that its own may be, and a foreign key that changes rows is between each two tables that its own may be. A table that only a string makes is one of them
    (observed: A_trigger_through_a_variable_may_be_on_a_table_that_only_a_string_makes). A `DROP TRIGGER` never counts,
    since it would only claim more.
  - An argument of `sp_rename` may be written as a name, `[dbo.stock]` or `"dbo.stock"`, whose text is the name it means (observed: A_rename_s_arguments_may_be_written_as_names).
  - A view made as `[$(Schema)].stock` may be in the schema of a procedure that reads `stock`, and so be what it reads in place of `dbo.stock`.
  - A write through a synonym that may be made again may fire the triggers of the table it is then for.
  - An object, a check, a key or a column that `sp_rename` names through a variable may be any that the name allows, with the variable in brackets or without them.

  The reason names the statement and says that a variable is in one of the two names. The alternative was to say so with a new diagnostic. HAR2003 already says
  that the definition which applies isn't known, and the fix, to give the variable a value or write the name, is in its page.
- **A table that a statement needs and the project doesn't define (added 27 Dec 2026)** is in the database all the same. `ALTER TABLE arch.stock`,
  an index or a trigger on it, a foreign key that references it, and a view or an inline function that reads it each fail without it. So `stock` in a module of `arch` means it, not `dbo.stock`, and what reads it is unknown
  (observed: A_name_without_a_schema_is_the_table_that_another_statement_needs). A `DROP TABLE` doesn't count: with `IF EXISTS` it runs without the table.
  Nor do the other statements that fail without it: `ALTER INDEX`, `DROP INDEX`, `CREATE STATISTICS`, `TRUNCATE TABLE`, `DISABLE TRIGGER`, `GRANT`, a script's own `INSERT`, `sp_rename` of a column and
  `sp_addextendedproperty`. The README lists what counts. The alternative was to say in the README
  that a project defines each table it has. Here the project itself shows that it doesn't. Where nothing shows it, the name is still taken for `dbo`'s, and the README says so.
- **A string with a SQLCMD variable where no name can go (added 26 Dec 2026)** is read with the variable as a number: `EXEC ('ALTER TABLE dbo.stock NOCHECK CONSTRAINT ALL; SET
  ROWCOUNT $(Rows)')` turns the checks off whatever `Rows` is. One that no such reading makes parse (`SET $(Option) ON`) does something unknown to
  every object and type it names, in a string that it holds too (`EXEC (''ALTER VIEW dbo.stock …'')`, `sp_rename ''dbo.stock''`), as a deployment script that can't be read does, and may create a trigger if it says `TRIGGER`. Either may also add a foreign key with an action between two tables it names, if it says `REFERENCES`, and give a name that is written to a view or a synonym of a table with a trigger, if it says `VIEW`, `SYNONYM`, `sp_rename` or `TRANSFER` (observed: A_string_that_can_t_be_read_may_add_a_foreign_key_with_an_action). Both were passed over
  before, though the server runs them (observed: A_string_with_a_variable_where_no_name_can_go_runs). A variable that is a whole part of a name there may be any of them, a schema's as in `$(Schema).stock` too, since a table can stand before the dot (`DROP INDEX $(Table).ix`). A string that is a variable alone, `EXEC ('$(Command)')`, names
  nothing and is assumed to do nothing that a claim rests on, as `EXEC (@s)` is. One that doesn't parse and has no variable is refused by the server whole (observed: A_string_that_can_t_be_parsed_is_refused_whole).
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
`ForEachCommands`; `ModuleTransactions`; `TransactionGuards`; `WrittenName`; `VariableNames`; `NameChange`; `NeededTables`;
`ChangedName`; `UnreadScript`.
