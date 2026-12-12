# A level that isn't known gives no claim that is wrong at a supported one

**Date:** 12 Dec 2026

**Decision.** Where SQL Server gives another answer at another compatibility level, rather than refusing the construct, a
database whose level isn't known gets only what holds at every level the server supports, 100 to 170: a type all of them give, a
null reason if any of them may give NULL, or else an unknown whose reason says what each level does and that the level would
settle it. Where the level is known, the claim is that level's. [Decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)
covers only a construct some levels lack, which is typed where the level isn't known.

**What it rests on.**
- **JSON converted with a style to its own type**, `CONVERT(nvarchar(max), (SELECT … FOR JSON PATH), 0)`: JSON below 130, where
  the server ignores the style, and text from 130
  (`Json_converted_with_a_style_to_its_own_type_is_json_below_level_130_and_text_from_it`). Its text is the same at every level, so
  it is typed where only that is read: directly a column of rows, under `json_query`, or assigned
  (`Json_converted_with_a_style_is_the_same_text_at_every_level_where_only_its_text_is_read`).
- **`SIGN` of a `decimal(38,38)`**: never NULL from 130, and below it rounded to a place fewer first, which NUMERIC_ROUNDABORT on
  makes an error or NULL (`Sign_of_a_decimal_of_38_places_rounds_it_below_level_130`). So it has `precision-loss` where the level
  isn't known, and the caller's declared session removes it as it does anywhere. It isn't `arithmetic-overflow`, though the error
  is the same 8115: only NUMERIC_ROUNDABORT brings it, as the sign of 0.5 shows:

  | NUMERIC_ROUNDABORT | ANSI_WARNINGS | ARITHABORT | 100 to 120 | 130 to 170 |
  |---|---|---|---|---|
  | off | on | on | 1 | 1 |
  | off | on | off | 1 | 1 |
  | off | off | on | 1 | 1 |
  | off | off | off | 1 | 1 |
  | on | on | on | 8115 | 1 |
  | on | on | off | 8115 | 1 |
  | on | off | on | 8115 | 1 |
  | on | off | off | NULL | 1 |

- **A `CASE` over JSON on `IS NOT NULL`**, which below 160 the server may fold and nest as JSON
  (`A_column_proved_not_null_is_folded_in_is_not_null_at_levels_130_to_150_under_recompile_and_then_nests_as_json_outside_for_json`,
  [decision 0088](0088-a-type-that-depends-on-folding-is-typed-where-the-server-never-folds.md)), already followed this rule.

**Context.** A folder of scripts records no level, and a project may give none. The rules were observed at level 170, most of them
at 130 and above, and nothing said what a rule observed only there claims of a database at 120. The tests
that observe these rules, run again at each level, showed the claims that are wrong below 130. The coordinator approved the rule on
12 Dec 2026.

**Alternatives.**
- *Take the server's newest level where none is known.* Most databases on SQL Server 2025 may be at it, but one restored from
  an older server keeps its own, and its owner would be told a type the database doesn't give.
- *Support only levels from 130.* The server runs a database at 100, so haruspex would be wrong about one it reads without
  saying so.
- *Unknown wherever a level differs, even where it is known.* It gives up a claim that is right for the databases that record
  their level.

**Reason.** A function the level lacks is an error, so no result comes back to break the claim made of it. An answer that differs
by level does come back, and a claim that holds at only some of the levels is then wrong without a sign of it.

**See also:** the Inference README, "Conversions: `CAST`, `CONVERT`, assignments and arguments" and "What the server folds".
