# The unknown reason `unsupported-query`

An unknown reason, `IrUnknownReason.UnsupportedQuery` in the IR's model. A value or a result is unknown because a query form is not modelled yet.

## What it means

A query form that is not modelled yet, such as `GROUP BY ALL` or `WITH XMLNAMESPACES`. A query SQL Server refuses is [`refused`](refused.md) instead.

## What to do

To change it, write it with what haruspex models, where that is as clear. Or, for one value, override its type under `"paths"` in the config file, with `"type"` and `"import"`; for all that a procedure returns, declare the results in the config file's `"results"`.

## What it rests on

There is no engine rule to observe here: it says what haruspex does. `A_query_form_not_modelled_makes_the_result_unknown` (`ConstructTests`) shows haruspex giving it.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
