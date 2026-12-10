# A declared number a read changes is warned of

**Date:** 10 Dec 2026

**Extends** [decision 0183](0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md), which warns where a declared
parameter's schema allows a value a read certain to run fails on. A read may instead change the value and go on.

**Decision.** Where a procedure's parameter is declared to hold JSON of a schema, and the schema allows a number that an
`OPENJSON … WITH` column certain to run can't hold, haruspex gives HAR2108, a warning that names such a number and what the column
makes of it. The declaration still wins: the generated types and the IR are as they were. As with HAR2107, the warning is never
wrong, so it is given only with a number that proves it, and silence says nothing.

1. **What the server does.** Observed on SQL Server 2025 RTM-CU10, at compatibility levels 160 and 170 alike, under each of the
   eight combinations of `ANSI_WARNINGS`, `ARITHABORT` and `NUMERIC_ROUNDABORT` (`DeclaredRoundingObservationTests`; the table
   below):
   - a `decimal` or `numeric` column rounds a digit past its scale, half away from zero, with no error: `1.005` is 1.01 at
     `decimal(9,2)`, `1.5` is 2 and `-2.5` is -3 at `decimal(38,0)`. With `NUMERIC_ROUNDABORT` on, the read fails instead (8115)
     where `ANSI_WARNINGS` or `ARITHABORT` is on, and gives NULL, or a value read before (0183's known behaviour), where both are
     off;
   - `money` and `smallmoney` round to four places, half away from zero, whatever the options: `1.00005` is 1.0001;
   - `real` rounds to the nearest single: `0.1` is 0.10000000149011612, and `16777217` (2^24 + 1) is 16777216;
   - `float` holds the double whose shortest text it reads: 8,998 doubles (random bit patterns, subnormal ones among them,
     random values and short decimals), read back bit for bit through `WITH` and through `CAST`;
   - a whole number past 2^53 at `decimal(38,0)` or `bigint` is held exactly as its text writes it, and the integer types refuse
     a fraction (HAR2107 already).

   So, whatever the session, a number with a digit past a decimal's or money's scale, or a double a single can't hold at `real`,
   is never what the read gives: the column's type can't hold it. The warning rests on no session.
2. **What is counted.** Three changes, at a `WITH` column certain to run, which the tree of 0183 records (`Node.Converts`):
   a digit past a `decimal`'s or `numeric`'s scale; a digit past the fourth place at `money` or `smallmoney`; and a number a
   `real` can't hold.
3. **The number.** A plain decimal of at most 15 significant digits, at least 1e-6 from 0 and below 1e21, so that
   `JSON.stringify` writes exactly that text for the double it reads as: two such decimals are never the same double. One with an
   exponent is HAR2107's, as the column fails on its text. The numbers tried, in order, at scale *s*: one and zero with a 5 in the place
   after the scale, and their negatives (`1.005`, `0.005` at scale 2); from scale 6, 1e-6 with that 5 added; each declared bound
   where it has a digit past the scale, and each moved inward by a 5 in the place after its own places and the scale (`minimum: 10` gives
   `10.005`); and each number the declaration lists there. At `real`: 0.1, 16777217, their negatives, each bound, each moved inward
   by 0.1, and each listed number. One that rounds past the column's range is HAR2107's overflow, and isn't tried. The value
   around the number is built as HAR2107's is, and the schema is asked as before (0183's rule 4): a yes is needed.
4. **The message** says what the column makes of the number, rounded half away from zero as observed (`which rounds 1.005 there
   to 1.01 without an error`), and at a decimal that `NUMERIC_ROUNDABORT` makes it fail or read NULL instead.
5. **The remedies, in order.** At a decimal, read the path at a scale that holds every number declared there, and at scale 0
   declare `"integer"`, which the generated function checks (0190); at `money`, read it as a decimal of such a scale. Where a
   number there has no `minimum` or no `maximum`, no scale holds every number declared, so the message asks for both first. Then
   `"multipleOf"` of the column's step (0.01 at scale 2, 0.0001 at money) also ends the warning, as the declaration's contract with
   the procedure's callers, but the generated function doesn't check `multipleOf` yet (0189), so a caller that breaks the
   declaration is still rounded, and the message says so. At `real`, read it as `float`, which holds every number a caller sends, or
   declare `"integer"` with `minimum` and `maximum` within ±16777216, both of which the generated function checks (0189, 0190).
6. **The declaration's own check learns `multipleOf`.** `DeclaredSchemaCheck` answered can't say on `multipleOf`, so any step
   would have silenced the warning, a step too fine for the column too (`multipleOf: 0.001` at `decimal(9,2)`). It now checks it
   as draft 2020-12 defines it, the value divided by the step being an integer, exactly on the values the texts write
   (`JsonNumber.IsMultipleOf`): 0.07 is a multiple of 0.01, and 0.30000000000000004 isn't one of 0.1. A step that isn't above 0
   isn't a schema, and exponents more than 4,096 apart would need numbers of that many digits; each is can't say
   (`DeclaredSchemaCheckTests.A_multiple_is_checked_exactly_on_the_values_its_texts_write`). HAR2107 asks the same check, so a
   declared step that allows a value a column fails on is now warned of there too (256 at `tinyint` under `multipleOf: 2`),
   where it was silent.
7. **What is left silent.**
   - `float`, which holds every number a caller sends (rule 1).
   - A whole number past 2^53 at `decimal(p,0)` or `bigint`: the column holds the text's value. `JSON.stringify(2 ** 60)` writes
     1152921504606847000, which the column holds, and which reads back as the same double.
   - `CAST`, `CONVERT` and `TRY_CAST` of `JSON_VALUE`, and assignment of it to a typed variable, round exactly as a `WITH` column
     does (observed), but the tree records only `WITH` columns, as for HAR2107. `JSON_VALUE … RETURNING` is refused by the server
     (102) at both levels, so it reads nothing.
   - A number the declaration allows only where none of the numbers tried is one: a `multipleOf` of 0.007 at scale 2, or a range
     between the numbers tried. Silence says nothing.
   - A `WITH` column the query never uses still rounds, so the warning describes the read, not a use of the number.
   - A read not certain to run, a function's parameter, and the cases 0183 leaves silent.

| Read of a JSON number into | Default options | `NUMERIC_ROUNDABORT` on |
|---|---|---|
| `decimal(p,s)`, `numeric(p,s)`, past the scale | rounded, half away from zero | 8115; NULL or a value read before with both other options off; `TRY_CAST` NULL |
| `money`, `smallmoney`, past four places | rounded, half away from zero | the same |
| `real` | the nearest single | the same |
| `float` | held | held |
| an integer type, a fraction | 245 (8114 at `bigint`), HAR2107 | the same |
| any exact numeric, an exponent | 8114 (235 `money`, 293 `smallmoney`), HAR2107 | the same |

**Consequences.** HAR2108 is given where a declaration allows a number a read changes. The fixture `tests/fixtures/scales` gains
`yard.count_axles` (a `decimal(5,0)` column under a number from 1 to 99999: 1.5 is 2) and `yard.price_ticket` (a `decimal(9,2)`
column under `multipleOf: 0.01` within its range: silent), and HAR2108 on `yard.charge_fee`, `yard.read_gauge` and
`yard.weigh_load`; `tests/fixtures/waybills` gains it on `ship.price_parcel`, `ship.register_parcel` and `ship.weigh`.
`DeclaredRoundingObservationTests` sends each number named to its procedure under all eight sessions and holds that the column
never gives it, and gives the number the message says under the default options; and that a number the remedy allows is held
under all eight. No corpus declares a parameter's JSON, so no corpus gains a warning.

**Alternatives.**
- *Widen HAR2107.* HAR2107 says the call fails, and its remedies are ranges. Here the call goes on with another number, with
  remedies of another kind, so a code of its own keeps the two apart in the output and on their pages.
- *Warn only under a session that leaves `NUMERIC_ROUNDABORT` off.* Under every session the read doesn't give the number sent, so
  no session is needed, and the message names both outcomes.
- *`multipleOf` as the first remedy.* The generated function doesn't check it, so it ends the warning without stopping a caller
  that breaks it. It comes after the remedies that are checked.
- *Check `multipleOf` in the generated function now.* It needs a step in the IR, which this change doesn't make. The maintainer's
  worklist holds it as a slice of its own.
- *Warn at `float`.* It holds every double a caller sends, so there is no number to name.

**Found in passing.** The `json` type changes numbers at the call, before any read: a number written with an exponent is written
out to ten places (`1e-11` is 0.0000000000, `5e-324` too), a plain number of more than 38 digits is cut to ten places or
refused (1007), and `1e37`, `9.99e37` and `1e300` are refused. Which numbers the type keeps wasn't worked out here. The
maintainer's worklist holds it as a slice of its own.

**In the code:** `ParameterReads.Changes.cs` (`Search.Changed`, `Search.Rounded`, `Search.Singles`, `Search.Changing`), called
from `ParameterReads.Refusals.cs`; `InferenceCodes.DeclaredJsonChanged`; `JsonNumber.IsMultipleOf` and `DeclaredSchemaCheck` in
the config reader.
