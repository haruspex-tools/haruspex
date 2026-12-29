# A declared `NOT NULL` holds only where the server checks it

**Date:** 29 Dec 2026.

**Decision.** A column that `EXEC … WITH RESULT SETS` declares `NOT NULL` is nullable where the query's own column may hold a NULL that SQL Server doesn't check:

- one with the reason `computed-again` ([decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md));
- one that a `UNION`, a `UNION ALL` or a `VALUES` list of several rows converts to its column's type, where that conversion may give NULL by the caller's options;
- one of a query haruspex doesn't read: dynamic SQL, a procedure the source doesn't hold or whose body can't be read, or a column whose type isn't known. So is a column that such a
  procedure's own declared results say may be null, however many procedures pass the rows on. One they say is never null stays so.

It takes the reason of the query's column, or `computed-again` with a detail that says the query isn't known. Everywhere else it is never null, as
[decision 0142](0142-a-call-s-declared-result-sets-are-its-type.md) says.

**Context.** Decision 0142 took a declared `NOT NULL` for proof, since a NULL in one fails the call (11553). The server does so only where it converts the value to
another type, or where it takes the query's own column for nullable. Where it takes that column for never null and the declared type is the same, it checks nothing, and
two kinds of column that it takes for never null can be NULL. Observed on SQL Server 2025 RTM-CU10 (`DeclaredNotNullObservationTests`):

| The query's column | Declared `NOT NULL`, of the same type |
|---|---|
| `ISNULL` of a value computed again, after a filter; `GREATEST` or a `UNION ALL` of such | NULL arrived |
| an `INTERSECT` of a value computed again, its right side a `NOT NULL` column or such an `ISNULL` | NULL arrived |
| a decimal that a `UNION`, a `UNION ALL` or a `VALUES` list rounds, under `NUMERIC_ROUNDABORT` on with `ANSI_WARNINGS` and `ARITHABORT` off | NULL arrived |
| a value computed again under a filter, `CASE` or `COALESCE` alone | 11553 |
| `COALESCE` of a subquery, which reads it twice | 11553 |
| an outer join's row, and a `CAST` or a `CASE` that rounds | 11553 |
| any of the first three, declared of another type, length, precision, scale or collation, `numeric` for `decimal` among them | 11553 |

`AS OBJECT` and `AS TYPE` act as a list of columns does, and so does a string run by `EXEC`. Rows stored in a table are safe: a `NOT NULL` column refuses the NULL (515, 681).

**Alternatives.**
- *Go by the reasons alone.* `computed-again` is enough by itself. `precision-loss` and `arithmetic-overflow` aren't: every `CAST` that may round or overflow has one, and the
  server checks those. So a set operation marks the reasons its own conversion gives (`Value.ListConverted`), and the mark goes with the column until its rows are stored.
- *Model which columns the server takes for never null.* It would keep the claim over a filter or a `CASE` of a value computed again, which the server does check. It needs a rule for every
  expression, each observed.
- *Keep the claim where the declared type differs from the query's.* The server then converts and checks. It needs the exact type and collation of both, and says nothing of a query that isn't
  read, whose type may be the declared one.
- *Keep the claim over a query that isn't read, and state the assumption.* A string gave NULL as a procedure did. Decision 0150 refused the same assumption for a table the source doesn't hold.

**Reason.** A claim of never null has to rest on a check the server makes, and here it makes none.

**What it costs.** Dynamic SQL typed by `WITH RESULT SETS` alone has no column that is never null. [The reason's page](../reasons/computed-again.md) says how a person states one. Over a query that is
read, a claim is lost only beside `computed-again` or such a set operation. No corpus has the clause.

**Also changed.** An `INTERSECT`'s column has `computed-again` whenever its left side may be null and may be computed again. It had it only where the right side is never null to haruspex, which takes
an `ISNULL` of such a value for nullable, where the server takes it for never null. The column was nullable already.

**What is not known.** Whether anything else makes the server take for never null a column that can be NULL. Several hundred forms found these two. Only SQL Server 2025 was tried.

**In the code:** `Walker.LettingThrough`, `Walker.DeclaredUnread`, `Walker.MayLetThrough` (`Walker.ResultSets.cs`), `Typer.LetThrough` (`Typer.ResultSets.cs`), `FieldShape.LetThrough`, `Value.ListConverted`, `Typer.SetNulls`;
`DeclaredNotNullTests` and `DeclaredNotNullObservationTests`.
