# The unknown reason `unnamed-column`

An unknown reason, `IrUnknownReason.UnnamedColumn` in the IR's model. A value or a result is unknown because a column has no name where one is needed, as in `FOR JSON` or `SELECT … INTO`, is named after a column the project's model doesn't record, or is one of several without a name, read by name, whose first may be null.

## What it means

A column without a name, where haruspex can't type what it gives:

- **in a `FOR JSON` query**, which SQL Server refuses (13605), or in a temporary table `SELECT … INTO` makes (1038), so the
  result or the table is unknown. Two columns of one name in such a table give this reason too, where a star brings one of them or the two differ in case, though each has a name: SQL
  Server refuses the statement for either (2705 for two of one name), so the table is never made, and
  [`duplicate-column`](duplicate-column.md) is for keys a result or a JSON object would carry twice, which this table never
  carries. Where the select list writes the name twice, the procedure's path ends at the statement instead, and nothing is unknown;
- **named after a column the project's model doesn't record**: `$ROWGUID`, `$IDENTITY` of anything but a table, and a graph
  table's `$node_id`, `$edge_id`, `$from_id` and `$to_id` without an alias (named with a suffix the server chooses when it creates
  the table) have a name, but not one haruspex knows;
- **under the key `""`, when several columns without a name may begin with a NULL.** A rowset's column without a name is
  typed in its place in the IR. The mssql driver hands every one over under the key `""`, and drops a NULL before the first
  value, so what arrives there changes from row to row. The generated schema says so with `z.unknown()`.

A rowset's column without a name is otherwise typed, with the warning [HAR2106](../diagnostics/HAR2106.md): one is the value
of `""`, and several whose first is never NULL are an array of them in order
([decision 0159](../decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).

## What to do

To change it, give the column a name.

## What it rests on

SQL Server's refusals and the driver's rule are observed in `UnnamedColumnObservationTests`,
`MssqlDriverObservationTests.UnnamedColumns.cs` and, for two columns of one name in `SELECT … INTO`,
`SelectStarObservationTests`. `An_unnamed_column_makes_a_for_json_result_unknown` (`ConstructTests`) and
`Several_whose_first_may_be_null_are_unknown_since_the_driver_drops_a_leading_null` (`IrUnnamedColumnTests`) show haruspex
giving it.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
