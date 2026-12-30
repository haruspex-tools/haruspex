# GROUPING proves that a row doesn't total over an item

**Date:** 29 Dec 2026

**Decision.** In a query with `ROLLUP`, `CUBE` or `GROUPING SETS`, a condition that can't be passed where `GROUPING(x)` is 1 takes `subtotal-row` away from `x`, a grouped column or expression, and takes no other
reason away. `HAVING` proves it of the whole result, and a `CASE` of the branch. Where `x` is an expression and another item reads a column of its own, that item must be proved too. A condition that can't be passed where `x` is null, such as `x IS NOT NULL`, proves that `x` isn't null for any reason, unless the server may work `x` out again. It proves that of an aggregate of `x`
only where no other item reads a column of its own, or each that does is proved, by `GROUPING` or as a column that isn't null.

**Context.** `CASE WHEN GROUPING(x) = 1 THEN 'all' ELSE x END` is how a query is written to name its subtotals, and it was claimed to give null
([decision 0269](0269-a-grouped-expression-is-null-in-a-subtotal-row.md)). So was `HAVING GROUPING(x) = 0`.

Observed on SQL Server 2025, at levels 100 and 170 (`GroupingProofObservationTests`):

- **With `GROUPING(x)` 0, `x` is the group's own value.** That may be null for its own reasons, such as a nullable column. It holds under every way of grouping, and with `x` listed twice or in several sets.
- **But an expression may be worked out from another item.** With `GROUP BY UPPER(kind), ROLLUP (kind)`, `GROUPING(UPPER(kind))` is 0 in every row, and `UPPER(kind)` is null in the subtotal row. Each such form
  shares a column with another item. A column alone is never worked out from another item, whatever the others read, and nor is a computed column or an applied query's.
- **`GROUPING(x)` 1 doesn't say that `x` is null.** `CONCAT(kind, '!')` beside `kind` gives `!` there. So nothing is claimed of it.
- **`GROUPING_ID(a, b)` has a bit for each argument**, the last one's lowest. So `= 0` proves both, and `= 1` proves `a`.
- **A `CASE` that didn't take a branch may have found its test unknown.** With `WHEN GROUPING(x) = 1 AND MAX(size) > 0`, the `ELSE` is read in a subtotal row where the maximum is null.
- **`x IS NOT NULL` needs no other item proved for `x` itself**, since the value tested is the value read. **An aggregate of `x` does need it.** In a subtotal row `x` may be worked out from another item, with null
  for that, and be a value that the group's rows don't hold. `CASE WHEN kind <> 'w' THEN NULL ELSE 'k' END` beside `kind` is `k` there, and its `MAX` is null. For the same reason `ISNULL(kind, 'z')` can be `z`
  there though `kind` is never null, and `UPPER(kind) IS NOT NULL` doesn't prove that the row doesn't total over `UPPER(kind)`.
- **But a value the server works out again may be null after its test.** An item with `NEWID()` written in it, or that calls a CLR function marked deterministic, was null after `HAVING x IS NOT NULL`, and in a
  `CASE` and an `IIF` that tested it. An item that reads a column computed with `NEWID()` never was,
  but for one of a `VALUES` list of several rows under a plain `GROUP BY`. An item that reads a column such a CLR function computes was null after its test under a
  plain `GROUP BY`, so it proves nothing here either, as by
  [decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md).
- **`LAG`, `LEAD`, `FIRST_VALUE` and `LAST_VALUE` read another row**, of which a branch's test says nothing. `HAVING` holds of every row they read.

**How it is decided.** By the three-valued logic that filters are read with, for `x` null as for `GROUPING(x)`. The row is assumed to total over `x`, so `GROUPING(x)` is 1. If the condition can't then be what it was, the row doesn't total over `x`. A
branch that failed was false or unknown. An expression is `x` where it is written as `x` is, by decision 0269's rule. In a module created with
`ANSI_NULLS` off, a condition is read by the rules of [decision 0277](0277-ansi-nulls-off-is-read-by-each-form-s-own-rule.md), which subtotal rows were observed to follow: `x = @v` and `x IN (y)` match null with null, and so prove nothing.

**What is left out**, which only claims less:

- `<`, `>`, `<=`, `>=` and `BETWEEN`, and a comparison with anything but a whole number written out;
- `GROUPING(x)` that a derived table shows as a column, tested outside it, and `GROUPING` in a query inside, of the items of the one around it;
- two items that share a column, one proved by `HAVING` and the other by a branch, since each condition is read alone;
- an approximate percentile's argument, which may be of another group;
- an expression that shares a column with an item listed plainly, which no row totals over.
