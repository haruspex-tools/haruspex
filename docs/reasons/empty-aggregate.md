# The null rule `empty-aggregate`

A null rule, `IrNullRule.EmptyAggregate` in the IR's model. A value may be null, or a result missing, because it is an aggregate over rows that may be none, and null over none.

## What it means

It is an aggregate over rows that may be none, and null over none: `MIN`, `MAX`, `SUM`, `AVG`, `PRODUCT`, the statistical aggregates, the approximate percentiles, `json_arrayagg` or `json_objectagg` without `GROUP BY`, or a `PIVOT`'s column, which aggregates its group's rows that match its name, where none do. A pivoted `COUNT` is 0 there instead.

## What to do

To change it, if the data rules it out, declare it in the config file with `"nullable": false` and why.

## What it rests on

Observed against SQL Server in `An_aggregate_over_no_rows_is_null_not_empty` (`JsonConstructorObservationTests`), and for a pivot in `A_pivot_column_with_no_matching_row_is_null_but_a_count_is_zero` (`PivotObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
