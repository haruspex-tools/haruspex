# A grouped expression is null in a subtotal row

**Date:** 29 Dec 2026

**Decision.** In a query with `ROLLUP`, `CUBE` or `GROUPING SETS`, an expression read outside the aggregates may be null (`subtotal-row`) where it has a column of the query's own that is
neither grouped alone nor inside a smaller expression that surely is a grouped one. No search is made for the grouped expression it matches.

**Context.** `SELECT ISNULL(label, 'none') FROM dbo.jar GROUP BY ROLLUP (ISNULL(label, 'none'))` gives NULL in the subtotal row, since the server puts NULL there for the whole expression.
The reason was put on the column inside, and `ISNULL` took it away. So the claim was never null, and it was wrong.

Observed on SQL Server 2025 (`GroupedExpressionObservationTests`):

- **What matches goes by meaning.** The server takes `COALESCE(a, b)` for its `CASE`, `IIF` for its `CASE`, `CAST` for `CONVERT` and `BETWEEN` for its two comparisons. But it refuses `ISNULL` for `COALESCE`, and
  `1 = a` for `a = 1` (8120). A comparison of what is written would miss some, and nobody could say that a list of such pairs is complete.
- **A column that is grouped alone comes first.** Under `ROLLUP (label, ISNULL(label, 'none'))` the expression is worked out from `label`, and is never null.
- **So does a smaller grouped expression.** Where `ISNULL(label, 'none')` is grouped too, `CONCAT(ISNULL(label, 'none'), '!')` is worked out from that, and gives `!`.

Outside its aggregates the server takes a column only where it is grouped alone or is inside a grouped expression, and refuses any other. So an expression with a column that is neither may be
the grouped one, however it is written, and an expression without such a column isn't.

**What surely is a grouped one** has the same tokens, with each column compared by what it is bound to. What is above it doesn't get the reason, so `ISNULL(x, 'all')` stays never null. An
expression written another way isn't recognised, so what is above that may be null too, which claims less.

**One listed beside the subtotals**, as in `GROUP BY ISNULL(label, 'none'), ROLLUP (shelf)`, is in every row's set, and keeps its claim. But the server works it out from a smaller one that is totalled over:
with `GROUP BY UPPER(x), ROLLUP (x)`, `UPPER(x)` is null in the subtotal row. So it keeps the claim only where no other item reads a column of its own, a computed column being taken for the
columns it is made from. A column of an `APPLY`'s query, or of a `VALUES` list of one row, is taken for any column, since the server reads it as the expression that gives it.

**A column may be the grouped expression under its own name**, as a computed column or an applied query's is: `SELECT sort … GROUP BY ISNULL(label, 'none')` is taken where `sort` is computed as that. The
server doesn't do it the other way round, nor for a column of a view, a function or a derived table that isn't applied. Nothing is said of such a column where an item is an expression, or where the
column only passes another on, so some refusals go unsaid (8120, 8121, 8127, 145). It may be null in a subtotal row, as any column that isn't grouped alone may.

**What it costs.** Less is claimed than the server gives in these:

- `CASE WHEN GROUPING(x) = 1 THEN 'all' ELSE x END` and `HAVING GROUPING(x) = 0`, until [decision 0283](0283-grouping-proves-that-a-row-does-not-total-over-an-item.md), which takes the reason away there;
- `HAVING x IS NOT NULL` and `CASE WHEN x IS NOT NULL THEN x ELSE 'all' END`, where `x` is an expression;
- an expression in every set of a `GROUPING SETS`, or listed both beside the subtotals and in them;
- `ISNULL((SELECT x), 'all')`, since nothing in a query inside counts as surely a grouped one;
- the refusal (8120, 8121, 8127, 145) of a column of a derived table without a `FROM`, beside a grouped expression: in `SELECT other + 1, COUNT(*) FROM (SELECT 1 AS id, 2 AS other) AS q GROUP BY id + 1` the server
  refuses `other`. Such a table may be applied, and nothing looks at what gives its column.
