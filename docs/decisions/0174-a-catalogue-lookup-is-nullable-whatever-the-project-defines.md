# A catalogue lookup is nullable whatever the project defines

**Date:** 5 Dec 2026

**Decision.** The catalogue functions are typed by the rule of [decision 0146](0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md):
each has the type the server fixes, and is nullable unless it is never NULL in any state. What a name or an id names when the
procedure runs, and what the caller may see of it, are states the project doesn't fix. So:

- Every lookup by name or id, and every property function of `int`, is `out-of-range`, even of an object the project defines:
  `OBJECT_ID('dbo.t')` is nullable though `dbo.t` is in the project. Each is NULL for a name or id that names nothing, an object
  of another type than the one asked for, a property it doesn't know or that doesn't apply, and anything the caller isn't
  allowed to see. The arguments' reasons are the call's too, and an id wider than the one the function converts it to may
  overflow.
- `OBJECT_DEFINITION` is `out-of-range` too: NULL for a table, an encrypted module, and a module the caller can't see.
- `DB_ID()` is never null, as `DB_NAME()` is. `SCHEMA_ID()` and `SCHEMA_NAME()` are `session-state`: NULL for a user whose
  default schema doesn't exist.
- `STATS_DATE` stays unknown. It is `datetime`, but NULL for statistics never updated, a state of the database that no null
  reason names yet, and `session-state` is not widened again to name it.
- `APPLOCK_MODE` and `APPLOCK_TEST` are never null: each argument they can't use is an error. The server describes
  `APPLOCK_MODE` as nullable. It is typed against that, as `XACT_STATE()` was, because it gave a value in every state.
- `OBJECTPROPERTYEX`, `DATABASEPROPERTYEX`, `SERVERPROPERTY` and `ASSEMBLYPROPERTY` are `sql_variant`, unknown as
  `unsupported-sql-type`.
- `DATABASE_PRINCIPAL_ID()` names the caller and waits with the login functions for a Windows server
  ([decision 0173](0173-a-session-or-server-value-is-typed-as-observed-in-every-state-a-client-can-make.md)).
  `DATABASE_PRINCIPAL_ID` with a name is an `int` lookup like the rest.
- `ORIGINAL_DB_NAME()` is `nvarchar(128)` and never null. It is the database the login named, and an empty string for a client
  that names none and in a startup procedure, which no client opened. A login whose default database was dropped can't
  connect without naming one.
- `FULLTEXTCATALOGPROPERTY` and `FULLTEXTSERVICEPROPERTY` stay unknown: they have not been observed on a server with full-text
  search.

**Context.** Observed on SQL Server 2025 RTM-CU10 (`FunctionObservationTests.Catalogue.cs`), at every compatibility level from
100. A user granted nothing sees none of the database's objects, columns, indexes, statistics or alias types, nor model and
msdb, so `OBJECT_ID`, `COL_LENGTH`, `OBJECTPROPERTY` and the rest give NULL to that user for an object that exists, whether it
is a user without a login or an invented login reached through `EXECUTE AS`. It sees the database's schemas, files and
filegroups. `OBJECT_ID('tempdb..#t')` finds a temporary table, and a name in another database is found. `FILEGROUP_NAME` and
`INDEXKEY_PROPERTY`'s key position convert to `smallint`, every other id to `int`.

**Alternatives.**
- *Type a lookup of an object the project defines as non-null.* The object may be dropped, renamed or moved when the procedure
  runs, and is NULL to a caller with no permission on it, which the project doesn't record. The claim would be one the server
  breaks.
- *A null rule of its own for what the caller may see.* `DB_NAME(id)` and `IDENT_CURRENT` already use `out-of-range` for a name
  or id the caller can't see. A new rule would move the format's version for no difference a reader acts on.
- *Type `OBJECTPROPERTY`'s values, 0 or 1 for its `Is…` properties.* Some properties give counts or ids, and which is asked for
  would have to be read from a literal. A later step, if a project needs it.
- *Type the four `sql_variant` functions by the property asked for.* `SERVERPROPERTY('Edition')` is `nvarchar` and
  `SERVERPROPERTY('EngineEdition')` `int`, but a variant reaches a client with its own base type, which the IR can't state yet.

**Reason.** A catalogue lookup reads the catalogue as it is when the call runs, to that caller. The project says what is defined,
not what is there or visible then. So the type, which every state agrees on, is claimed, and NULL is allowed wherever one state
gives it.

**What it costs.** `SELECT OBJECT_NAME(@@PROCID) AS name` is typed as possibly null, though in its own procedure it rarely is.
Each caller checks for a NULL it may never see.

**In the code:** the catalogue rows of `Typer.FunctionTable.cs`, `Typer.Catalogue.cs`; `FunctionTests.Catalogue.cs`,
`FunctionObservationTests.Catalogue.cs`; the rules in
[the inference reference](../../src/Haruspex.SqlServer.Inference/README.md#catalogue-functions).
