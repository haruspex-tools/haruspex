# A return code is never null only where a procedure surely runs

**Date:** 1 Jan 2027

**Decision.** What `EXEC @r = …` leaves in `@r` is claimed never null only where the call surely runs a procedure, and `@r`'s type holds every `int`. Everywhere else `@r` has its declared type and may be NULL.

**Context.** `EXEC` runs a scalar function too, and then `@r` is the function's value. Every callee was taken for a procedure, whose return code is never NULL, so haruspex claimed a number where SQL Server gave NULL.
Everything here was observed on SQL Server 2022 and 2025, with the same answers (`ExecObservationTests.ReturnCodes.cs`).

## Which calls surely run a procedure

- **A procedure of the project**, a CLR one included, that no other statement redefines. Another statement may have given its name to a function.
- **A system procedure that the catalogue lists**, and **`sp_executesql`**, where the name surely is the server's: no linked server is named, and the schema is left out or surely is `dbo` or `sys`. The server runs its own though the
  database has a function of the name. In a case-sensitive database a schema `[DBO]` is another one, and a function there is what runs.

Any other call may run a function: one of the project, a name the project lacks or that several schemas have, a synonym, a name in a variable, a number other than 1 of a numbered procedure (the server ignores the number of a function), another
database or server, and an `sp_` or `xp_` name that isn't listed. There `@r` is nullable for `function-result`, with a detail that names the call. What it holds as JSON is unknown, and so is a `vector(n)`. The last is careful rather than needed, and
follows what is done for an `OUTPUT` argument: a `vector(3)` function run once by hand on SQL Server 2025, outside the tests, for a `vector(2)` variable in a `TRY`, was an error (42204).

## A return code that doesn't fit

Outside a `TRY`, a return code too big for `@r`'s type is an error (8114). Inside one, which may be a caller's, there is no error, and `@r` keeps what it held:

```sql
DECLARE @r tinyint;
BEGIN TRY EXEC @r = dbo.returns_300; SELECT @r AS r; END TRY   -- NULL
BEGIN CATCH THROW; END CATCH
```

So where the type may not hold every `int`, `@r` may also be what it was before the call. A `tinyint` that surely held a number stays never null, and one declared without a value doesn't. Each type that is taken to hold every `int` was run with the least and the
greatest. An `OUTPUT` value that doesn't fit is an error in a `TRY` too, so it needs no such rule.

## A call that fails after it has assigned

The server assigns `@r` and the `OUTPUT` arguments, and then counts the result sets. So a call that sends fewer than its `WITH RESULT SETS` declares fails (11536) with them assigned, and a `CATCH` reads them: NULL from a function,
and whatever a procedure set its `OUTPUT` parameter to. The `CATCH` was read only with the values from before the call. It now starts from both.

## What is given up

`EXEC @r = sp_who`, a project's own `dbo.sp_mine`, which may be a system procedure's name, and a procedure run by a synonym, by a variable or in another database do give a code that is never NULL, and haruspex now says it may be. `ISNULL(@r, 0)` or a declared `"nullable": false` takes that away.

**Alternatives.**
- *Keep the claim where the name begins with `sp_`.* A database may have a function called `sp_…`, and it runs.
- *Follow a scalar function of the project*, as a call that returns no result set, and give `@r` the value its body returns. It is left out: it would type more, and the claim has to be true first. The results of such a call stay unknown.
- *Claim the code outside a `TRY`, whatever the type.* The `TRY` may be in a caller that the source doesn't show.

**In the code:** `CallTarget.IsSurelyProcedure`, `Walker.ReturnCode`, `Walker.Assigned`, `SqlTypes.HoldsEveryInt` and `Walker.CallDeclared`; the Inference README, "Calls".
