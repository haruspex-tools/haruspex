# Fixture: tallies

An invented shop's sales, whose procedures return columns without a name: an aggregate, an expression, a column of a `UNION`
whose first query leaves it unnamed. The IR types each in its place, and the mssql driver hands every one over under the key
`""`: one as its value, several as an array in order, and, when the first may be NULL, as a value in one row and an array in
another, which is unknown ([decision 0159](../../../docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).

The seed (`tests/fixtures/tallies/seed.sql`) reaches the cases: a sale with a note and one without, so that an unnamed column
is NULL in one row and a value in another, and a customer with two sales.

| Procedure | Covers |
|---|---|
| `tallies.customer_totals` | three unnamed columns after a named one, the first never NULL: an array of all three under `""`, in order |
| `tallies.sale_count` | one unnamed column alone: the value of `""` |
| `tallies.sale_notes` | one unnamed column that may be NULL, beside named ones: `""` holds the value or null |
| `tallies.sale_marks` | two unnamed columns, the first possibly NULL: `""` is unknown, since the driver drops a NULL before the first value |
| `tallies.sale_codes` | a `UNION` whose first query leaves a column unnamed, which the second query's alias doesn't name |
| `tallies.customer_counts` | `INSERT … EXEC` of `tallies.customer_totals`, which takes its unnamed columns by place |
