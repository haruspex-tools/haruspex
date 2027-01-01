# Haruspex.GraphDocument

The graph of a database's objects as a document: which object reads, writes, runs or names which, and where. It answers "what depends on this table?", so a use that can't be seen
in the source is said too, with how far the doubt goes. It knows no SQL and no engine:
[`Haruspex.SqlServer.Graph`](../Haruspex.SqlServer.Graph/README.md) builds one from a SQL Server project
([decision 0279](../../docs/decisions/0279-the-graph-is-a-document-and-a-builder.md)). [`haruspex graph --json`](../../docs/command-line.md#graph) writes the document, whose schema is `schemas/haruspex.graph.schema.json`. The format may change until haruspex 1.0.

## How data flows through it

```mermaid
flowchart LR
    builder["an engine's builder"] --> document["DependencyGraph: nodes, edges, what can't be told"]
    document --> writer["GraphJsonWriter"]
    writer --> json["JSON, the same bytes for the same graph"]
```

## Example

```csharp
var graph = new DependencyGraph(
    "sql-server",
    [new GraphNode("object:apiary.hive", "apiary.hive") { Kind = "table" }, new GraphNode("object:apiary.tidy", "apiary.tidy") { Kind = "procedure" }],
    [new GraphEdge("object:apiary.tidy", GraphEdgeKind.Writes, "object:apiary.hive", [new GraphSite(new GraphPlace("tidy.sql", 2, 8), IsSure: true) { Operations = [GraphOperation.Delete] }])],
    [],
    []);
Console.WriteLine(GraphJsonWriter.Write(graph));
```

## The fields

| Field | Where | Meaning |
|---|---|---|
| `$schema` | the document | The address of the format's schema |
| `version` | the document | The format's version. A new kind of edge or scope raises it; a new field doesn't |
| `engine` | the document | The database engine, whose words the kinds, the reasons and `in` are |
| `detail` | the document | What the graph is of: `objects` |
| `nameComparison` | the document | How the database compares names, or null where the source doesn't say |
| `collation` | `nameComparison` | The collation that compares them |
| `nodes` | the document | The objects |
| `edges` | the document | What each object does to another |
| `unresolved` | the document | What can't be told of an object's own uses |
| `unread` | the document | What of the source wasn't read |
| `id` | a node | The set of names it is in, a colon and its name, as the first definition spells it. Two graphs' ids are matched by `nameComparison`, not by their bytes |
| `kind` | a node, an edge, a part that wasn't read | A node's kind, left out where the source doesn't say. An edge's is `reads`, `writes`, `executes`, `fires` or `references`. A part's is `element`, `package`, `script` or `string` |
| `name` | a node, a name, a package, an element | A name, or an element's type; null in a list of names where it may be any |
| `server` | a node | The linked server that a name gives |
| `database` | a node | The database that a name gives, where it isn't the one that was read |
| `origin` | a node | `source` for an object of the project, `reference` for one of another project or package of the same database, `system` for the server's own, or `statement` for an object that only a statement in a body makes. Left out where it isn't told |
| `schemaBound` | a node | `true` where a definition of the module is `WITH SCHEMABINDING`; left out otherwise |
| `definitions` | a node | Where it is defined, then each place where another statement declares something more of it, such as an index. More than one place doesn't mean that it is defined twice: a `defined-twice` entry says that |
| `at` | a definition, a site, an entry, a script, an element | A place: file, line and column |
| `from` | an edge | The id of the object that does it |
| `to` | an edge | The id of the object it is done to |
| `sites` | an edge | Each statement that does it, at the first place that names the object. A statement that surely does one thing and may do more has two |
| `certainty` | a site | `sure`, or `possible` where it may be another object |
| `in` | a site, an entry | In a site, what the two share where it isn't the object's name (`temporary-table`, `temporary-procedure` or `cursor`), or what sets it off where no statement does it: `trigger`, `ddl-trigger`, `event-notification`, `foreign-key`, `edge-constraint`, `history`, `indexed-view` or `security-policy`. It is `string` where only a string has the object's name, which may be data. In an entry, the id of the object that has the doubt |
| `dynamic` | a site | `true` where the statement is in SQL that is run from a string; left out otherwise |
| `on` | a site | The operations on the object it is `from` that set it off, of those `operations` has |
| `through` | a site | The id of the synonym, view, function or table that the statement names, or of any object of another database, where it reaches this object through that |
| `insteadOf` | a site of `fires` | For a table's or a view's trigger, whether it runs in place of the write |
| `fires` | a site of `writes` | `false` where the write is known to set off none of the object's triggers; left out otherwise |
| `operations` | a site of `writes` | Any of `create`, `define`, `delete`, `insert`, `truncate` and `update` |
| `searched` | a site | The schemas looked in for a name written without one, null for any: an object added to one of them may be found instead |
| `allColumns` | a site | True where it depends on the object's whole list of columns, as `SELECT *` does |
| `how` | a site | The statement, where the operations don't say which |
| `reason` | an entry | Why it can't be told. The reasons are the engine's, and a reader that doesn't know one goes by its scope |
| `scope` | an entry, a part that wasn't read | `any`: any object may be concerned. `names`: only one that may have one of the names. `outside`: another server or database is named, and what that does here isn't known |
| `names` | an entry, a part that wasn't read | The names it is about, where they are known |
| `set` | a name | The set of names it is in, as an id begins; left out where it may be any |
| `schema` | a name | Its schema; null where it may be any |

**What says who depends on an object** is every edge to it, and also each entry whose scope is `any` or `outside`, each whose `names` may match it and each part that wasn't read. A tool that reads only the
edges says "nothing uses this" of an object that SQL built at run time may use, or that another database's view or trigger does.

## What it guarantees

- **The same graph gives the same bytes**, whatever order its lists are in: each is sorted ordinally, but `definitions` and `searched`, whose order means something, a path has `/` on every platform, and there is no date or machine's name.
- **Every field written is in the table above** (`GraphJsonWriterTests`). A reader ignores a field it doesn't know. One that is absent wasn't recorded, which isn't "none".

## What it deliberately doesn't do

- **No SQL**: what a name means and what a statement does are the builder's.
- **No columns**: the graph is of whole objects.
- **No callers outside SQL**: an object that no edge reaches has no caller in SQL, and an application may still use it.

How haruspex works, layer by layer, is in [the guide](../../docs/internals/README.md). Tested in `GraphJsonWriterTests`.
