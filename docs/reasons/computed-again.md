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
may be null and may be computed again.

So have three values that something other than a written filter keeps from being NULL: an `UNPIVOT`'s, where a listed column is such a value; an `INTERSECT`'s, where the left query
computes it and the right side is never null; and an inline function's parameter that the function tests, where the caller gives it such a value.

A value in a `VALUES` list of several rows, or in a `UNION ALL`, that reads no table has it with no CLR function, where it calls `NEWID()`, a T-SQL function or anything else that isn't known to give one value each time:
`SELECT x.v FROM (VALUES (dbo.pick(1)), (dbo.pick(2))) AS x(v) WHERE x.v IS NOT NULL`. SQL Server computes such a value where it is read, so the value tested and the value read may differ. A filter to `x.v IN (1, 2)` proves no set of values either. Columns,
parameters, constants, subqueries, the date and time functions and `RAND` in such a list keep their claims. An inline function's parameter there doesn't, where the
caller's argument holds a subquery or a call that may give another value each time it is written, which `RAND()` does. `GETDATE()` counts there too.

A whole number, a `float`, a `real` or money that may be null and has this reason has no set of values, and no range but its type's: the value may not be one the query gives. Nor has an `ISNULL` or an `INTERSECT` over one. A `decimal` and a string keep their set.

### A column declared `NOT NULL`

A column that `EXEC … WITH RESULT SETS` declares `NOT NULL` has it where the query's own column does, and where haruspex can't read the query: dynamic SQL, a procedure the
source doesn't hold, or a column whose type isn't known. SQL Server doesn't check a declared `NOT NULL` where the type is the query's own and it takes the query's column for never
null. It takes an `ISNULL` of a value it computes again for one, and NULL arrived ([decision 0268](../decisions/0268-a-declared-not-null-holds-only-where-the-server-checks-it.md)).
The detail names the call where the query isn't known.

## What to do about it

- **To keep NULL out:** write the `ISNULL` inside, before the test: `SELECT y.w FROM (SELECT x.v, ISNULL(x.v, 0) AS w FROM …) AS y WHERE y.v IS NOT NULL`.
  No NULL was seen from that form, though the server doesn't promise it. The value is still called nullable, since haruspex can't tell which forms are safe.
- **To have haruspex say it is never null:** store the value first, in a temporary table or a table variable, and filter or `ISNULL` what you read
  from there.

- **To state that a declared column is never null** where haruspex can't read the query, which is then your claim:
  - *A procedure that runs dynamic SQL:* leave out its `WITH RESULT SETS`, and declare its results with the extended property `haruspex.results`
    ([declaring results in the SQL](../configuration.md#declaring-results-in-the-sql)). A field declared without `null` is never null, for every caller. To keep the clause instead, give the
    field's path `"nullable": false` and a `why` in the config file.
  - *A query file that calls a procedure of the project:* declare that procedure's results so, and keep the file's own `WITH RESULT SETS`.
  - *A query file that runs dynamic SQL itself:* move the SQL into a procedure, since a query file's fields take no such entry.

## What it rests on

Observed against SQL Server in `A_filter_proves_nothing_of_a_column_a_marked_clr_function_computes` (`ComputedAgainObservationTests`),
and for `COALESCE` in `Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null` (`ComputedAgainObservationTests`).
For `ISNULL`, in `Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it` and `Isnull_inside_the_test_let_no_null_through` there.

For `UNPIVOT`, `INTERSECT` and a parameter, in `The_value_of_an_unpivot_can_be_null_over_a_marked_clr_function`, `An_intersects_value_can_be_null_where_a_marked_clr_function_computes_the_left_one`
and `A_test_proves_nothing_of_an_inline_functions_parameter_given_a_marked_clr_functions_value` there.

For a list that reads no table, in `A_filter_proves_nothing_of_a_column_of_a_list_that_reads_no_table_wherever_the_list_stands` and
`A_function_that_gives_one_value_throughout_a_statement_held_in_a_list_that_reads_no_table` (`ComputedForEachUseObservationTests`).

For a declared `NOT NULL`, in `A_not_null_column_of_the_same_type_lets_through_a_null_the_server_computed_again` (`DeclaredNotNullObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
