# What a script renames is doubted, not followed

**Date:** 26 Dec 2026

**Decision.** `sp_rename`, `sp_changeobjectowner` and `ALTER SCHEMA … TRANSFER` in a script take away every claim that rests on what they
rename or move, and on whatever has the name they give. What the database then holds isn't worked out. The reason names the
statement and its place, and the remedy is to write the change into the object's `CREATE`.

**Context.** [Decision 0217](0217-what-the-project-s-code-does-counts-wherever-it-is-written.md) counts a rename in a body, a query file or a
deployment script. In the database's own scripts one wasn't seen. After `EXEC sp_rename 'dbo.plant', 'spare'` and then
`EXEC sp_rename 'dbo.shrub', 'plant'`, a read of `dbo.plant` was claimed from the first table and returned the second's rows.

**Why it isn't followed.**

- A rename may fail and the script go on. The server refuses a new name that is taken (15335) and a column that a check, a computed column or a
  schema-bound view reads (15336). The old claim is then right, and one that followed the rename wrong.
- The new name isn't read as T-SQL. `'[size]'` makes a column whose name has the brackets, and `'dbo.spare'` a table named `dbo.spare`.
- A view keeps its columns' names when its table's are renamed, until it is refreshed. So where two columns swap names, the view's names stay
  and their types cross.
- The 13 public corpora hold no rename or transfer outside a procedure's body.

**What each takes away.**

| What is renamed or moved | What is no longer claimed |
|---|---|
| A table, view, function or procedure | Anything of it but a procedure's parameters, or of an object declared under the new name |
| A column | Anything of its table or view, and of what a view over the table reads from it |
| A type, sequence or synonym, or an XML schema collection moved | What either name means |
| A check or a key | The check's bounds or the key's uniqueness |
| An index | Its uniqueness |

A name without a schema is unknown where the object it finds may now be another. A write to a name is also taken to fire the triggers of any
object that may have been given that name, by way of other names too.

**A procedure's parameters are still claimed from its `CREATE`**, whatever a script renames or alters. After two procedures swap names,
the generated function may ask for an `int` where the server now takes a string. An `ALTER PROCEDURE` in another script leaves them
as wrong, and did before this decision.

**Three reads ask for any change of a table, not a rename alone.** `WITH RESULT SETS (AS OBJECT dbo.plant)` and `OPENXML … WITH dbo.plant` took
the columns of the table's `CREATE`, and a read of another database's table did too, whatever its own project did to it later. All missed an
`ALTER TABLE` elsewhere as they missed a rename, so each now loses its claims after either. One that only adds a check or a key takes nothing away.

**How a call is read.** `sp_rename` splits the old name as `PARSENAME` does, so `ObjectNameText` does too, and a test compares them over 51 strings.
The server takes `sp_rename`, its parameters' names and its kinds in full-width letters too, and `sp_executesql`, so each counts where it may be
the one meant.
A name it can't split, or a kind that isn't one, renames nothing. Without a kind, `'dbo.plant.height'` may be a column or an index, and each
is counted. `STATISTICS` is read as `INDEX`, since the server renames an index by it.

**A name in a variable may be any name.** A script and a deployment script run with the deployment, so an old name in a variable takes away every
claim in the source: with `'COLUMN'`, those of tables and views, and with `'INDEX'`, those of keys. One such line can make a whole project
unknown. Each reason names it, and writing the name as a literal mends it. A new name in a variable takes away the claims of every
object in the schema.

**One case keeps its claims.** A script that renames or moves an object aside and then creates the one of its name defines the new one. It
doesn't where any other statement may take the name away or give it to another object, since the `CREATE` may then fail.

**What isn't seen.**

- A body or a query file whose old name is in a variable. With this helper, a script that runs `EXEC dbo.mv 'dbo.plant', 'spare'` and then
  `EXEC dbo.mv 'dbo.shrub', 'plant'` leaves a wrong claim of `dbo.plant`:

  ```sql
  CREATE PROCEDURE dbo.mv @a nvarchar(99), @b sysname AS EXEC sp_rename @a, @b;
  ```

  To count it would leave every project that holds such a helper with nothing claimed, whether or not it is ever run. Decision 0217 accepts
  the same limit for SQL built at run time.
- A call whose procedure's name is itself in a variable, `EXEC @p 'dbo.plant.height', 'size'`.

**What it costs.** A rename that fails or is rolled back takes away claims that were right. So does one of a constraint set aside with its table,
where the new table's constraint has the old name.

**Alternatives.**

- *Follow a rename that is written as literals and surely runs.* It would keep the claims of a project that renames in its scripts. It needs proof
  that nothing depends on what is renamed, which other scripts may add to.
- *Report the statement and claim as before.* A warning beside a wrong type leaves the type wrong.
- *Doubt a body's old name in a variable too.* It would close the limit above, at the cost given there.

**In the code:** `Renaming`, `NameChanges`, `ColumnRename`, `Moves` and `SetAside` in `Haruspex.SqlServer.Sources`; `NameChange.Replacing` in the
model; `FiredTriggers`. `RenamedObjectObservationTests` runs each case on SQL Server 2025 beside what haruspex says of it.
