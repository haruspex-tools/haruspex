# An unknown is counted where a claim in the output rests on it, through its type or only through its nullability

**Date:** 16 Dec 2026

**Decision.** The IR's `unknowns` lists each place in the output whose claim rests on an unknown, and the count of unknowns is
the length of that list: the text summary, its counts by reason, the JSON report's `unknowns`, `check.unknowns: "fail"` and the
notes all count the same entries. A place rests on an unknown in one of two ways:

- **Its type is unknown**, as before: the type node is `unknown`, and the entry gives its reason.
- **Its type is known, and its nullability rests on an unknown.** A variable of a declared type keeps that type whatever it is
  assigned, so an unknown value assigned to it (`SELECT @total = MAX(t.missing) FROM sales.orders AS t`) leaves a known type and a
  reason it may be null, `{ "rule": "unknown" }`, which names only the unknown's place. The IR lists that unknown at each place
  the variable's value reaches, with the reason, the detail and the place of the unknown assigned. Declaring the place never null
  (`"nullable": false`) resolves it, as an imported type resolves an unknown type.

An unknown that changes no claim in the output is not counted: a column that can't be found in a `WHERE`, an `ORDER BY` or a
`COUNT`, or a variable assigned an unknown and never read, or read only through `ISNULL`. Each claim there still holds, since it
rests on a declaration or a function's own type, not on the unknown.

**Context.** The count was always the length of `unknowns`, but `unknowns` listed only places whose type is unknown. An unknown
assigned to a variable of a declared type left the variable's type known, so the IR listed nothing: no note said why, `check`
with `"unknowns": "fail"` passed, and the summary said "no unknowns". The generated comment said "May be null: its type is unknown,
so nothing is proved of it", where nothing else did. The value's claim was still sound: it may be null, which proves nothing. But
the module claimed less than a known value would have let it, which is what the count is for.

**Alternatives.**

- *Counting every unknown inference meets*, the second kind included. The count would then fail a check over SQL whose every
  claim holds, and a column that can't be found is a fault in the SQL, which a warning says better than an unknown.
- *Counting the reasons in the CLI*, from each place whose nullability names an unknown, with no change to the IR. The IR keeps
  only the unknown's place there, so the count could give no reason, no code and no note saying why.
- *Listing the unknown once, at the assignment*, rather than at each place it reaches. A place in the output is what an override
  resolves and what a reader checks, and one assignment may reach several places, or none.

**Reason.** The count is what `check` guards and what a reader of the summary acts on, so it should count what the generated
output shows the reader: every place whose claim an unknown weakened, each with its reason and a note.

**In the code:** `AssignedUnknowns` and `IrBuilder.Place` in `Haruspex.SqlServer.Inference`, where `Walker.Assign` and
`Value.JoinConverted` record what they convert, and `Typer.AsStored` what it stores; `OverrideApplier.Settle` in `Haruspex.Config`. Tested by `UnknownCountTests`,
and over the corpora by `CorpusFiguresTests` and `CorpusHarvestTests`.

**Amended 18 Dec 2026.** A variable isn't the only place that keeps its type whatever it is given. A column that
`SELECT … INTO` made keeps the type the statement gave it, and each later write converts to that type: an `UPDATE`, an
`INSERT`, `INSERT … EXEC`, `OUTPUT … INTO` or a `MERGE`, in the body or in a procedure it calls. So does a recursive CTE's
column, whose type is its anchor's. An unknown written there left a known type and a reason `{ "rule": "unknown" }`, as an
assignment did, and the IR listed nothing. It is now listed where it reaches, as an assigned unknown is. `Value.JoinConverted`
records what it converts.

A declared column of a body's own table (`CREATE TABLE #t`, a table variable) holds what its writes stored
([decision 0155](0155-a-declared-table-holds-what-its-writes-stored.md)), so a nullable one written only values never null
reads never null. Written an unknown, it stored its declaration, and read as nullable for the declaration alone: the unknown was
lost entirely, though the claim rested on it. It now stores the declaration with the unknown among its reasons to be null, so
such a field gives both reasons and the IR lists the unknown. A column declared `NOT NULL` still reads never null and counts
nothing. `Typer.AsStored` records it.

A test over every fixture and both corpora checks that each field whose claim rests on an unknown has one listed at its path,
naming every unknown its reasons name.

**Amended 26 Dec 2026.** In a document that combines two databases
([decision 0073](0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md)), an unknown of either is listed where the combined place still
rests on one. A value that is an object in one database and unknown in the other is unknown in the combined output, so an unknown inside that object has no
place left and isn't listed beside it. Where two of a union's objects share a path and only one has the unknown, only the combined type that takes that one lists
it. A column without a name is paired by order and may stand at another
position in the combined row, so its unknown is followed there (`IrCombination` keeps each position when it pairs two rows). Where none of the unknown's own types says at its place that it rests on one, the unknown is listed wherever the place is still there: a count one too high fails a
check, and one too low would pass it. `IrCombination` asks `IrUnknownPlaces.RestsOnUnknown`.
