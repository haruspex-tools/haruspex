# A parameter a guard refuses NULL is required

**Date:** 30 Nov 2026

**Decision.** An input parameter is *refused* NULL when every path a NULL argument takes through the body ends in an error the
caller is handed, before any statement that may change something outside the procedure's own variables and temporary objects.
The IR records it (0.43): the parameter is `nullable: false`, with `refusedBy`, each statement that ends such a path, where it is
and its error in words taken from the SQL, never a value of a run (`THROW 50001` for a literal number, `THROW` for any other,
`RAISERROR severity 16`). Those words and locations are for people, as a reason's are: `IrComparison` compares only `nullable`.
Its generated schema then drops `.nullable()`, so a client
refuses the NULL before sending it, which changes nothing the procedure would have done. A parameter the body tests for NULL
whose test doesn't count is `nullable: true` with one reason, `null-accepted`, saying why; one it never tests for NULL says
nothing new, so a document without either fact is written in the version it was before. `OUTPUT` and table-valued parameters
are never refused. Procedures only: a query file's parameters are not walked for it yet. A query file is one batch the
application sends with `sp_executesql`, whose parameters' types are inferred from their uses rather than declared, and the walk
would need that inference's scope; nothing in this decision rules it out, and until then its parameters claim nothing new.

The walk (`Walker.Refusals.cs`) follows one parameter at a time, assumed NULL at the call:

- An `IF` takes its first arm only when its condition can be TRUE with the parameter NULL, and its other arm only when the
  condition can be FALSE or UNKNOWN: the proof the guards already use (`Typer.Proves`). So `@x IS NULL`, `@x IS NULL OR @y IS
  NULL` (each parameter), `NOT (@x IS NOT NULL)` and `ISNULL(@x, '') = ''` or `COALESCE(@x, 0) = 0` take the first arm; `@x = ''`,
  `@x < 0` and `@x IS NULL AND @y IS NULL` may not.
- A condition that may raise an error takes the `ELSE` arm, whatever its truth would have been: the caller is handed the error and
  the procedure goes on through the `ELSE` arm, if there is one, and after the `IF`, so that path is one that failed and goes on, as
  after `RAISERROR`, and its `refusedBy` names the condition's error beside the `THROW`. Decided 30 Nov 2026 as taking neither arm,
  which the `IF`s observed then, with no `ELSE`, couldn't tell apart; corrected on 1 Dec 2026 in
  [decision 0161](0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md). Which conditions can't raise is [decision 0161](0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)'s:
  comparisons that convert nothing or only widen, of variables and literals, among others. Decided 30 Nov 2026 as only `IS NULL`
  and `IS NOT NULL` tests of variables, and narrowed on 1 Dec 2026.
- A path ends in an error at `THROW`, whatever its arguments, and at `RAISERROR` of a literal severity from 11 to 18 when nothing with an effect follows it
  before a `RETURN` or the end. Inside `TRY`, an error goes to `CATCH`, which must end in an error on every path.
- The parameter is accepted at the first of: a `RETURN` or the end reached with no error; an assignment to it before a test; a
  statement with an effect; `RAISERROR` whose severity is not a literal, or is 19 or more; a loop or a `GOTO`, which the walk
  doesn't follow.
- A statement has no effect when it is a declaration, an assignment to a variable, a `SELECT` (its result set reaches no client
  of a call that fails), `PRINT`, a `SET` option that lasts only until the procedure returns, or a write to a table variable or to
  a temporary table the body created on that path, with no `NEXT VALUE FOR` and no `OUTPUT … INTO` another table. Anything else
  has one: a write to a permanent table or to the caller's temporary table, `EXEC`, a transaction statement, and any statement
  not listed.

A parameter with a default keeps `hasDefault`: the server accepts a call that leaves it out. Where the default is the literal
NULL, the call then fails as one that sent NULL, so the parameter is required too
([decision 0161](0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md), 1 Dec 2026); a default of any other value
keeps `.optional()`, and only `.nullable()` goes. The JSON Schema document describes results, not
parameters, so it doesn't change. `check` reports a parameter that becomes refused, or stops being refused, as a change of its
claim (`parameter-nullability-changed`).

**Context.** Observed on SQL Server 2025 RTM-CU10 (`StatementFlowObservationTests.Refusals.cs`):

- `THROW` fails the call at either `XACT_ABORT` setting, and nothing after it runs. A caller's own `TRY` catches the error, but
  the procedure's call failed all the same.
- A write before the `THROW` stays at either `XACT_ABORT` setting, whether the body or the caller sets it; only a transaction the
  caller began, which `XACT_ABORT ON` dooms, takes it back. A `CATCH` that writes before it throws again leaves its write.
- A condition that raises an error takes the `ELSE` arm, and the procedure goes on: `COALESCE(@x, '300') = '300'` of a `tinyint`
  (244), `COALESCE(@x, '99999999999') = '99999999999'` of an `int` (248) and a division by zero (8134) each skip the `THROW` in the
  first arm, and the `INSERT` in the `ELSE` arm and the one after the `IF` are made. A `THROW` whose number is below 50000 fails itself (35100) and one with a NULL
  message throws it empty; neither lets anything after it run.
- `RAISERROR` of severity 16 hands the caller the error, but the procedure goes on: a write after it is made and a result after it
  is sent.
- A guard inside `TRY` whose `CATCH` throws again fails the call; one whose `CATCH` ends without an error lets the NULL past.
- `@x int = NULL`, left out, takes its default, and the guard fails the call.
- `ISNULL(@x, '') = ''` and `COALESCE(@x, '') = ''` are TRUE for a NULL `@x`; `@x = ''` and `LEN(@x) < 1` are UNKNOWN. ISNULL's
  replacement is converted to the parameter's type, so `ISNULL(@bit, 5) = 5` and `ISNULL(@x, 'abc') = 'abc'` of a `varchar(1)`
  are FALSE: for ISNULL only an empty string or 0 counts, which every type converts back to itself or refuses.

And in `MssqlDriverObservationTests.Refusals.cs`, through the mssql driver the generated module uses: a request whose procedure
raises an error of severity 16 is rejected, with no result set handed over: whether rows or a `PRINT` came before a `THROW`, rows
came after a `RAISERROR`, or rows came before a `RAISERROR` followed by `RETURN`.

**Alternatives.**
- *Count `IF @x IS NULL RETURN` too.* The NULL call then succeeds, with no result after the guard; refusing it at the client turns
  a call that succeeds into an error.
- *Count a guard after a write, as the call fails anyway.* With `XACT_ABORT` off the write stays, so a client that refuses the NULL
  changes what the database holds afterwards, at either `XACT_ABORT` setting. Only a transaction the caller began is rolled back, and
  the body can't know there is one.
- *Count `RAISERROR` of severity 11 or more wherever it is, as the result walk does.* The result walk describes calls that
  succeed, and a call that raised an error doesn't, so dropping the path there claims less. Here the path's later statements
  matter: the procedure goes on past it and may write.
- *Count a result set before the error as an effect.* A client calling through SqlClient can read rows sent before the error, but
  the call still fails, and through the mssql driver no rows are handed over at all. The IR describes calls that succeed.
- *Record a reason on every parameter.* Every document would change version, and the reason for most, "nothing tests it", says
  nothing a reader needs.
- *Follow loops and `GOTO`.* Possible with the result walk's fixed point, but a guard inside a loop is rare, and leaving them
  out only refuses less.
- *Drop `.optional()` from a refused parameter with a NULL default.* Done in
  [decision 0161](0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md) (1 Dec 2026), once the IR recorded that the
  default is NULL: the call that leaves it out fails at the server, so refusing it is the server's rule.

**Reason.** Never claim more than the engine guarantees: a parameter is required only where the server fails every call that
sends NULL and does nothing first that a refusal at the client would skip. The forms that look like a guard but aren't are the
ones a reader is most likely to misjudge, so each says why.
