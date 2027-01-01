# The null rule `function-result`

A null rule, `IrNullRule.FunctionResult` in the IR's model. A value may be null, or a result missing, because it is a function's result, typed from its declared return type, which may be null.

## What it means

It is a scalar function's result, typed from the declared return type only, so it may be NULL.

`EXEC @r = …` runs a scalar function as well as a procedure, and then `@r` is the function's value. So `@r` has this reason too where the call isn't known to run a procedure: by a synonym or a variable, in another database, or of a
system procedure haruspex doesn't list, such as `sp_who`. A procedure of the project whose name starts `sp_`, called without a schema or in `dbo`, or starts `xp_`, called without one, may be a system procedure too. The reason then names the call.

## What to do

To change it, if the data rules it out, declare it in the config file with `"nullable": false` and why. For a return code, `ISNULL(@r, 0)` does it in the SQL, and so does calling
the procedure by its own name, where it is in the project, no other script changes it and the name can't be a system procedure's.

## What it rests on

There is no engine rule to observe here: it says what haruspex does. `A_function_of_another_type_gives_its_declared_type_and_may_be_null` (`JsonFunctionTests`) shows haruspex giving it.
For `EXEC @r = …`, `An_exec_of_a_scalar_function_assigns_its_value_which_may_be_null` (`ExecObservationTests`) shows SQL Server giving the NULL
([decision 0306](../decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md)).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
