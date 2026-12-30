# The graph says how far each doubt goes

**Date:** 30 Dec 2026

**Decision.** What the graph can't show of an object is an entry of its own, with a reason and one of three scopes:

| Scope | What it means for a question about an object |
|---|---|
| `any` | Whatever has the entry may depend on it |
| `names` | It matters only where the object may have one of the names given |
| `outside` | Another server or database is named, and what that does here isn't known: it may come back to any object, by a view or a trigger |

The scopes and the kinds of edge are closed, and a new one raises the format's version. The reasons are open, and a reader that doesn't know one goes by its scope.

**Context.** Some uses can't be seen in the source: SQL built at run time, an encrypted procedure, a name that nothing defines. A graph that left them out would say "nothing uses this table" when it
can only say "nothing that can be seen". One that marked them all alike would say it of every table for the sake of a missing name in a `GRANT`.

**What has which scope.** A missing name that is read, written or run is `any`, and keeps its name. It may be a view, or a table with a trigger, or a procedure that writes any table, and the source
doesn't have its text. A missing name that is only named, as in a `GRANT`, is `names`, and so is a sequence, an XML schema collection or an assembly.
A missing type of a value is `any`, since it may be a CLR type, whose code may read any table. A CLR type that is there has an entry of its own, as a CLR module has. A method or a property of a value
is one too, unless only a type of the system's can have it: the graph doesn't follow what type a value is of.
`DBCC CHECKCONSTRAINTS` is the exception: it takes a constraint's name too, and what it then checks is a table that it doesn't write, so a name that isn't found is `any`.

**Where a name may be more than one thing, all are kept.** The project's own procedure named `sp_` or `xp_` has a `possible` edge beside the `any` for the server's, since which of the two runs isn't
settled. So has a call of another number of a numbered procedure. A body that uses a temporary table or a cursor it doesn't surely make has a `possible` edge to each body that makes one of the
name, whether or not a call between them is known, and an entry, since an application may make it too.

**A call into another database is `any` unless its code can be read.** Where the project holds that database's schema, what the call leads to is followed there, and each name that may be of this
database is a `possible` edge. The `any` goes only where nothing on the way has one of its own. The database's own graph is what is followed, so a trigger, a cascade or a synonym there leads on as it does here.

**Alternatives.**

- *An edge from the object to every other.* It would hide the real ones.
- *A list of warnings beside the graph.* A tool could pass over it, and its answer would then be a false all-clear.
- *Follow a chain of calls to find whose temporary table it is.* A chain through `EXEC @name` would be missed in silence.

**In the code:** `GraphScope`, `GraphUnresolved`, `UnresolvedReasons` and `GraphBuilder`; tests in `ObjectGraphTests` and `GraphReasonsTests`.
