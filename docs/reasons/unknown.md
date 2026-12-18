# The null rule `unknown`

A null rule, `IrNullRule.Unknown` in the IR's model. A value may be null, or a result missing, because it rests on a value whose type is unknown, so nothing is proved of it.

## What it means

Nothing is proved about the value it names, so it may be null. Either the value's own type is unknown, or it is a variable's or a column's that keeps its type whatever it is given (a variable's declared type, or the type `SELECT … INTO` or a recursive CTE's anchor gave a column), and was given a value whose type is unknown; or a declared column's, which holds what its writes stored, written such a value. In the second case the value's type is known and its nullability rests on the unknown, which is counted among the unknowns where it reaches ([decision 0223](../decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)).


## What it rests on

There is no engine rule to observe here: it says what haruspex does. `Fetch_from_a_cursor_this_procedure_does_not_declare_once_assigns_unknown_values` (`DmlTests`) shows haruspex giving it.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
