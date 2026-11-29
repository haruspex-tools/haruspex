# The null rule `declared`

A null rule, `IrNullRule.Declared` in the IR's model. A value may be null, or a result missing, because its declaration says it may be.

## What it means

Its declaration says it may be null, or absent: in results declared for a procedure whose results cannot be inferred, in the
config file (`results`) or in the SQL (`haruspex.results`). The IR doesn't say which, so neither does the text. `IrNullReason.At` is the procedure declared.


## What it rests on

There is no engine rule to observe here: it says what haruspex does. `A_rowset_is_declared_by_the_schema_of_one_row` (`ResultsDeclarationTests`) shows haruspex giving it.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
