# A `vector` is JSON text holding its dimensions' reals, and `AI_GENERATE_CHUNKS`' columns are never NULL

**Date:** 8 Dec 2026

**Decision.** A value of SQL Server 2025's `vector(n)` is typed with the IR's existing nodes. In a rowset it is `json-text` whose
`content` is an `array` of exactly n items (`minItems` and `maxItems` n), each a non-null `number` of format `float` and `sql`
`real`. Inside `FOR JSON` and the JSON constructors it is that array, live. n is the declared type's: the column's, the
variable's, the conversion's target, or a vector function's argument's, never what a value's text holds. A procedure's parameter
of the type takes the same array, sent as its text
([decision 0188](0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md), which amends this record; it stayed unknown
here). The IR's version doesn't move, since no document holds anything a 0.49 reader doesn't
read.

**What the claim rests on.** A client receives the type that it negotiates. The server sends a vector as text, `varchar(max)` in
a UTF-8 binary collation, to a client that doesn't negotiate TDS's vector feature, and as a native vector to one that does.
The mssql driver the emit-check package pins, mssql 12.7.14 over tedious 20.3.9, sends only the FedAuth and UTF-8 feature
extensions at login. It has no vector type and no option that would ask for one, so it receives text and hands it over as a
string (observed: `A_vector_reaches_the_driver_as_json_text_of_its_dimensions_finite_reals_and_nests_as_an_array`). That text is
a JSON array in the engine's own form, `[1.0000000e+000,2.5000000e+000]`: exactly n numbers, since the server refuses text of
other dimensions (42204). Each number is finite and within `real`'s range, since the server stores items as `float32` and
refuses NaN, Infinity, `null`, a string, an object, `[]` and a number past that range (13609, 13670, 42241). `FOR JSON`,
`JSON_OBJECT` and `JSON_ARRAY` nest the array as JSON, and so do `CASE`, `COALESCE`, `ISNULL`, `IIF`, a set operation and a table
variable over vectors. Microsoft.Data.SqlClient 7.1, which the differential tests run on, negotiates the feature, and is told
`vector(n)` where the mssql driver is told text. A driver that negotiates it would receive something else, so the claim is
the pinned driver's, and a later driver that negotiates vectors needs the observation again.

*Conversions.* `CAST`, `CONVERT` and their `TRY_` forms to `vector(n)` take text, `json` and a vector of n. Text that isn't a
vector of n is an error under `CAST` and `CONVERT`, with the caller's options off too, and NULL under the `TRY_` forms (rule
`failed-conversion`). A number past `real`'s range, and a vector of other dimensions, are errors under every form. A vector
converts to text, too long for the string an error under `CAST` and NULL under `TRY_CAST`, and to `json`, which writes each item as a decimal of 10 places: an item past that range is an error by default, and is
left out with the caller's `ANSI_WARNINGS` and `ARITHABORT` off, so there the array holds at most n. Nothing else
converts either way (529). `vector(n, float16)` needs `PREVIEW_FEATURES` on RTM-CU10 and stays unknown.

*`AI_GENERATE_CHUNKS`' columns are claimed never NULL*, though SQL Server's `sp_describe_first_result_set` says each may be.
The describe says what the column's type allows, not what the function writes: a NULL or empty source gives no rows, and every
other case observed, a source of spaces, one shorter than a chunk, a chunk of one character, surrogate pairs, each overlap from
none to 50 per cent, the most, and `ENABLE_CHUNK_SET_ID = 1`, gives a value in every column of every row
(`Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source`). The coordinator set
that condition on 8 Dec 2026: every one of those cases observed, or the column nullable.

**Context.** FN5 typed the vector functions, and `VECTOR_NORMALIZE` gives a vector, so a vector needed a shape. No corpus
haruspex measures uses the type. The coordinator approved this shape on 8 Dec 2026, on the condition that the driver's
negotiation was observed first.

**Alternatives.**
- *A node of its own*, `{ "kind": "vector", "dimensions", "base", "sql" }`, labelling a document 0.50. It would say "vector"
  where this says "an array of reals", and it would keep the base type. But each emitter would write the same thing underneath:
  a string holding a JSON array in a rowset, and the array in JSON. Every reader, the schema, `IrFit`, `IrCombination` and
  `explain` would need a new case, and the version would move beside another in progress, all for a type no corpus uses yet.
  A later node can replace this shape at a minor version, since it would only add.
- *Leave vectors unknown*, as before. `VECTOR_NORMALIZE` would stay unknown too, though everything about its value is known.

**Reason.** The shape says exactly what the pinned driver hands over and what `FOR JSON` writes, with nodes every emitter and
reader already handles. It needs no new version.

**See also:** inference's [README](../../src/Haruspex.SqlServer.Inference/README.md), "Vectors"; `Typer.Vectors.cs`.
