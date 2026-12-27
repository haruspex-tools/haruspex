# The unknown reason `json-shape-unknown`

An unknown reason, `IrUnknownReason.JsonShapeUnknown` in the IR's model. A value or a result is unknown because the JSON's shape is in the data, not the code.

## What it means

JSON whose shape is not visible here, such as JSON text read from a column. Or a JSON path or key written without `N`, with a
character the database's code page isn't known to hold: SQL Server converts it first, and may read or write another key.

## What to do

To change it, override its type under `"paths"` in the config file, with `"type"` and `"import"`; for all that a procedure returns, declare the results in the config file's `"results"`. For a path or key without `N`, write `N'…'`.

## What it rests on

For the first, there is no engine rule to observe: it says what haruspex does. `A_json_column_is_live_json_of_unknown_shape_with_the_column_s_nullability` (`JsonConstructorTests`) shows haruspex giving it.
What SQL Server makes of a path or key without `N` is observed in
`A_json_path_or_key_without_n_is_the_text_the_databases_code_page_makes_of_it` (`JsonTracingObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
