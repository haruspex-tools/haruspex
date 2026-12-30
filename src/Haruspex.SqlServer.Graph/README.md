# Haruspex.SqlServer.Graph

Builds the graph of a SQL Server project's objects from its model: what the body of each view, function, procedure and trigger reads, writes, runs and names. The gravest fault a graph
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
| nothing in the project | an entry with the names that would satisfy it, and a `possible` edge to each object of the name that a body makes |
| another database or server | an edge to a node of that name and an entry. The source doesn't say what its own database is called, so where the project doesn't declare that database, the object of the name here is `possible` too |
| a temporary table, temporary procedure or cursor that the body doesn't surely make | a `possible` edge to each body that makes one of the name, and an entry, since an application may make it too |
| `inserted` or `deleted` in a trigger | nothing more: they are rows of the table the trigger is on, which it `references` |

## What nobody writes

A write or a statement may set off more than it names. Each such edge says what sets it off (`in`) and which operations do (`on`), so a reader that follows a `delete` of a table goes from it by the edges
whose `on` has `delete`.

| In the source | What the graph has |
|---|---|
| a trigger on a table or a view | the table `fires` it, a disabled one too, since any statement may enable it |
| a trigger on the database or the server | each module with a statement of its event `fires` it. A statement whose event isn't known may fire any of them |
| a foreign key or an edge constraint | the child `references` the parent. The parent `writes` the child on an event with an action, and `reads` it on any other, since a row there refuses the change |
| a temporal table | it `writes` its history. A query `FOR SYSTEM_TIME` reads the history too |
| an indexed view | each table under it `writes` the view on every operation, since the view's unique index may refuse the row |
| a security policy | the policy `references` its table, and both execute its function |
| a check, a default, a computed column, a filtered index | the table does what the expression does |
| the type of a column, a parameter or a returned value | what declares it `references` the type |
| a synonym | whoever uses it has an edge to it and one to its target, `through` the synonym |
| a write to a view or an inline function | an edge to it and one to each table under it, `possible` where there are several or an `INSTEAD OF` trigger covers the event |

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
| `defined-twice` | `any` | Another statement defines, changes or drops the object too, so the definition that stands may not be the one that was read. The edges of the one that was read are `possible`. Where every other definition is in a script and nothing runs SQL from a string, each is read too, with `possible` edges, and there is no entry |
| `procedure-number` | `any` | A number of a numbered procedure other than the first, which isn't read |
| `statement-not-handled` | `any` | A kind of statement or table source that no rule reads |
| `name-not-handled` | `any` | A name that no rule reads |
| `dynamic-sql` | `any` | SQL that is run from a string |
| `procedure-variable` | `any` | `EXEC @name` |
| `system-procedure` | `any` | A procedure that may be the server's own, and act on what its arguments name. Where the project has one of the name, the edge to it is `possible` |
| `function-takes-name` | `any` | A function that takes an object's name or SQL as a string |
| `runs-elsewhere` | `any` | A call or a query that another database or server runs, whose code may name this database |
| `reads-elsewhere` | `outside` | Rows read from outside the database, by a source that runs nothing here. `OPENDATASOURCE` may name this server, and no edge says what it then reads |
| `service-broker` | `any` | A Service Broker statement, which may start a queue's procedure |
| `partition-function` | `any` | A change to a partition function or scheme, which changes each table on it |

Why there are three scopes is in [decision 0280](../../docs/decisions/0280-the-graph-says-how-far-each-doubt-goes.md).

## What it guarantees

- **Nothing in a body is dropped in silence.** Every name that `WrittenNames` finds is an edge, an entry or both, and everything it can't follow is an entry.
- **`sure` means that one object.** An edge is `sure` only where the name can mean nothing else and the body surely is the module's definition.
- **It agrees with what else is known of the same bodies** (`GraphAgreementTests`, `PackageDependencyTests`): three older readers of haruspex's, and the dependencies that a DACPAC's build recorded.

## What it deliberately doesn't do

What nobody writes in a body isn't there yet: that a write fires a trigger, a foreign key, the expression of a computed column, a constraint or a default, what a synonym stands for, what a write through a view
changes, and the types of columns and of parameters. A name inside a string isn't followed, and neither are deployment scripts and query files. **So no edge to an object isn't yet "nothing uses
it"**, and no command writes the graph until it is.

How haruspex works, layer by layer, is in [the guide](../../docs/internals/README.md). Tested in `ObjectGraphTests`, and over every fixture in `GraphSnapshotTests`.
