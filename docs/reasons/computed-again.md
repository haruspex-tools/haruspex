# The null rule `computed-again`

A null rule, `IrNullRule.ComputedAgain` in the IR's model. A value may be null because the server may compute it again after a filter tested it.

## What it means

It is computed by a call the server may run again where the value is read (0.39): a CLR scalar function's, or a T-SQL scalar
function's that reaches one through the functions, views and tables it reads. A .NET method marked
`[SqlFunction(IsDeterministic = true)]` is believed, whether it is deterministic or not, so the server copies its call into the
filter and the select list and runs it for each: `WHERE v IS NOT NULL`, a `CASE` branch that tested `v`, or `COALESCE(v, …)`
proves nothing of the `v` that is read. The mark is in the assembly, which haruspex doesn't read, so every CLR scalar function's
call counts. The reason's detail names the call; the value keeps the reasons it had beside this one. `ISNULL` reads its argument
once, and rows stored in a temporary table or a table variable keep what they hold, so neither has it
([decision 0150](../decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)).

## What it rests on

Observed against SQL Server in `A_filter_proves_nothing_of_a_column_a_marked_clr_function_computes` (`ComputedAgainObservationTests`),
and for `COALESCE` in `Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null` (`ComputedAgainObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
