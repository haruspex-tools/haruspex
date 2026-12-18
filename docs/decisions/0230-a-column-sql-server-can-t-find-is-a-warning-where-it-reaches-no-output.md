# A column SQL Server can't find is a warning where it reaches no output, worded by when the server refuses it

**Date:** 18 Dec 2026

**Decision.** A column that SQL Server can't find, named where it reaches no output (a `WHERE`, an `ORDER BY`, an `UPDATE`, a
variable never read and the rest), is a warning, HAR2110, at the column. The message says when the server refuses it, as
observed: at CREATE, for a view or an inline function, and for any module whose statement names only tables that are there;
when the statement runs, for a column of a temporary table the module or its caller creates, naming the caller; and at CREATE
or when the statement runs, where the statement also names a table that may not be there when the module is created. A query
file is refused before any of it runs, or when the deferred statement runs. The warning is given only where the server surely
refuses the name, over sources whose columns are surely known; elsewhere nothing is said. A column that reaches the output is an
unknown ([decision 0223](0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)) and isn't warned of again;
a second such column in the same expression, which no unknown names, is warned of.

**Context.** Decision 0223 counts an unknown only where a claim in the output rests on it, so a column the server can't find
in a `WHERE` printed nothing: every claim held, but the SQL can't run as written, and most such procedures are never created.
The typer bound only the columns whose values it reads, so the clauses it never reads for a value were never bound at all.
When the server refuses the SQL depends on deferred name resolution: it binds a statement's names in order (its CTEs, then FROM
left to right, WHERE, the select list, an INSERT's rows before its target), and the first name it can't find decides. A table
that isn't there defers the statement to when it runs; a column refuses the module at CREATE. Each statement is bound alone,
and a deferred one that never runs fails nothing.

**Alternatives.**

- *An unknown.* No claim rests on the column, so the count would fail `check` over output whose every claim holds (decision 0223).
- *One wording, "refused".* It would say nothing a reader can act on about a deployment: a procedure refused at CREATE stops it,
  one refused when a statement runs fails later, and only for some callers.
- *Modelling the binding order*, to say "at CREATE" or "when it runs" for a statement that also names a table which may not be
  there. It needs the server's order for every form of statement, each observed, and the table may be there after all, when it
  is outside the project. Saying both is true without it; the order is left for later.
- *Binding the skipped clauses by typing them.* Typing changes values and facts; a pass that binds only names changes no claim.

**Reason.** The warning tells the reader what the server does with SQL haruspex can see is wrong, without changing what is
claimed of the output, and it says no more than is certain: where the server's choice depends on what is there when the module
is created, it says so.

**In the code:** `NotFoundColumns` in `Haruspex.SqlServer.Inference`, fed by `Typer.Column` and by its own coverage pass from
`Typer.Query`, `Typer.Enter` and `Walker.Walk`; `Unresolved.Refusal` and `MissingColumn.Owner` in `Haruspex.SqlServer.Semantics`.
Tested by `ColumnNotFoundTests`, and observed in `tests/Haruspex.DifferentialTests/BindingObservationTests.ColumnsNotFound.cs`.
