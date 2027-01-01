# The graph has a command of its own

**Date:** 1 Jan 2027

**Decision.** `haruspex graph` prints how many objects and edges a source has and what can't be told, and with `--json` writes the whole graph to standard output. Its schema is `schemas/haruspex.graph.schema.json`.
Both may change until haruspex 1.0, and the README doesn't show the command yet.

**Context.** What a change to a table touches is a question for a script, a CI job or an agent as much as for a person, and each needs the graph as data.

**It reads what `check` reads**, from the same argument or the same config file, and needs neither an output folder nor a selection, since it writes none and types nothing.

**What can't be told is no failure.** Most real sources have some, and a command that failed for them would be run with its exit code ignored. So the counts say it every time, the zeros too, and the exit code is 0.
A source with an error is a failure, with nothing on standard output: a graph without the file that didn't parse looks whole.

**The text counts by how far each doubt goes, then by why.** The three scopes are what a reader acts on. A reason's words are true of every use that they count. A procedure or a function that nothing in the project surely has is apart
from other missing names, since running it may do anything. A name that may be a constraint's has its own words, because the graph has no constraints: `OBJECT_ID(N'apiary.frame_hive')` is one.

**The schema is open.** The other schemas in `schemas/` refuse a field that they lack, and this one passes it, so a later version of haruspex can add columns without a new version of the format. A new kind of edge
or scope needs one, since a reader that passes over it would miss a use.

**Places keep the IR's two bases.** A query file is outside the source, so its places are relative to the config file's folder. The schema says how to tell: the file is the `name` of a `query-file` node.

**It is about as quick as the rest of a run.** An invented source of 4,000 tables, 4,000 procedures and 400 scripts, a file each, took 13 seconds and 300 MB, where `generate` took 16 seconds (1 Jan 2027, in a desktop's Linux virtual machine).

**Alternatives.**

- *JSON by default.* No other command does so, and the first thing that a person needs is how much isn't known.
- *`--out`.* A shell sends standard output to a file.
- *`--format`.* In `generate` and `check` it chooses the form of a report on a run.
- *Exit code 1 where something can't be told.* A script can ask that of the document.

**In the code:** `Graph`, `GraphSummary` and `GraphJsonWriter`; tests in `GraphCommandTests` and `GraphSchemaTests`.
