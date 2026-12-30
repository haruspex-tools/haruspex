# The null rule `subtotal-row`

A null rule, `IrNullRule.SubtotalRow` in the IR's model. A value may be null, or a result missing, because `ROLLUP`, `CUBE` or `GROUPING SETS` add subtotal rows, which hold null in it.

## What it means

It is a grouped column or expression, and the query adds subtotal rows, which total over it and hold NULL in it (super-aggregate rows: `ROLLUP`, `CUBE`, `GROUPING SETS`), unless a test shows that the row doesn't.

A grouped expression is null as a whole there, though what it is made of never is: `ISNULL(label, 'none')` under `GROUP BY ROLLUP (ISNULL(label, 'none'))` gives NULL in the subtotal row. To give that row a value of its own, put an
`ISNULL` around the whole expression, or test `GROUPING`: `CASE WHEN GROUPING(x) = 1 THEN 'all' ELSE x END` doesn't have this reason
([decision 0283](../decisions/0283-grouping-proves-that-a-row-does-not-total-over-an-item.md)).

## What it rests on

Observed against SQL Server in `Rollup_cube_and_grouping_sets_add_rows_whose_grouped_columns_are_null` (`RefinementObservationTests`) and `A_grouped_expression_is_null_as_a_whole_in_a_row_that_totals_over_it`
(`GroupedExpressionObservationTests`). See [decision 0269](../decisions/0269-a-grouped-expression-is-null-in-a-subtotal-row.md).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
