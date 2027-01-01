# SQL in a string is read where it is run

**Date:** 1 Jan 2027

**Decision.** The graph reads the SQL that a body or a script runs from string literals, and the names that the arguments of the server's own procedures and functions give, as it reads any other statement.
Each edge that comes from such SQL is marked `dynamic`. A string that is some object's name, and that no rule reads, gives a `possible` edge with `in` `string`, since it may be data.

**Context.** `EXEC (N'DELETE apiary.hive;')` uses the table as surely as the statement without the string does, and `OBJECT_ID(N'apiary.hive')` stops working when the table is renamed. Each was an entry
that said "this may do anything", which is true of a body whose SQL is put together when it runs, and too little to say of these.

**The text is read by the rules of the place it runs in.** All of this was observed on SQL Server 2022 and 2025:

- A name without a schema is the caller's, not the module's. `inserted` and `deleted` aren't there, and the temporary tables of whoever runs the text are.
- `sp_executesql` takes its text from its first argument and the parameters' declarations from the second, whatever the call names them.
- `EXEC other.sys.sp_executesql` runs its text in `other`, and so does what comes after `USE other` in a text, to the text's end. What it names is another database's, as if it were written with that name.

Where the text has a variable, doesn't parse or holds the client's `GO`, the entry stays. Where a deployment puts a `$(variable)` in it, or a `USE` runs only under a condition, its edges are `possible` beside the entry.

**Only listed procedures are read.** A procedure of the server's that isn't listed may do anything, since many run a string that they are given. Each that is listed says which argument names what, and
whether it raises an event: `sp_rename` raises `RENAME` and `sp_tableoption` `ALTER_TABLE`, so either may fire a trigger on the database.

**What a string declares is the object's.** A key, an index or a policy made in a string that a script or a body runs gives its table the edges that it gives in a script, all `possible`, since the
source doesn't say that the string has run. `sp_bindefault` and `sp_bindrule` give the table or the type an edge to the default or the rule. A module that a string defines is read as another definition.

**`defined-twice` goes only where every string was read.** A module with two definitions has the edges of both and no entry. That holds only while no other string could define a third: one that is run from a
variable, by a procedure's name in a variable, on another server or by a procedure that isn't listed keeps the entry, and so does one that defines a module without saying its schema or with a variable in its name.

**An event notification leads to its queue.** The server sends a message for each event to the service that `CREATE EVENT NOTIFICATION` names, and the service's queue runs its procedure (observed on SQL Server 2022 and 2025). So whatever
raises the event has a `possible` edge to the queue, with `in` `event-notification`, where the source has the service and the notification is for the current database. From the queue, the graph has the edge to
its procedure already. Where the service or the queue may be changed, or is another instance's, a `service-broker` entry says that more may run.

**Alternatives.**

- *Read a string's names by searching it for words.* It would miss what a parser sees, such as an alias or a name without a schema, with nothing said.
- *Leave every string as an entry.* A question about any table would then name each body that runs a string, however plain the string.
- *Mark every other string that is an object's name as sure.* `'order'` is mostly a value. One without a schema counts only in a module or a script that reads the system's views in some statement, since the word may reach that statement in a variable.

**Limits.** A notification on the server may name trace events, which no statement shows; the statement that makes one keeps its entry. A body in another database that adds a key to a table of this one gives
the table no edge.

**In the code:** `WrittenNamesFinder`, `SystemProcedureNames`, `NamingFunctions`, `RunText` and `EventNotifications`; tests in `StringEdgeTests`, `WrittenNamesTests` and `GraphStringObservationTests`.
