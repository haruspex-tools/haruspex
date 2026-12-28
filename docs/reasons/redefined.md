# The unknown reason `redefined`

An unknown reason, `IrUnknownReason.Redefined` in the IR's model. A value or a result is unknown because the object is defined more than once, or another statement changes it or what its name means.

## What it means

An object that a statement other than its definition may change, in a way haruspex doesn't apply:

- a second definition, an `ALTER` or a `DROP` in another script, where the source doesn't say which script runs first;
- an `ALTER TABLE` that changes a table's columns, in the script that creates the table, in another or in a deployment script;
- a statement in a procedure's body or a query file, which may run at any time;
- an `sp_rename`, an `sp_changeobjectowner` or an `ALTER SCHEMA … TRANSFER`, in any script, of the object or a part of it, or that may give its name
  to another object;
- one of those in a script that takes the name from a variable, which may be the name of any object;
- a deployment script that names the object and can't be read;
- a name written as neither of two objects was created, which the collation may take for either: `[Cafe]` beside `[cafe]` and `[Café]`.
- the transaction it is defined in, where nothing shows that the script commits it ([decision 0264](../decisions/0264-a-definition-counts-only-where-it-is-surely-committed.md)).

A procedure or a view that one script creates and then alters is read as that script leaves it ([decision 0080](../decisions/0080-the-last-definition-in-a-script-stands.md)).

The parameters of such a procedure have this reason too. Their names, defaults and `OUTPUT` are still those of its `CREATE`, since SQL Server refuses a call
where one of those is wrong ([decision 0261](../decisions/0261-a-changed-procedure-s-parameters-have-no-type.md)).

## What to do

The reason names the statement and its place.

If a script renames or moves something, write the new name or schema into the object's `CREATE` and take the statement out of the project. A
rename isn't followed, because one may fail and the script go on ([decision 0255](../decisions/0255-what-a-script-renames-is-doubted-not-followed.md)).

If the reason says that a name is neither of two as created, write each name exactly as its `CREATE` does
([decision 0265](../decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md)).

If every object of the project has this reason and it says that the statement *takes a name that isn't written as a literal*, that one line is the
cause. Write the name in it as a literal, `EXEC sp_rename 'dbo.plant', 'plant_old'` for `EXEC sp_rename @old, @new`, and only what it names is
unknown.

To change it, keep one definition: write the change into the object's `CREATE`. Or, for one value, override its type under `"paths"` in the config file, with `"type"` and `"import"`; for all that a procedure returns, declare the results in the config file's `"results"`.

## What it rests on

There is no engine rule to observe here: it says what haruspex does. `A_procedure_changed_after_its_create_has_unknown_results` (`ConstructTests`) shows haruspex giving it.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
