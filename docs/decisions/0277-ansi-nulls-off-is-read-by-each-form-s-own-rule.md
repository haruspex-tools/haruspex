# ANSI_NULLS off is read by each form's own rule

**Date:** 29 Dec 2026.

**Decision.** In a module created with `ANSI_NULLS` off, and in a computed column of a table created so, a condition proves a value not null only where the form it is written in never matches NULL:

- `IN` and `NOT IN`, over a list or a subquery, prove nothing, of either side;
- a simple `CASE` is read as `IN`, and proves nothing of its input or its `WHEN` values;
- `=` and `<>` prove a column only where it is compared with another column, or an aggregate in `HAVING` compared with one, and prove a variable or parameter nothing;
- `<`, `<=`, `>`, `>=`, `BETWEEN`, `LIKE` and `IS NOT NULL` prove what they do with the setting on.

**Context.** A module keeps the `ANSI_NULLS` it was created with, and old databases have many created with it off. `IN` and a simple `CASE` were read as `=`, and `=`
as unaffected wherever a column was on the other side. Observed on SQL Server 2025 RTM-CU10 (`RefinementObservationTests`), with the setting off:

| Form | Two NULLs |
|---|---|
| `=` with a variable or `NULL` on either side, in brackets or not | match |
| `=` of two columns, one that holds a variable or is only `NULL` included, or of a column and an expression, a `CAST`, a subquery or an aggregate | don't match |
| `IN`, `NOT IN`, `= ANY`, `= ALL`, whatever they compare | match |
| a simple `CASE`, whatever it compares | match |
| `<`, `<=`, `>`, `>=`, `BETWEEN`, `LIKE` | don't match |

So `WHERE t.a IN (t.b)` keeps a row whose `a` and `b` are both NULL, where `WHERE t.a = t.b` drops it, and `SELECT @x … WHERE @x = t.b` returns a NULL `@x`.
`<>` of a variable that is NULL and a column that never is holds too. `OPTION (RECOMPILE)`, which puts a variable's value in the plan, changes none of this.

**Alternatives.**
- *Prove nothing by any comparison under the setting.* It is simpler, but loses joins of two columns by `=`, the commonest proof in such a module, which the server does keep free of NULL.
- *Keep what `IN` proves where the other side is never null.* `a IN (SELECT k.id …)` over a `NOT NULL` column matches no NULL. The three-valued reading of a condition knows only that one value is NULL and
  nothing of the others, and a literal, never null either, already proves nothing there. It would be a claim to add, not one to correct.
- *Make a module created with the setting off unknown.* Every other claim about it holds.

**Reason.** A filter's proof has to follow what the server does with the form as written. Forms equal by three-valued logic aren't equal once NULL matches NULL.

**What it costs.** Under the setting, a column tested by `IN` over a subquery's column that is never null is now nullable, though the claim was true.
So is a variable compared by `=` with such a column, as in `WHERE @x = t.id`. With the setting on, nothing changes.

**What is not known.** Only SQL Server 2025 was tried.

**In the code:** `Typer.Possible` and `Typer.Comparison` (`Typer.Refinement.cs`), `Typer.SimpleWhen` (`Typer.Case.cs`); `RefinementTests` and `RefinementObservationTests`.
