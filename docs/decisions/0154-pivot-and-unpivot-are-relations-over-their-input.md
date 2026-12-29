# PIVOT and UNPIVOT are relations over their input

**Date:** 29 Nov 2026.

**Decision.** A `PIVOT` and an `UNPIVOT` in `FROM` are each typed as a relation over its input, the table source or join
written before it, as a derived table is a relation over its query: binding gives each its own scope of the input's sources,
seen by the operator alone, and lists its columns from a star over them; the typer reads those columns as the star would, then
adds what the operator makes. Every rule is observed on SQL Server 2025 RTM-CU10 (`PivotObservationTests`), and the
Inference README's "PIVOT and UNPIVOT" gives each.

- **A pivot's cell is its aggregate, typed by the aggregate's own rule.** The operator stands for `GROUP BY` of the columns it
  does not name and, for each `IN` name, the aggregate over the group's rows whose `FOR` column holds it. So its cell is typed
  as that call would be in a grouped query, by the function table's row for the aggregate, read in a scope that is no query's
  (`ReadScope.Operating`), so that no enclosing `GROUP BY` or `HAVING` reaches it. Where a group has no matching row the
  aggregate is over no rows: NULL for `SUM`, `AVG`, `MIN`, `MAX` and the statistics, 0 for `COUNT` and `COUNT_BIG`, as observed.
  Only the aggregates observed in a pivot are typed; any other leaves the cells unknown.
- **The null is `empty-aggregate`.** It names an aggregate over rows that may be none, and what removes it is the same as
  elsewhere: a `COALESCE`, a filter that compares the column, or a declaration. Decision 0025's test keeps two reasons apart
  only when what removes them differs, so a pivot's cell takes the existing reason rather than a new one. Its short text, which
  said "an aggregate without GROUP BY", now says "an aggregate over rows that may be none, and null over none", which reads
  right for both.
- **An unpivot's value is never null, and holds only what every column holds.** The server drops a row whose value is NULL, so
  the column has no null rule, but for one the server may compute again after that
  ([decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)); its value is any of the `IN` columns', so it is their join, as where paths meet. The server
  requires one type across them, collation included, and refuses any difference (8167), so a difference haruspex can see is
  unknown. The name column is `nvarchar(128)`, never null, with the `IN` columns' names as the input declares them as a value
  set from the engine.
- **No key is kept** on either's result. A pivot's grouping columns are one in every row, but a relation's keys are recorded
  only where they are declared (a view's, a table variable's), so a pivot claims none, which claims less. With nothing left to
  group by it is at most one row: none over no rows, which an aggregate without `GROUP BY` never is.
- **A refusal is unknown, with the server's error.** Each form the server refuses and haruspex can tell (a name given twice,
  `CHECKSUM_AGG`, an `IN` name that is no integer against an integer `FOR` column, an unpivot's columns of different types or
  collations, a column it can't find) is `unsupported-source`, its detail giving the error number. One it can't tell (a
  conversion to another type, a collation through a derived table) is typed: the query returns no row, so nothing claimed of
  its rows is false.
- **No IR change.**

**Context.** Both were unknown as table sources, so a query reading one was unknown wherever it stood, though both are common
in reporting procedures, and `UNPIVOT` in code that compares wide rows. Only the unpivot idiom of a `VALUES` list under `APPLY`
was typed.

**Alternatives.**
- *Rewrite each into the query it stands for* (`GROUP BY` with `CASE` inside each aggregate; a `CROSS APPLY` of `VALUES`
  filtered on non-null) and type that. It would reuse more, but the rewritten SQL is not what the user wrote: every location,
  name and reason would point at text that isn't there, and the rewrite would have to match the server's in each detail the
  observations show (a pivot with nothing to group by returns no row over no rows, where an ungrouped aggregate returns one).
  Typing the operator itself, with one synthesised call placed at the aggregate as written, keeps both.
- *A new null reason for a pivot's empty cell.* What a person does about it is what they do about any aggregate over no rows,
  so by decision 0025's test it is the same reason.
- *Keep the pivot's key when its grouping columns include the input's key.* True, but it needs keys derived from grouping,
  which no other relation has yet; claiming none is sound and leaves it for when grouping keys are modelled for every query.
- *Check every conversion of a pivot's `IN` names and every collation.* The server already refuses a query that fails either,
  so it never returns a row whose type could be wrong; checking more would only turn a refused query unknown, at the cost of
  modelling conversions of identifiers to every type.

**Reason.** Each operator is a relation the server defines from its input and nothing else, so typing it as one keeps every rule
already observed for its input's columns and its aggregates, and adds only what was observed of the operator itself.

**See also:** [decision 0025](0025-null-reasons-in-neutral-terms.md); the Inference README's "PIVOT and UNPIVOT".
