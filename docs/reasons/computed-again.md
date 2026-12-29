# The null rule `computed-again`

A null rule, `IrNullRule.ComputedAgain` in the IR's model. A value may be null because the server may compute it again after a filter tested it.

## What it means

It is computed by a call the server may run again where the value is read (0.39): a CLR scalar function's, or a T-SQL scalar
function's that reaches one through the functions, views and tables it reads. A .NET method marked
`[SqlFunction(IsDeterministic = true)]` is believed, whether it is deterministic or not, so the server copies its call into the
filter and the select list and runs it for each: `WHERE v IS NOT NULL`, a `CASE` branch that tested `v`, or `COALESCE(v, …)`
proves nothing of the `v` that is read. The mark is in the assembly, which haruspex doesn't read, so every CLR scalar function's
call counts. The reason's detail names the call; the value keeps the reasons it had beside this one. Rows stored in a
temporary table or a table variable keep what they hold, so they don't have it
([decision 0150](../decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)).

`ISNULL(v, 0)` has it too. Where something tests `v`, the server may leave the `ISNULL` out and then compute `v` again. The test may be a
filter, an `APPLY`, a join or a test of another column with the same call, so haruspex says it of every `ISNULL` whose first argument
may be null and may be computed again, but for the gaps known so far, below.

So have three values that something other than a written filter keeps from being NULL: an `UNPIVOT`'s, where a listed column is such a value; an `INTERSECT`'s, where the left query
computes it and the right side is never null; and an inline function's parameter that the function tests, where the caller gives it such a value.

## Where haruspex misses it

In some places haruspex still claims never null where SQL Server may return NULL. These are the ones known so far, and there may be others.
[Decision 0150](../decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md) gives each in full, under "Gaps known so far":

- an inline function's parameter whose argument may differ each time, such as `NEWID()`, though no CLR function is in it;
- a column that holds such a call in a `VALUES` list of several rows, or in a `UNION ALL`.

To avoid each, store the value, as below, before the `VALUES` list, the `UNION ALL` or the function's call. Stored after it, the NULL is in the table.

## What to do about it

- **To keep NULL out:** write the `ISNULL` inside, before the test: `SELECT y.w FROM (SELECT x.v, ISNULL(x.v, 0) AS w FROM …) AS y WHERE y.v IS NOT NULL`.
  No NULL was seen from that form, though the server doesn't promise it. The value is still called nullable, since haruspex can't tell which forms are safe.
- **To have haruspex say it is never null:** store the value first, in a temporary table or a table variable, and filter or `ISNULL` what you read
  from there.

## What it rests on

Observed against SQL Server in `A_filter_proves_nothing_of_a_column_a_marked_clr_function_computes` (`ComputedAgainObservationTests`),
and for `COALESCE` in `Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null` (`ComputedAgainObservationTests`).
For `ISNULL`, in `Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it` and `Isnull_inside_the_test_let_no_null_through` there.

For `UNPIVOT`, `INTERSECT` and a parameter, in `The_value_of_an_unpivot_can_be_null_over_a_marked_clr_function`, `An_intersects_value_can_be_null_where_a_marked_clr_function_computes_the_left_one`
and `A_test_proves_nothing_of_an_inline_functions_parameter_given_a_marked_clr_functions_value` there.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
