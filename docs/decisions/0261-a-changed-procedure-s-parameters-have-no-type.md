# A changed procedure's parameters have no type

**Date:** 26 Dec 2026

**Decision.** Where a script changes, renames or moves a procedure after its `CREATE`, each of its parameters is unknown, with the reason
`redefined`, as its results are. Its name, whether it has a default and whether it is `OUTPUT` are still claimed from the `CREATE`. A query file's parameter takes no type from
a changed procedure or function it is passed to.

**Context.** [Decision 0255](0255-what-a-script-renames-is-doubted-not-followed.md) took a changed procedure's results away and left its parameters.
After two procedures swapped names, or an `ALTER PROCEDURE` in another script, the generated function asked for the old type and bound it.

**What SQL Server does with a call made from the old parameters**, the same after a rename as after an `ALTER`:

| What no longer holds | What the call gives |
|---|---|
| `nvarchar(20)`, now `nvarchar(3)` | the first three characters, with no error |
| `nvarchar(20)`, now `varchar(20)` | `?` for a character the code page lacks, with no error |
| `decimal(9,2)`, now `decimal(5,0)` | 12.75 as 13, with no error |
| `datetime2(7)`, now `date` | the date without its time, with no error |
| `nvarchar(20)`, now `int` | error 8114 for text that is no number |
| A name | error 8145, or 8144 where the call sends more parameters than there are |
| A parameter or a default the call relies on | error 201 |
| `OUTPUT` | error 8162 |

So a wrong type can store a wrong value and say nothing. A wrong name, count, default or `OUTPUT` fails the call, and the error says which.

**What follows.**

- A table-valued parameter is no longer said to be of its table type, so its rows aren't described.
- The schemas accept any value for the parameter, as for a type haruspex doesn't know, and the function binds an input without a type.
- JSON [declared](0143-a-parameter-s-json-may-be-declared.md) for the parameter stays, as JSON declared for a result does: it's a person's claim, not the `CREATE`'s.
  JSON inferred from the body goes.
- A query file's parameter that nothing else decides is `undecided-parameter`, and the reason names the change. With the `mssql` output that stops
  the run ([HAR5202](../diagnostics/HAR5202.md)) until the file declares the type, as `-- @param @h nvarchar(20)`.
- A procedure with an `OUTPUT` parameter that has no default has no function, with a warning
  ([decision 0208](0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md)). One with a default is left out of it.

**With a baseline** ([decision 0073](0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md)), a script may change the procedure in only one of the two
databases. The combined parameter is unknown, as in a document of that database alone, with a warning ([HAR6048](../diagnostics/HAR6048.md)) that names the parameter, the
database and what to do. To refuse it (HAR6033) would take the function from a team that has written the change into the `CREATE`, as the reason advises, until that release is the
baseline. The change is made in the source, not in the database: nothing need ship in two releases. `check` still refuses it, since the procedure can't be shown to take what the running
application sends. Where only the baseline's script changes it, the error says that there is nothing to ship first.

A query file's parameter that only one of the two decides is refused (HAR6033), and the message gives the line to write. It differs from a procedure's in two ways:

- **It can't be sent without a type.** `sp_executesql` declares each parameter, so with the `mssql` output an unknown one stops the run and nothing is written
  ([HAR5202](../diagnostics/HAR5202.md)). Refused, only that query is left out.
- **The team can give it one**, by a line in the file that holds for both databases. Nothing in the project can give a changed procedure's parameter a type while the old release is the baseline.

So `generate` exits 1 until the file declares the type. That holds for a project without the `mssql` output too, which exited 0 before: which queries a module holds
doesn't depend on what else is written. Changed in both databases, the parameter is unknown in both and the run is as it is without a baseline.

**Alternatives.**

- *Say that the list of parameters isn't known, and write no function.* It would cover the names too, by a new part of the IR that every reader has
  to know, for mistakes the server reports itself.
- *Write no function and leave the types.* The schemas would still refuse what the procedure now takes, and they are used without the functions.
- *Read the parameters of the `ALTER`.* Nothing says in which order a folder's scripts run, so it would be a guess.
- *Leave a query file's parameter as it was.* It keeps a project running on a type that may be wrong in the same silent way: a function altered to
  take `nvarchar(3)` cuts what the file sends as `nvarchar(20)`.

**In the code:** `Typer.Parameters`, `ParameterUses` and, with a baseline, `IrCombination`. `ChangedParameterObservationTests` runs each call on SQL Server 2025.
