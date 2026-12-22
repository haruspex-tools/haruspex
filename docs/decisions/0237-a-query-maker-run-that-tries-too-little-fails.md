# A query maker run that tries too little fails

**Date:** 22 Dec 2026

**Decision.** The [query maker](../../tests/Haruspex.DifferentialTests/QueryMaker/README.md) is haruspex's fuzzer: it makes schemas,
data and procedures from a seed, and holds what haruspex claims of each to what SQL Server does. A run fails on a broken claim, and
also when it tried too little for finding nothing to mean anything ([`RunTotals`](../../tests/Haruspex.DifferentialTests/QueryMaker/RunTotals.cs)):

| Over the run | Held to | Measured |
|---|---|---|
| Procedures meant to be created that the server creates | at least 95% | 99.2% to 100% |
| Procedures whose results are listed and whose every column is typed | at least 55% | 62.7% to 72.7% |
| Procedures the server refuses, of all | 4% to 20% | 6.5% to 15.3% |
| Calls that succeed, and so are validated | at least 90% | 96.1% to 99.5% |
| Kinds of claim checked at least once | all 19 of `RunTotals.Kinds` | all, in every batch but one, which had no JSON tuple |

The shares are held in a run of 200 procedures or more, and the kinds in one of 1,000 or more. The measures are of 15 batches on
22 Dec 2026: 12 of 150 procedures and 3 of 200. A floor is lowered only with its reason here.

**Context.** The first query maker's aggregates sat behind a condition that was never true. Its batches found nothing, and counted a
query of one group for every procedure meant to hold one, so nothing showed that no aggregate had been tried. A generator can fall
silent in other ways: a change to it that the server refuses, or a change to haruspex that turns a common form unknown, leaves
fewer claims to break, and the run is greener for it.

**Why these floors.** Each lies below what a run of 200 gives by chance, so a run fails for a change and not for its seed. They are shares and
kinds rather than counts, since how many procedures a run holds depends on its time and its machine. `minimum length` is
checked too rarely to require: 2 of the 12 batches of 150 held one.

**What else was decided.**

- **The fuzzer extends the query maker** instead of starting again: its generator, its shrinker and its validator were already held to
  the server. No fuzzing package is added, since each would generate text or trees of its own, with no types to build them by.
- **A wrong claim not yet fixed is kept as an open case**, which the suite replays, so that a run fails only on a new one. Matching is
  by the claim and the shrunk procedure's shape, since two causes can break one claim. A case haruspex no longer
  gets wrong fails the suite until it is marked fixed.
- **A procedure haruspex types and the server refuses is counted, not failed**, until haruspex refuses expressions as SQL Server does.
- **The functions it calls are listed by hand** from Microsoft's reference, and not taken from haruspex's catalogue, which would then be
  tested against itself. A test holds the list to [what haruspex models](../coverage.md).

**What it doesn't try.** Temporary tables, table variables and variables given a value in the body; isolation levels, locking hints and
existence guards; `FOR SYSTEM_TIME` and `TABLESAMPLE`; views, functions, triggers and calls from one procedure to another; dynamic SQL; the types
with no family (`xml`, `sql_variant`, `vector`, the CLR types); and compatibility levels below the newest. A clean run says nothing of those.
