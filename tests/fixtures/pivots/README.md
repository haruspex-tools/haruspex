# Fixture: pivots

An invented bicycle workshop's sales and builds, for `PIVOT` and `UNPIVOT`. No part of it comes from a real system. The seed
(`tests/fixtures/pivots/seed.sql`) has a region with no sale in a year a `PIVOT` lists, a sale of no known region and one of
no known year, and builds with parts not yet counted, so that every claim about a pivoted cell, a grouping column and a
value an `UNPIVOT` gives meets data that could break it.

| Procedure | Covers |
|---|---|
| `tally.sales_by_year` | `PIVOT` over a derived table: `SUM` null where a region has no sale that year, `COUNT` and `COUNT_BIG` 0 there; a NULL region its own group |
| `tally.sale_measures` | each other aggregate `PIVOT` is typed with: `AVG` of an `int` and a decimal, `MIN` of a date, `MAX` of `money`, `STDEV` and `VARP` of a `float` |
| `tally.year_totals` | `PIVOT` with nothing left to group by, at most one row, columns named as written (`[02025]`); over a view and over a CTE |
| `tally.sales_json` | `PIVOT` under `FOR JSON PATH`, an empty cell's key left out |
| `tally.strong_regions` | a `WHERE` on a pivoted column proving it non-null |
| `tally.part_counts` | `UNPIVOT` from a table: the value never null, the name one of the columns' names as the table declares them |
| `tally.part_counts_json` | `UNPIVOT` under `FOR JSON PATH` |
| `tally.finishes` | `UNPIVOT` of two strings through a derived table naming them in its own case, a `PIVOT` back, and an `UNPIVOT` after an `UNPIVOT` |
