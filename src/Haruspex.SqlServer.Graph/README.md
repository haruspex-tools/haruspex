# Haruspex.SqlServer.Graph

Builds the graph of a SQL Server project's objects from its model: what the body of each view, function, procedure and trigger reads, writes, runs and names, and what each script and query file does. The gravest fault a graph
can have is an edge that is missing with nothing said, so whatever can't be followed is an entry with a reason. The document it makes is in
[`Haruspex.GraphDocument`](../Haruspex.GraphDocument/README.md), and why the two are apart is in
[decision 0279](../../docs/decisions/0279-the-graph-is-a-document-and-a-builder.md).

## How data flows through it

```mermaid
flowchart LR
    model["DatabaseModel"] --> builder["ObjectGraph.Of"]
    names["WrittenNames: each name in a body, and what it means"] --> builder
    builder --> document["DependencyGraph"]
```

Every body is read before any edge is made, since what one means may be in another: a procedure that reads its caller's `#work` depends on each body that makes a `#work`.

## Example

```csharp
var graph = ObjectGraph.Of(SqlScriptFolder.Read("database", statements: true).Model);
foreach (var edge in graph.Edges.Where(e => e.To == "object:apiary.hive"))
    Console.WriteLine($"{edge.From} {edge.Kind} it");
```

The builder needs the statements that the model doesn't hold (`DatabaseModel.Kept`), which a read keeps only where it is asked to. It refuses a model without them, since the graph would look whole.

## What a name gives

| The name is of | What the graph has |
|---|---|
| one object of the project, for certain | a sure edge |
| one of several objects, or one that a statement may rename, move or replace | a `possible` edge to each, and an entry where it may be none of them |
| `json`, or `vector` without a length, as a type, where the project has a type called that | a `possible` edge to the project's type, and an entry where a statement may make it. SQL Server 2022 means the project's by the name, and 2025 has its own. `CAST`, `CONVERT` and `RETURNING` never mean the project's, and have the edge too |
| nothing in the project | an entry with the names that would satisfy it, and a `possible` edge to each object of the name that a body makes |
| another database or server | an edge to a node of that name and an entry. What the code of a database that the project holds does here is there too (below). The source doesn't say what its own database is called, so where the project doesn't declare that database, the object of the name here is `possible` too |
| a temporary table, temporary procedure or cursor that the body doesn't surely make | a `possible` edge to each body that makes one of the name, and an entry, since an application may make it too |
| `inserted` or `deleted` in a trigger | nothing more: they are rows of the table the trigger is on, which it `references` |

## What nobody writes

A write or a statement may set off more than it names. Each such edge says what sets it off (`in`) and which operations do (`on`), so a reader that follows a `delete` of a table goes from it by the edges
whose `on` has `delete`.

What a module's body adds to an object, such as a key by `ALTER TABLE`, stays once the body has run, so it is there as a script's is, and `possible`.

| In the source | What the graph has |
|---|---|
| a trigger on a table or a view | the table `fires` it. One that some statement disables has a `possible` edge, since another may enable it |
| a trigger on the database or the server | each module with a statement of its event `fires` it. A statement whose event isn't known may fire any of them |
| a foreign key or an edge constraint | the child `references` the parent. The parent `writes` the child on an event with an action, and `reads` it on any other, since a row there refuses the change |
| a temporal table | it `writes` its history. A query `FOR SYSTEM_TIME` reads the history too |
| an indexed view | each table under it `writes` the view on every operation, since the view's unique index may refuse the row |
| a security policy | the policy `references` its table, and both execute its function |
| a check, a default, a computed column, a filtered index | the table does what the expression does |
| the type of a column, a parameter or a returned value | what declares it `references` the type |
| a synonym | whoever uses it has an edge to it and one to its target, `through` the synonym |
| a write to a view or an inline function | an edge to it and one to each table under it, `possible` where there are several or an `INSTEAD OF` trigger covers the event |
| an event notification | whatever raises the event `writes` a message to the service's queue, which `executes` its procedure. Where the source doesn't have the service, or may change it, there is an entry too |

## What a script and a query file do

Each script, a deployment script too, is a node where it does something, and each query file is one always. A script's batches are read together, since a later one has the temporary tables of an earlier.

A statement that only declares an object, such as `CREATE TABLE`, `ALTER TABLE … ADD` or `CREATE INDEX`, is the object's, and its place is one of the object's `definitions`. So a script that only declares is no
node, unless a trigger on the database or a notification is for what it does. Under an `IF`, and in a deployment script, such a statement is the script's as well: the script `writes` the object, and what the
statement declares is the object's, `possible`.

What a package lists isn't a script, so it is nothing's but the object's. Why is in [decision 0308](../../docs/decisions/0308-a-script-has-what-it-does-and-an-object-what-it-is.md).

## What a string holds

SQL that is run from literals, by `EXEC (…)` or `sp_executesql`, is read as any other, at any depth, and each site says `dynamic`. Its names are the caller's, and after a `USE` or in
`EXEC other.sys.sp_executesql` they are the other database's. What it declares, such as a key, is its table's, and `possible`. A module that it defines is read too.

The server's own procedures and functions that take a name, such as `sp_rename`, `sp_recompile` and `OBJECT_ID`, name what their argument says. `SystemProcedureNames` and `NamingFunctions` list them, and
one that isn't listed has an entry. Any other string that is the name of an object here gives a `possible` edge with `in` `string`, since it may be data: one with its schema anywhere, and one without where
any statement of the same module or script reads the system's views.

Why is in [decision 0307](../../docs/decisions/0307-sql-in-a-string-is-read-where-it-is-run.md).

## What another database's code does here

Where the project refers to another database's project or package, that database's own graph is built and followed: from the procedure that a body calls, the view it reads or the table it writes, through what
those call, read and set off. Every name there that may be of this database is a `possible` edge from the body, `through` the name that the body writes. It is never `sure`, since the other
database's code doesn't say which database this one is. Where all that a call leads to can be read, the call has no `runs-elsewhere`; it keeps `other-database`, as every use of another database does.

A trigger on the server runs for a statement in any database, so one that either defines is followed from the other's statements too. A trigger on a database runs for a statement about an object of that
database, whichever one the statement is in. So a `CREATE TABLE` or a `SELECT … INTO` that names another database fires that one's triggers and not this one's, and the other's code may fire this one's.

A call that goes on to a third database is followed where this project holds that one by the name the code writes. By a variable, it may be any.

## What can't be told

| Reason | Scope | When |
|---|---|---|
| `missing-object` | `any`, or `names` for what is only named | Nothing in the project has the name. What is read, written or run may do more: a view, or a table with a trigger. So may a value of a type, which may be a CLR one |
| `kind-not-held` | as above | As above, where the name may be of a kind that has no node, such as an external table. `DBCC CHECKCONSTRAINTS` takes a constraint's name too, whose table isn't written, so its scope is `any` |
| `name-may-change` | as above | A statement may give the name to another object, or the collation may take it for another's |
| `whole-schema` | `names` | A permission on a schema holds whatever else is in it |
| `maybe-this-database` | `names` | The database may be this one, and nothing here has the name |
| `other-database` | `outside` | What the name means elsewhere may come back here, by a trigger or a view |
| `caller-table` | `any` | A temporary table that may be the caller's |
| `caller-procedure` | `any` | A temporary procedure, which the caller makes |
| `caller-cursor` | `any` | A cursor that may be the caller's |
| `encrypted` | `any` | The source doesn't hold the module's text |
| `history-not-named` | `names` | A temporal table whose history table the source doesn't name, so the server names it |
| `ddl-event` | `names` | A statement whose event isn't known, which may fire any trigger on the database or the server |
| `synonym-of-synonym` | `names` | A synonym for another synonym, which SQL Server refuses to follow (470) |
| `clr-body` | `any` | The code of the module or the type is in an assembly |
| `type-method` | `any` | A method or a property of a value, whose type may be a CLR one |
| `no-body` | `any` | The source lists the module without its text |
| `defined-twice` | `any` | Another statement defines, changes or drops the object too, so the definition that stands may not be the one that was read. The edges of the one that was read are `possible`. Where every other definition is in a script or in a string that is read, and no string is run that isn't, each is read too, with `possible` edges, and there is no entry |
| `procedure-number` | `any` | A number of a numbered procedure other than the first, which isn't read |
| `statement-not-handled` | `any` | A kind of statement or table source that no rule reads |
| `name-not-handled` | `any` | A name that no rule reads |
| `dynamic-sql` | `any` | SQL that is run from a string and isn't known: a variable is in it, or it doesn't parse |
| `procedure-variable` | `any` | `EXEC @name` |
| `system-procedure` | `any` | A procedure that may be the server's own and isn't listed, or an argument that gives no name to read. Where the project has one of the name, the edge to it is `possible` |
| `function-takes-name` | `any` | A function that takes an object's name or SQL as a string, which isn't listed or whose argument isn't a literal |
| `runs-elsewhere` | `any` | A call or a query that another database or server runs, whose code may name this database, where the project doesn't hold that code or can't read all that it leads to |
| `reads-elsewhere` | `outside` | Rows read from outside the database, by a source that runs nothing here. `OPENDATASOURCE` may name this server, and no edge says what it then reads |
| `service-broker` | `any` | A Service Broker statement, or an event that one is notified of, which may start a procedure that the source doesn't show |
| `partition-function` | `any` | A change to a partition function or scheme, which changes each table on it |

Why there are three scopes is in [decision 0280](../../docs/decisions/0280-the-graph-says-how-far-each-doubt-goes.md).

## What it guarantees

- **Nothing in a body is dropped in silence.** Every name that `WrittenNames` finds is an edge, an entry or both, and everything it can't follow is an entry.
- **`sure` means that one object.** An edge is `sure` only where the name can mean nothing else and the body surely is the module's definition.
- **It agrees with what else is known of the same objects** (`GraphAgreementTests`, `PackageDependencyTests`): older readers of haruspex's, and the dependencies that a DACPAC's build recorded.
- **It has what a server shows** (`GraphObservationTests`): the dependencies that its own views list, the triggers that run, and each object that another stops working without.

## What it deliberately doesn't do

A notification on the server may be for trace events, which no statement shows: the statement that makes one has the entry. A body in another database that adds a key to a table of this one gives the table no edge.

**A `USE` in a script of a folder, or in a query file, is taken to name this database**, since that is mostly what it names there, so what follows it may be `sure` and run elsewhere. The `USE` has its `any` entry.
In a deployment script only `$(DatabaseName)` names this one, and what follows any other `USE` is `possible`.

**An object that a deployment script names through a SQLCMD variable nothing sets isn't said to be another than the rest.** Each variable gives a node of its own, such as `dbo.haruspex_unset_6_REGION` for
`dbo.[$(Region)]`, and a name over 12 characters a hash in place of its own. Two variables may hold one value, and either may hold the name of an object of the project's, so two nodes may be one object. Every edge to or from
such a node is `possible`. So is what a trigger does where a script changes or creates a trigger through a variable, which may be that one: it has a `defined-twice` entry.

**An edge of a definition is `possible` where a statement may undo what it says.** That holds wherever the statement is: in a script, in a module's body or in a string that either runs. Whether it runs, and whether
another puts back what it takes away, isn't known. It is so of:

- a trigger that is dropped, renamed or disabled, or that another definition puts on another table or event
- a synonym that is dropped, renamed or moved
- a foreign key or a check under `NOCHECK CONSTRAINT`
- a foreign key to a table, when an index of that table is disabled which the key may go by. Turning the index on again leaves the key off
- the history of a table whose system versioning is set off
- a security policy whose state is off, or one of whose predicates is dropped or altered
- the clustered index of a view, when it is dropped or disabled, or the clustered index of a table under it is
- the procedure of a queue that is dropped, turned off or given another

In a script of a folder, a `DROP` takes nothing away from what the same script says of the object after it, since the script makes that again. What another script says of it is `possible`.

**No edge to an object isn't "nothing uses it".** An application's own SQL is there only where it is in a query file, and an entry may be about the object.

How haruspex works, layer by layer, is in [the guide](../../docs/internals/README.md). Tested in `ObjectGraphTests`, `StringEdgeTests` and `ScriptEdgeTests`, and over every fixture in `GraphSnapshotTests`.
