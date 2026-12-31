# A query maker run that tries too little fails

**Date:** 22 Dec 2026

**Decision.** The [query maker](../../tests/Haruspex.DifferentialTests/QueryMaker/README.md) is haruspex's fuzzer: it makes schemas,
data and procedures from a seed, and holds what haruspex claims of each to what SQL Server does. A run fails on a broken claim, and
also when it tried too little for finding nothing to mean anything ([`RunTotals`](../../tests/Haruspex.DifferentialTests/QueryMaker/RunTotals.cs)):

| Over the run | Held to | Measured |
|---|---|---|
| Procedures meant to be created that the server creates | at least 95% | 100% |
| Procedures whose results are listed and whose every column is typed | at least 55% | 61.5% to 74.0% |
| Procedures the server refuses, of all | 4% to 20% | 3.5% to 13.5% |
| Calls that succeed, and so are validated | at least 90% | 93.8% to 100% |
| Kinds of claim checked at least once | all 19 of `RunTotals.Kinds` | all, in every batch but one, which had no JSON record |

The shares are held in a run of 200 procedures or more, but for the share the server refuses, which is held with the kinds in one of 1,000 or more. The measures are of 15 batches of 200 procedures
each, taken on 31 Dec 2026, after the maker learned to write calls, sets inside sets, set operations of three queries and values drawn by chance. The
floors are those set on 22 Dec 2026, which the first measures gave. A floor is lowered only with its reason here.

**Context.** The first query maker's aggregates sat behind a condition that was never true. Its batches found nothing, and counted a
query of one group for every procedure meant to hold one, so nothing showed that no aggregate had been tried. A generator can fall
silent in other ways: a change to it that the server refuses, or a change to haruspex that turns a common form unknown, leaves
fewer claims to break, and the run is greener for it.

**Why these floors.** Each lies below what a run gives by chance, so a run fails for a change and not for its seed. One batch of 200 had 3.5% of its
procedures refused, under the floor of 4%, so that share is held in longer runs only: over the 3,000 it was 9.4%. They are shares and
kinds rather than counts, since how many procedures a run holds depends on its time and its machine. `minimum length` is
checked too rarely to require: 7 of the 15 batches held one.

**What else was decided.**

- **The fuzzer extends the query maker** instead of starting again: its generator, its shrinker and its validator were already held to
  the server. No fuzzing package is added, since each would generate text or trees of its own, with no types to build them by.
- **A wrong claim not yet fixed is kept as an open case**, which the suite replays, so that a run fails only on a new one. Matching is
  by the claim and the shrunk procedure's shape, since two causes can break one claim. A case haruspex no longer
  gets wrong fails the suite until it is marked fixed.
- **A procedure haruspex types and the server refuses is counted, not failed**, until haruspex refuses expressions as SQL Server does.
- **The functions it calls are listed by hand** from Microsoft's reference, and not taken from haruspex's catalogue, which would then be
  tested against itself. A test holds the list to [what haruspex models](../coverage.md).

**What it doesn't try.** Temporary tables and table variables but for one that `INSERT … EXEC` fills; variables given a value in the body; isolation levels, locking hints and
existence guards; `FOR SYSTEM_TIME` and `TABLESAMPLE`; views, functions and triggers; a call inside a called
procedure or a string; dynamic SQL built from a value; the types
with no family (`xml`, `sql_variant`, `vector`, the CLR types); and compatibility levels below the newest. A clean run says nothing of those.

**What it tries too seldom.** Wrong claims were put into haruspex on purpose, to see which a run finds. These forms can be written, but so
rarely in a way that matters that the wrong claim was never found, so a clean run says next to nothing of them either:

- a `CONVERT` whose style may be NULL, a `FULL JOIN` of two sources of one row each, and `COALESCE` of a `datetimeoffset` and a `date`: the
  wrong claim changed nothing said of 2,000 procedures;
- `NOT` of a comparison that may be UNKNOWN, `LAG` in a branch that proves its column, and `GROUP BY ALL` under a `WHERE` that empties a
  group: it changed what was said of one to four of the 2,000;
- a lookup by the key of a filtered unique index without the index's filter, where two rows share the key: most schemas have no such index;
- `APPROX_PERCENTILE_DISC` over a grouped column under subtotals, where `HAVING` compares that column with a value: `HAVING` mostly tests a
  key for NULL alone.
