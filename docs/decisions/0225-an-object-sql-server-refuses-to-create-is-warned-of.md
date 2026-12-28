# An object SQL Server refuses to create is warned of

**Date:** 18 Dec 2026

**Decision.** A view, function, procedure or trigger of the project that SQL Server surely refuses to create gets a warning of its
own, HAR2109, at its `CREATE`, whether or not anything reads it. The warning names the error the server gives and what creates the
object instead. What reads such an object stays unknown, with the same reason. Only a refusal that is sure is warned of: an
object the database's collation only may refuse, which the server may create, gets no warning.

**Context.** A view or inline function the server refuses to create, for a column list that doesn't match its query or for its
columns' names, was already unknown to its readers (`BoundQuery.Listed`), as was one whose `WITH` names a CTE twice
(`RepeatedCte`), but nothing said so at the object itself, and the readers' reason named no error. A project with such an object can't be
deployed as written, and one that nothing reads said nothing at all. Observed on SQL Server 2025 at compatibility 160 and 170
alike (`RefusedObjectObservationTests.cs`):

| Refusal | Error | What creates it |
|---|---|---|
| A `WITH` that names a CTE twice, anywhere in a view, function, procedure or trigger, after a `RETURN` too | 239 | rename one of the two |
| A view's column list shorter than its query | 8158 | a name for each of the query's columns |
| A view's column list longer than its query | 8159 | the same |
| A name twice in a view's column list | 8156 | each name once |
| Two columns of a name the collation takes for one, in a view or inline function | 4506 | another name with `AS`, or a view's column list |
| A column without a name, in a view | 4511 | a name with `AS`, or a column list |
| A column without a name, in an inline function | 4514 | a name with `AS` |

Where several apply, the server reports one first: 239; then a column list's length; then a name twice in it; and 4506 before
4511, wherever the unnamed column stands. A column list of the right length makes the query's own names irrelevant. A derived
table gives other numbers (8155 for a column without a name), which is why a view's are listed here as observed.

None of these is the error where the definition names something that is missing. A view or inline function resolves every
name first: over a table or function the project lacks, or a column its table lacks, the server refuses it for that (208,
4121, 207), and the remedy for 239 or 4506 doesn't create it. A procedure, trigger, or multi-statement or scalar function waits
to resolve a statement that reads a missing table, a temporary table or another database (deferred name resolution), and
checks that statement's CTEs only when it runs: the server creates it, and it fails at `EXEC` (observed:
`A_module_over_a_missing_object_is_refused_for_that_or_created`).

**What follows from it.**

- `ModuleRefusal` (Semantics) holds each refusal as a check, tried in the server's order: a body's own first (a CTE named
  twice, and from decision 0232 its derived tables', in `Binder.Refused`), `ModuleRefusal.OfColumns` for a view's or inline function's columns. The latter is null exactly where
  `BoundQuery.Listed` lists the columns, given known names, and a test over a grid of views holds the two together. A further refusal is one more check in its place.
- A refusal stands only where the definition names nothing that may be missing (`Binder.NamesOnlyTheProject`): each table, view and
  function it reads is the project's, as is each type and sequence it names, and each column it names is one a source it reads
  has or a name it gives. A temporary table, another database, a synonym or a system object counts as missing. So does a view or
  function the server doesn't surely create first (`CreatedModules`, observed: `RefusedObjectObservationTests.Reads.cs`): one
  refused for any reason, its writes and its level included; one that itself names something that may be missing; and one that
  reaches the module that names it, since of two that name each other one is created before the other exists. So does a table whose computed column, `CHECK` or `DEFAULT` names
  such a function, or a sequence the project lacks, or holds an operator the server refuses
  ([decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md)): the server doesn't create it, and a procedure over it is created. A table counts as there
  only where the server surely creates it, and so does a type or sequence ([decision 0236](0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md)), and a view or inline function
  ([decision 0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md)). Where any name may be missing, the object gets no warning and its readers no error number.
- `RefusedObjects` (Inference) warns of each object, from the same binding its readers use. A view's and an inline function's
  readers take the warning's reason (`Typer.NotCreated`), and the 239 reason they had (`RepeatedCte.Detail`) is the same sentence.
- A write to a table whose trigger the project defines but whose `WITH` names a CTE twice keeps what it had before: what the
  trigger's body would do stays unknown, since a rewritten trigger may do it. Where the server surely refuses the trigger
  (`ModuleRefusals`), the reasons say that it is never created as written, so the write doesn't fire it, rather than that it
  fires. Where its body reads a name the project lacks, the server may create it, and then the write fires it and it fails
  (observed: `A_write_fires_a_trigger_created_over_a_missing_table_and_fails`), so the reasons say either may be so
  (`TriggerRefusal`).
- An object defined more than once is left to HAR1002. A view or function over a refused one is refused too (208), but only
  because the other doesn't exist, so it gets no warning of its own.
- The warning can't be acknowledged in the config file: the fix is in the SQL.

- A table, type or sequence of the project is warned of as well, from [decision 0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md).

**Known gaps**, each refused by the server at `CREATE` and not warned of yet:

- A DDL trigger whose `WITH` names a CTE twice.
- A function that calls itself, or is called by one it calls, with a refusal the server checks before that call; and a module
  over a scalar or multi-statement function that names something missing, which the server creates unless it is
  `WITH SCHEMABINDING`. The rule above leaves both out.
- A procedure the server refuses with 239 although it names something missing elsewhere: in its outer query, another statement,
  or anything but the statement whose CTEs it checks. The rule above leaves it out, which costs a warning but claims nothing
  untrue.

The column check compares names, not scopes: a column that one source of the definition has, named where only another is in
scope, counts as found, and the server refuses that for 207 instead.

A derived table, CTE or `VALUES` list whose columns the server refuses, a construct the declared level refuses at `CREATE`, and a
variable set beside a column it can't hold or a column set twice, were gaps here; [decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) adds them, and
with them the reasons readers are given where a module names something that may not exist when it is created.

**Alternatives.**

- *An error that stops the run.* True, since the project can't deploy, but one bad view would stop the output for every other
  procedure. A procedure whose own `WITH` names a CTE twice is unknown rather than an error for the same reason.
- *Warn where a refusal is only possible.* A warning would then sometimes be false, of an object the server creates.
- *Treat a refused trigger as absent.* True of the project as written, but it would type writers that are unknown today, before
  anyone has said whether the project or its deployment is to be believed. Left for a later decision.
