# A `vector` parameter takes an array of its dimensions' reals, sent as JSON text

**Date:** 9 Dec 2026

**Amends** [decision 0184](0184-a-vector-is-json-text-holding-its-dimensions-reals.md), under which a procedure's parameter of
`vector(n)` stayed unknown.

**Decision.** A procedure's parameter, or a query file's, of `vector(n)` (1 to 1998 dimensions, base type `float32`) has the type
`json-text` whose `content` is the array 0184 gives a vector: exactly n items, each a non-null `number` of format `float` and
`sql` `real`. One fact is added for a parameter: each item has `min` and `max`, inclusive, of
±340282356779733623858607532500980858880 (2^128 - 2^103 - 2^75), from the type `real`. A result's items keep no range. An `OUTPUT` parameter's value is checked on its way back by the
parameter's type, range and all; that holds, since the server hands back only reals, whose text is within it. The IR's
version doesn't move: these are nodes and facets a 0.49 reader already reads.

- **The Zod module takes the value**, as it takes declared and inferred JSON
  ([decision 0143](0143-a-parameter-s-json-may-be-declared.md), [decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)):
  an array of exactly n numbers, each within the range, serialised with `JSON.stringify`. The parameters' exported type is
  `z.input`, the array.
- **A vector a result hands over is text.** The pinned driver receives a vector as the engine's text (0184), and the generated
  Zod checks that string. To send it back, a caller passes `JSON.parse` of it: the numbers it holds are reals, which the parameter
  takes unchanged
  (`MssqlFunctionTests.A_vector_a_result_hands_over_as_text_is_passed_back_with_json_parse`).
- **The mssql function sends the text as `sql.NVarChar(sql.MAX)`**, as it sends any JSON text. A shorter type won't do: a
  vector of 1998 items, each a number `JSON.stringify` writes at its longest, is 46,889 characters.
- **NULL is a parameter's**: the schema takes it unless a guard refuses it
  ([decision 0158](0158-a-parameter-a-guard-refuses-null-is-required.md)), and a parameter with a default may be left out.
- **A default isn't checked.** SQL Server creates `@p vector(3) = '[1,2]'` and fails only a call that leaves the parameter out
  (42204). The schema still lets the call leave it out, which only moves that failure to the server, as for any default
  haruspex doesn't read.
- **What stays unknown.** A table type's `vector` column (and a `json` one), since the IR's table type holds a scalar column
  only, though the server takes the column's rows as text with the same refusals (unknown until
  [decision 0196](0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md), which amends this record); `vector(n, float16)`, which needs
  `PREVIEW_FEATURES` (0184). No alias type of `vector` can be made (42212). A query file's `vector` parameter has a type but no
  SQL text the mssql function's `sp_executesql` could declare it with, so that function is refused (HAR5202), as before.

**What the claim rests on.** Observed on SQL Server 2025 RTM-CU10 at compatibility levels 160 and 170, alike, through mssql
12.7.14 over tedious 20.3.9 and written into the call itself (`VectorParameterObservationTests`):

- The server takes the text of a JSON array of exactly n numbers, with JSON's whitespace anywhere, and refuses text of other
  dimensions (42204, or 13671 for more than 1998 items), text that isn't JSON (13609; NaN and Infinity are among it), and
  JSON that isn't an array of numbers or holds `null`, a string, a boolean, an object or an array (13670). Sent as `nvarchar` or `varchar` of any length that holds it,
  `nchar`, `char`, `ntext` or `xml`, it is taken; `text`, `varbinary` and `float` are refused (206), and a declared length shorter
  than the text is 8016.
- It reads each number as the nearest double, then rounds that to the nearest `real`, ties to even. So it refuses a number
  exactly when its double, rounded to a `real`, is infinite (42241): 2^128 - 2^103 - 2^75, the greatest double below the midpoint
  between `real`'s largest and 2^128, is taken, and 2^128 - 2^103, the midpoint, is refused. More precision than a `real`'s is
  rounded, and a number too small for one is 0; neither is ever refused.
- The driver sends a JavaScript array or a Float32Array as no type at all: it refuses them itself (`EPARAM`). Only text reaches
  the server.
- The generated schema refuses exactly what the server refuses of `JSON.stringify`'s text, for every value tried: each edge of
  the range, `-0`, numbers too small for a `real`, the four refusals, a vector of 1998 of the longest numbers, and 400 numbers
  drawn with a fixed seed across every exponent and close to each edge
  (`The_generated_schema_refuses_exactly_what_the_server_refuses_of_the_text_json_stringify_writes`). The pinned Zod's
  `z.number()` refuses NaN and both infinities, which `JSON.stringify` would send as `null`
  (`ZodObservationTests`).

**Context.** Decision 0184 typed a vector read in a rowset, and left the parameter unknown, so a procedure that searches by a
vector took anything. No corpus haruspex measures uses the type. The coordinator approved this design on 9 Dec 2026, choosing the value over
the text and the range on parameters only.

**Alternatives.**
- *Take the text*, which a result hands over. A caller could pass a result's vector on unchanged, but the schema would have to
  parse text exactly as the server does, and refusing text the server takes breaks the rule that a check refuses only what the
  server refuses. The value is what 0143's functions take, and the text `JSON.stringify` writes is always one the server reads.
- *No range on the items*, as a `real` parameter has none: a number past it would fail at the server with 42241. The range is
  exact and cheap, so the schema says it, and the caller learns before any connection.
- *The range on a result's items too.* True, but it changes 0184's result claims for no caller's gain: a vector the server hands
  over is already within it.
- *Typing a table type's `vector` column.* It needs the IR's table type to hold JSON text, which is a change of its own, with
  `json` columns.

**Reason.** The parameter now says exactly what the server takes, with nodes every emitter and reader already handles, and the
generated function sends only text the server reads as the caller's numbers, rounded to `real`.

**At levels 100 to 120**, which refuse an item past `real`'s greatest, the bound is that where the level is known: [decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md).

**In the code:** `Typer.VectorParameterShape` and `SqlTypes.ToParameterShape` in the inference; `TableTypes.Rows` for the
table type's reason; `ParameterLowering.SentVector` in the Zod emitter; `DriverTypes` in the mssql emitter, unchanged.
