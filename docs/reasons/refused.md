# The unknown reason `refused`

An unknown reason, `IrUnknownReason.Refused` in the IR's model. A value or a result is unknown because the database refuses the SQL it comes from, or may, when that is created or when it runs.

## What it means

SQL Server refuses to create the object, or creates it and fails each call when it reaches the statement. It is also given where which of the two happens isn't sure, and where the database's collation may take two names for one, which the server then refuses. The unknown's detail says which it is, the server's error and what to change.

## What to do

To change it, change the SQL, or the declared compatibility level, as the unknown's detail says. Declaring the results doesn't help: the call fails whatever is declared.

[HAR2109](../diagnostics/HAR2109.md) lists what SQL Server refuses to create, with what creates it instead.

## What it rests on

Observed against SQL Server in `Where_several_derived_tables_are_refused_the_server_reports_one_first` (`RefusedDerivedTableObservationTests`), and for each error by the tests its rule names.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
