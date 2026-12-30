# GROUPING proves that a row doesn't total over an item

**Date:** 29 Dec 2026

**Decision.** In a query with `ROLLUP`, `CUBE` or `GROUPING SETS`, a condition that can't be passed where `GROUPING(x)` is 1 takes `subtotal-row` away from `x`, a grouped column or expression, and takes no other
reason away. `HAVING` proves it of the whole result, and a `CASE` of the branch. Where `x` is an expression and another item reads a column of its own, that item must be proved too.

**Context.** `CASE WHEN GROUPING(x) = 1 THEN 'all' ELSE x END` is how a query is written to name its subtotals, and it was claimed to give null
([decision 0269](0269-a-grouped-expression-is-null-in-a-subtotal-row.md)). So was `HAVING GROUPING(x) = 0`.

Observed on SQL Server 2025, at levels 100 and 170 (`GroupingProofObservationTests`):

- **With `GROUPING(x)` 0, `x` is the group's own value.** That may be null for its own reasons, such as a nullable column. It holds under every way of grouping, and with `x` listed twice or in several sets.
- **But an expression may be worked out from another item.** With `GROUP BY UPPER(kind), ROLLUP (kind)`, `GROUPING(UPPER(kind))` is 0 in every row, and `UPPER(kind)` is null in the subtotal row. Each such form
  shares a column with another item. A column alone is never worked out from another item, whatever the others read, and nor is a computed column or an applied query's.
- **`GROUPING(x)` 1 doesn't say that `x` is null.** `CONCAT(kind, '!')` beside `kind` gives `!` there. So nothing is claimed of it.
- **`GROUPING_ID(a, b)` has a bit for each argument**, the last one's lowest. So `= 0` proves both, and `= 1` proves `a`.
- **A `CASE` that didn't take a branch may have found its test unknown.** With `WHEN GROUPING(x) = 1 AND MAX(size) > 0`, the `ELSE` is read in a subtotal row where the maximum is null.
- **`LAG`, `LEAD`, `FIRST_VALUE` and `LAST_VALUE` read another row**, of which a branch's test says nothing. `HAVING` holds of every row they read.

**How it is decided.** By the three-valued logic that filters are read with. The row is assumed to total over `x`, so `GROUPING(x)` is 1. If the condition can't then be what it was, the row doesn't total over `x`. A
branch that failed was false or unknown. An expression is `x` where it is written as `x` is, by decision 0269's rule.

**What is left out**, which only claims less:

- `<`, `>`, `<=`, `>=` and `BETWEEN`, and a comparison with anything but a whole number written out;
- `GROUPING(x)` that a derived table shows as a column, tested outside it, and `GROUPING` in a query inside, of the items of the one around it;
- an approximate percentile's argument, which may be of another group;
- an expression that shares a column with an item listed plainly, which no row totals over.
