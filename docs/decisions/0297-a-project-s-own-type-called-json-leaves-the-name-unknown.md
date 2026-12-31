# A project's own type called `json` leaves the name unknown

**Date:** 31 Dec 2026.

**Decision.** Where the project has a type of its own called `json`, whatever is written `json` without a schema is unknown, and the reason names the type. That goes for a column,
a parameter, a variable, a table type's column, a function's return type, the target of `CAST` and `CONVERT` and their `TRY_` forms, a column of `OPENJSON … WITH` or `WITH RESULT SETS`, and `RETURNING json`.
The check of such a parameter takes any value, and the warnings that rest on SQL Server's own `json` aren't given.

- **A type in any schema counts**, in any case, and one that a statement in a body or a script may make counts too, `sp_addtype` included. A statement whose name isn't written as a literal doesn't.
- **A name written with its schema** (`dbo.json`) is the project's type, as before.
- **An alias type of what is written `json`** is unknown too. 2022 refuses to create one either way (222).
- **A column written `json AS JSON`** in `OPENJSON … WITH` is still JSON text, since `AS JSON` gives JSON or an error whatever the type.
- **The graph of the objects** says that what is written `json`, or `vector` without a length, may mean the project's type, of any schema. It says so of `CAST`, `CONVERT` and `RETURNING` too, which never do: one rule for the name says too much there, and never too little.
- **In a project without such a type nothing changes.**
- **A `vector` without a length** follows the same rule where the project has a type called `vector`. It was unknown already, but what rests on its type wasn't: `DATALENGTH` of such a column was typed `int`, and is a `bigint` where the
  project's type is of `nvarchar(max)`. With a length, `vector(3)`, it never means a project's type, so nothing changes.

**Context.** `json` came with SQL Server 2025. 2022 has no such type, so a project may have `CREATE TYPE dbo.json FROM nvarchar(40)`, and a column declared `json` is then an `nvarchar(40)` that holds any text. The
name was taken for SQL Server's own type, and the column was said to hold JSON.

**What it rests on.** Seen on SQL Server 2022 CU28 (build 16.0.4335.5) on 31 Dec 2026, by hand:

| Written | Where 2022 looks for the type |
|---|---|
| a parameter's type, or a function's return type | the module's schema, then `dbo` |
| a table's or a table type's column, or a variable, in a module too | the default schema of whoever runs the statement, then `dbo` |
| `[json]` in `OPENJSON … WITH` | as `json` |

- With only a `sales.json`, a table made by a user whose default schema is `dbo` is refused (2715), even in the schema `sales`. The same statement works for a user whose default schema is `sales`. The source
  doesn't say who that is, so a type in any schema may be the one meant.
- `sp_addtype 'json', 'nvarchar(40)'` makes the type, in `dbo`.
- `DATALENGTH` of a column is a `bigint` where the type is of `nvarchar(max)`. Of SQL Server's own `json` it is an `int`.
- `CAST` and `CONVERT` never take the project's type (243), nor does `RETURNING` (102).
- With a `dbo.vector`, `vector(3)` is refused (2716), and a bare `vector` is the project's type.

2025 refuses to create a type of either name (219, `No_type_called_json_or_vector_can_be_created`). A database that has one and is brought up to 2025 wasn't tried.

**Alternatives.**

- *Type it as the project's type.* That is right on 2022. On 2025 a database brought up from it may mean either, and that wasn't tried.
- *Keep `CAST` and `RETURNING` typed*, since they never mean the project's type on 2022. It would be sound there. But one rule for the name is simpler to state, and it costs only a project that has such a type.
- *Count a statement that may make a type of any name.* A project that renames types by a variable would lose every `json` it has, for a name nobody is likely to give.

**Reason.** The name means one thing on one version and may mean another on the next, and an answer comes back on both. It is the rule of
[decision 0293](0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md), applied to a type's name, as
[decision 0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md) applies it to a function's.

**In the code:** `DatabaseModel.OwnTypeCalled`, `SchemaRules.OwnNamesake`, `SqlTypes.OwnNamesake`; `NameResolver.OwnNamesakes` for the graph; `OwnJsonTypeTests`.
