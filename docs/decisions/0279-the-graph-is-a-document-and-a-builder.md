# The graph is a document and a builder

**Date:** 30 Dec 2026

**Decision.** The graph of a project's objects is in two layers. `Haruspex.GraphDocument` holds the document, as records and their JSON, and refers to `Haruspex.Collections` alone.
`Haruspex.SqlServer.Graph` builds one from a `DatabaseModel`, by the names that `WrittenNames` finds in each body. It sees neither the IR nor inference.

**Context.** A tool that says what a change affects reads the graph, and so may an editor or a script. None of them needs a parser or SQL Server's model. What builds the graph needs both, and binding.

**Alternatives.**

- *One layer.* Whatever read the document would depend on ScriptDom.
- *Build it in Inference.* That layer sees the IR, and what depends on what is a question of names, which needs no result's shape.
- *Build it from bound queries.* A bound query needs the columns of each temporary table, and gives a source it doesn't model no name, so a body that can't be bound would lose its edges.

**What an id is.** A prefix for each set of names SQL Server keeps apart, a colon, and the name as its first definition spells it: `object:apiary.hive`, `type:apiary.weight`. The prefixes are
`object`, `type`, `xml`, `assembly`, `ddl-trigger` and `server-trigger`. A name of another database or server has those parts too. A part that holds a dot or a bracket is bracketed and one that is
left out is `[]`, so `[a.b].c` and `a.b.c` are two ids. An object that nothing defines may be spelt in several ways, and its id is the first in ordinal order, so that the order of the
files changes nothing. Such names are gathered ignoring case, since the collation of another database isn't known, so two objects of one that tells case apart are one node.

**What the builder needs.** The model holds what a result's shape rests on, and a graph needs more: an index's filter, a key's action, a second definition of a procedure. So a read that is asked to
keeps the source's statements (`DatabaseModel.Kept`), as ScriptDom parsed them. An element of a package is kept as the statement that would declare it, which gives the builder one form to read. A
model read without them is refused, since its graph would look whole. Generation doesn't ask for them, so it holds no more than it did.

**Where a node comes from.** `origin` tells the project's own objects (`source`) from those of another project or package of the same database (`reference`), the server's (`system`) and one that
only a statement in a body makes (`statement`). The kind of an object is left out where the source doesn't say it, as of one in another database.

**How it is held to be right.** `GraphAgreementTests` compares it with three older readers of names. `PackageDependencyTests` compares it with the dependencies that a DACPAC's build recorded for
each body: each is an edge, and each edge that the package doesn't record has a reason from a closed list. That comparison leaves out what the graph doesn't have yet: computed columns, checks,
defaults, foreign keys, security policies' predicates, what a synonym stands for and the types of columns and of a module's header. A string that is an object's name isn't followed either.

**In the code:** `DependencyGraph`, `GraphJsonWriter`, `ObjectGraph` and `GraphBuilder`; the fields are in
[the document's README](../../src/Haruspex.GraphDocument/README.md).
