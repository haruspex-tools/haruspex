# A script has what it does, and an object what it is

**Date:** 1 Jan 2027

**Decision.** In the graph, a script is a node with the edges of its statements, and so is a query file. A statement that does nothing but declare an object, run whenever its script is, belongs to that object
instead: `CREATE TABLE`, `ALTER TABLE … ADD`, `CREATE INDEX`, `CREATE TYPE` and their like. A script with no other statement has no node.

**Context.** A question about a table needs all that uses it, and a deployment script that updates it or a query file that reads it is a use. Most scripts of a project only declare one object each, though. With a node for each,
a table's foreign key would appear twice, once as the table's and once as its script's, and the scripts would outnumber the objects while saying nothing that the objects don't.

**What counts as only declaring.** The statement stands by itself in a script that isn't a deployment's, and names what it declares in this database. Under an `IF` it may not run, and in a deployment script the tables may
already have what it says. There the script `writes` the object, and the object has the edges that the statement declares, each `possible`. Both are needed: a reader who starts from a parent table goes on by
the foreign key's own edge, and never by the script's.

**An object's `definitions` list each such statement**, the one that creates it first, so a reader can go to the index or the key that gives an edge. More than one place therefore doesn't mean that an object is defined twice. The
`defined-twice` entry says that.

**A trigger on the database is fired by the script that declares**, `possible`, since a build compares a declaration and doesn't run it. This is the one thing that gives a script with only declarations a node, with a
notification for the event. The event that a module's definition raises isn't held, so it may fire any of them.

**A file's batches are read together.** They run in one session, so a later batch has the `#work` that an earlier one made.

**A query file is always a node**, since it is there to be run. Its statements are read as the caller's, and its parameters' declared types are references.

**After a `USE`, a deployment script may be in another database.** Until `USE [$(DatabaseName)]` brings it back, what it does here is `possible`. The deployment scripts of a project run in one session and may include each other, so one that leaves the database puts the others in doubt as well, each until its own `USE [$(DatabaseName)]`. In a folder's scripts `USE [apiary]` is mostly the database's own name, and they are read so.

**Alternatives.**

- *A node for every script.* It says each foreign key twice, and a count of scripts would be a count of files.
- *No node for a script, and its edges on the objects it names.* An `UPDATE` in a deployment script is no part of what the table is, and a reader who asks what the table does would be told that it writes itself.
- *A node for each batch.* A batch has no name, and its number changes when one is added above it.

**In the code:** `Script` and `GraphBuilder`; tests in `ScriptEdgeTests`.
