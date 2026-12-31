# A construct a compatibility level refuses is unknown at a level known to refuse it

**Date:** 18 Dec 2026

**Decision.** [Decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)'s rule
now covers every construct SQL Server 2025 refuses below some compatibility level, not only the functions it was first applied to.
Where the level is known, from the project or from the config file's `compatibilityLevel`
([decision 0200](0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md)), and is below the construct's, the
construct is unknown (`unsupported-source`). Where the level isn't known, it is typed as at a level that has it, as before.
A name in the table as not found (208) is the project's own function's below its level, where the project has one: [decision 0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)
says how such a call is read.

| Least level | Construct | Below it |
|---|---|---|
| 110 | `TRY_CONVERT` | refused (195) |
| 110 | `PERCENTILE_CONT`, `PERCENTILE_DISC`, `APPROX_PERCENTILE_CONT`, `APPROX_PERCENTILE_DISC` | refused (10762) |
| 110 | `WITHIN GROUP` in `STRING_AGG` | refused (102) |
| 110 | a graph path aggregate, `... WITHIN GROUP (GRAPH PATH)` | refused (102; `LAST_VALUE` 10753) |
| 130 | `OPENJSON` | not found (208) |
| 130 | `OPENJSON ... WITH` | refused (319, or 102 where a column has a path) |
| 130 | `STRING_SPLIT` | not found (208) |
| 160 | `GENERATE_SERIES` | not found (208) |
| 160 | `OVER w`, a window the query's `WINDOW` clause names | refused (102) |
| 160 | `LEADING`, `TRAILING` or `BOTH` in `TRIM` | refused (102) |
| 170 | `REGEXP_MATCHES`, `REGEXP_SPLIT_TO_TABLE` | not found (208) |
| 170 | `AI_GENERATE_CHUNKS` | refused (102) |

1. **The reason says what the server does.** A construct the server refuses as it compiles the statement: "`TRY_CONVERT` needs
   compatibility level 110; at the project's, 100, SQL Server refuses it (195), so a procedure, view or function that holds it
   cannot be created." A name it doesn't find until the statement runs (208): "... SQL Server doesn't find it (208): the call
   fails when it runs, and a view or inline function that reads it cannot be created." A procedure that reads such a name is
   created, so its reason doesn't say otherwise. The wording follows the reasons for a module the server refuses for a repeated
   CTE name. The reasons `STRING_SPLIT`, the two regular-expression tables and `AI_GENERATE_CHUNKS` gave before gain the clause
   after the error, and `AI_GENERATE_CHUNKS` says "refuses it" where it said "doesn't parse it".
2. **One table.** Each function's row in the function table, and each clause of a call, holds the least level that has it, and
   the one path every call is typed by checks both; the rowset readers, `OVER w` and the graph path aggregates read the same
   values. So the differential test can check every entry at every level, and a new entry with no sample fails it.
3. **A vector parameter's items, at a level known to be 100, 110 or 120**, are bounded by `real`'s greatest,
   340282346638528859811704183484516925440 (2^128 - 2^104), inclusive. These levels refuse an item whose double is past it (42241),
   where 130 and above round any number up to 2^128 - 2^103 - 2^75 to it
   ([decision 0188](0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md)). Elsewhere the bound stays 0188's, the level
   not known included: a number between the two then passes the check and is refused by the server at a lower level, an error and
   never a wrong value, and a check that refused it would refuse a number every level from 130 takes. A table type's `vector`
   column takes the same bound.
4. **Left out.** `REGEXP_LIKE` (refused below 170, 195) and a `WINDOW` clause that no `OVER` names (refused below 160, 102) are
   refused at `CREATE` too, but nothing is typed from either, so no claim is withdrawn by making a call unknown. What would answer
   them is a warning at the procedure, view or function the server refuses to create, a refusal of the statement rather than of a
   value, as [HAR2109](../diagnostics/HAR2109.md) gives for the refusals
   [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) lists.
   [Decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) now gives it, for these and
   every other construct the table says the level refuses at `CREATE`; and it makes a view or inline function over a rowset the
   level doesn't find unknown and warned of, and ends a call at the statement that holds one.
5. **A column SQL Server can't find.** The same table decides what HAR2110 says at a declared level
   ([decision 0230](0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md)). A rowset function the
   level doesn't find (208) is taken for an object that isn't there: met before the column, it defers the statement, so the
   procedure is created and its call fails; met after it, the column's 207 refuses the procedure at CREATE. The order isn't
   modelled, so the warning says both. A construct the level refuses with an error of its own refuses the module for itself, and
   the column's 207 never comes, so the warning says nothing there; `REGEXP_LIKE` below 170 and a `WINDOW` clause no `OVER`
   names below 160 count, though they type nothing. Observed by
   `A_column_the_server_cant_find_is_refused_at_create_unless_a_construct_the_level_lacks_comes_first_or_refuses_the_module`.

**What it rests on.** Observed on SQL Server 2025 RTM-CU10.
- **A sweep of 476 constructs at each level from 100 to 170**: every call of the catalogue sweep, and 74 statements written by hand
  (the rowsets, `WINDOW`, `TRIM` with a side, `REGEXP_LIKE`, `IS [NOT] DISTINCT FROM`, `WITHIN GROUP` in its forms, graph `MATCH`
  and its aggregates, `json` and `vector` variables, `FOR JSON`, `FOR XML`, `PIVOT`, `MERGE ... OUTPUT`, sequences, `OFFSET`,
  `GROUPING SETS` and others), each made a procedure and run. The constructs in the table are the ones that differ from 170, and
  nothing else does. The sweep was a one-off; the table is kept by the test below.
- **`Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it`** makes a procedure, a view and an inline
  function of a sample of each entry, and runs the procedure, at each level: from the entry's level all four are taken, and below
  it the server gives the entry's error where the table says it does. An inline function over a shortest path is refused at every
  level (13955, [decision 0191](0191-a-shortest-path-s-aggregate-is-the-ordinary-aggregate-over-at-least-one-step.md)).
- **The vector parameter tests at every level from 100**
  (`A_vector_parameter_takes_the_text_of_its_dimensions_numbers_rounding_each_to_a_real_and_refuses_the_rest` and the others of
  `VectorParameterObservationTests`): `real`'s greatest and the text of a number whose double is it are taken at every level; the
  next double up, and 2^128 - 2^103 - 2^75, are refused below 130 and taken from it. The schema generated at each level refuses
  exactly what the server refuses there. A literal in `EXEC`, `sp_executesql` with `nvarchar` and `varchar`, `CAST`, `TRY_CAST`
  and an `INSERT` agree.
- **Small numbers.** At 100 to 120 `real`'s least above 0, 1.4e-45, becomes 0, and so does the least double above half of it;
  from 130 both are kept. No claim rests on it: a vector's item is bounded only by its magnitude from above, and nothing says
  that an item sent other than 0 arrives other than 0.
- **CLR functions at each level from 100 to 160**, which decision 0200 recorded as observed below 170 only at 130: the four
  classes that use a CLR room were run with each room's database set to the level after its assembly is made, once, by a change to
  the test fixture that isn't kept. No claim is wrong at any level. In that run every failure was in a test's setup:
  `GENERATE_SERIES` below 160, which makes the rows of the tests of values the server may compute again and of one CLR function
  test, and `OPENJSON` below 130 in three tests of CLR JSON. With the rows made another way, each class run alone, the CLR function
  tests all pass at every level, and so do the tests of values the server may compute again but two, at 100 to 140. Those two
  expect a NULL through a filter from a T-SQL scalar function that returns a marked CLR function's value, and below 150, the level
  from which the server inlines such a function, none came: the call is made once, as with `INLINE = OFF`. At every level
  haruspex marks the value as one the server may compute again, so it claims only that the value may be NULL, which holds; below
  150 that is looser than it needs to be. With the JSON read by `JSON_VALUE` in place of `OPENJSON`, the CLR JSON tests pass at every
  level, and below 130 the CLR JSON text is 170's in every row but the `OPENJSON` ones.

**How a level is observed.** A batch that changes the level goes on compiling at the old one, and so does dynamic SQL inside it:
the first sweep, set and run in one batch, saw no difference at any level. Every test here sets the level in a batch of its own,
and runs what it observes after it.

**What it changes.** Nothing where the level isn't known, and nothing at a construct's level or above. Read at each declared
level, the two vendored corpora and the harvest change only at 100 to 120, in two databases: WideWorldImporters gains an unknown
`OPENJSON ... WITH`, and one from `TRY_CONVERT` at 100; the harvest's Bitwarden gains one from `OPENJSON ... WITH`, and six
from `TRY_CONVERT` at 100. Two harvest databases record a level of their own, 130, and don't change. No fixture has a lower level and any of these
constructs.

**Context.** Decision 0067 made `STRING_SPLIT` unknown at a level known to lack it, and the regular-expression tables and
`AI_GENERATE_CHUNKS` followed, each with a check of its own. Once a folder could declare its level, every other construct a lower
level refuses was typed there as if the database had it: a claim about a statement that never runs.

**Alternatives.**
- *Unknown wherever the level isn't known.* Decision 0067's reason holds for every entry: below its level the construct is an
  error, never other columns or values, so wherever a result comes back it is the one typed. The one exception is a name not found
  (208) that a function of the project's has too ([decision 0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)).
- *Make the whole procedure unknown where it holds a construct its level refuses.* Truer of the constructs refused at `CREATE`,
  but it is a refusal of the statement, which belongs with the warning at a module the server refuses; the unknown call is what
  haruspex can say of a value now.
- *Keep the check of each function where its rowset is read*, as the first three were. Each new construct would add one, and no
  test could ask of them all whether the server agrees.
- *Keep the test hook that sets a CLR room's level.* It would change the fixture every CLR test shares, for a check made once.

**Reason.** The project's level is a fact about the database, and a construct the level refuses is a statement that never
returns a result, so the claims typed from it describe nothing. Taking them away only where the level is known keeps decision
0067's balance, and one table, checked against the server at every level, keeps the claims and their reasons together.

**In the code:** `LevelNeeded`, `FunctionTyping.Needs`, `CallClauses.Entry.Needs` and `Typer.LevelTable` in the inference;
`Typer.Function`, `Typer.LackingRows`, `Typer.Window` and `Typer.PathAggregate` read them; `Typer.VectorParameterShape` for the vector bound; `Typer.RefusedAtCreate` and
`Typer.NotFoundAt` for HAR2110.
