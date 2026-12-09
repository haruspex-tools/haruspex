# A graph id is JSON text holding its object, and unknown in `json_object` and `json_array`

**Date:** 9 Dec 2026

**Decision.** A node or edge table's `$node_id`, `$edge_id`, `$from_id` and `$to_id`, and what `NODE_ID_FROM_PARTS` and
`EDGE_ID_FROM_PARTS` give, are typed with the IR's existing nodes. In a rowset an id is `json-text` whose `content` is an object of
four keys, in this order, each always there and never null: `type`, a string of the one value `node` or `edge`; `schema` and
`table`, strings of at most 128 UTF-16 code units; `id`, a `number` of format `int64` and `sql` `bigint`, as a bigint column is
in `FOR JSON`. Inside `FOR JSON` it is that object. Inside `json_object` and `json_array` it is unknown. Any other expression
over an id is unknown unless its rule was observed over one. The IR's version doesn't move.

**What the claim rests on.** All four pseudo-columns are `nvarchar(1000)` in the database's collation, at every compatibility
level from 100 to 170 (`An_id_is_nvarchar_1000_in_the_databases_collation_at_every_compatibility_level`). Their text is always
`{"type":…,"schema":…,"table":…,"id":…}`, its keys in that order, the names JSON-escaped (a quote as `\"`, a control character as
`\u0001`) and as they are now, after any `sp_rename`, and the id a bigint written in full, past 2^53 too
(`An_id_reaches_the_driver_as_json_text_holding_its_object_and_for_json_nests_the_object`, which calls the pinned mssql driver and
checks the generated Zod; `An_ids_names_follow_sp_rename`; `An_ids_bigint_is_written_in_full_past_two_to_the_fifty_third`). A
name is a `sysname`, so it is at most 128 characters once its escapes are decoded: the driver test's table is named by 128, a
quote and a control character among them. An id longer than 1000 characters, which only names of many control characters reach,
is never cut short: the server ends the batch instead, and no value arrives
(`An_id_longer_than_1000_characters_ends_the_batch_with_no_value`). `$from_id` and `$to_id` always hold a node's id; an edge's is
refused there (515).

*Nulls.* `$node_id` and `$edge_id` are never NULL in a row of their table. `$from_id` and `$to_id` are NULL once the node table
they point at is dropped, so they are as nullable as a column (`An_edges_from_and_to_id_are_null_once_its_node_table_is_dropped`).
On the optional side of an outer join any of them is NULL where nothing matches, though `sp_describe_first_result_set` and the
driver's metadata both call the column NOT NULL
(`An_id_on_the_optional_side_of_an_outer_join_is_null_though_the_metadata_says_not_null`). A client receives the value, not the
metadata, so the type goes by the value: a schema that trusted the metadata would refuse the NULL a client is handed.

*Where an id nests as JSON.* `FOR JSON` writes an id as the object, and so do a subquery, a derived table, a CTE, a set
operation, `CASE`, `IIF`, `COALESCE` and `ISNULL` over ids, and `CAST(… AS json)`. A conversion to a string, `+ N''`,
`STRING_AGG`, `MAX`, an `nvarchar` variable and a table variable make it text, which `FOR JSON` escapes
(`An_id_nests_as_its_object_or_as_escaped_text_as_observed_in_each_place`). A string beside an id in `COALESCE` or `ISNULL` is
written as it is, unquoted, so `COALESCE($from_id, N'x')` writes `x`, which is no JSON
(`A_string_beside_an_id_in_coalesce_or_isnull_is_written_into_for_json_as_it_is`).

*The constructors depend on the plan.* `json_object` and `json_array` nest the same id as the object in one query and as escaped
text in another. `SELECT JSON_OBJECT('n': d.$node_id) FROM dbo.depot AS d` gives `{"n":"{\"type\":\"node\",…}"}`; in
`JSON_ARRAY(NODE_ID_FROM_PARTS(…), r.$edge_id, r.$to_id)` the first is the object and the two columns escaped text
(`Json_object_and_json_array_nest_an_id_as_its_object_or_as_escaped_text_as_the_plan_decides`). Nothing in the query's text says
which the plan will choose, so both are possible and the value is unknown. An internal mark on the value, `Value.IsGraphId`, kept
through every rule that passes an id on, is how inference knows an argument is one.

*The functions.* `OBJECT_ID_FROM_NODE_ID` and `OBJECT_ID_FROM_EDGE_ID` are `int`, `GRAPH_ID_FROM_NODE_ID` and
`GRAPH_ID_FROM_EDGE_ID` `bigint`, of any value. Each is NULL for NULL and for text that is no id of an existing table of its kind
(`out-of-range`); it reads `varchar` and `nvarchar` and refuses an integer (8116) and a max string (536). `NODE_ID_FROM_PARTS`
and `EDGE_ID_FROM_PARTS` give the id above, of any bigint, and are NULL for NULL and for an object that is no table of their kind
(`out-of-range`); they take `int`, `bigint` and `smallint` and refuse a decimal, a string and `sql_variant` (8116). Their
observations are in `GraphTableObservationTests`, as the function table names them.

**Context.** GR1 typed the pseudo-columns and the six functions. No corpus haruspex measures uses either; the atelier DACPAC
project has the only graph tables. The coordinator approved this shape on 8 Dec 2026, with the constructors unknown through one
mark on the value, `SHORTEST_PATH` left for a later slice, and `SELECT *` over a graph table left unknown, since it names the ids'
columns with a suffix the server chooses when it creates the table, which no source holds.

**Alternatives.**
- *A plain `nvarchar(1000)` string.* True of the text, but it says nothing of the object, and `FOR JSON` would be typed as
  escaping a string it writes as an object: a schema built from it would refuse every row.
- *A node of its own*, `{ "kind": "graph-id" }`, at a new IR version. Every emitter would write the same thing underneath, a
  string holding the object in a rowset and the object in JSON, for a construct no corpus uses.
- *Type the constructors as the object*, the more frequent shape seen. One plan escapes it, so the claim would be false there.

**Reason.** The shape says exactly what the driver hands over and what `FOR JSON` writes, with nodes every emitter and reader
already handles, and leaves unknown the one place where the server doesn't decide from the text.

**See also:** inference's [README](../../src/Haruspex.SqlServer.Inference/README.md), "Graph tables"; `Typer.GraphIds.cs`;
[decision 0191](0191-a-shortest-path-s-aggregate-is-the-ordinary-aggregate-over-at-least-one-step.md), for `SHORTEST_PATH`'s
aggregates, among them `LAST_VALUE` of an id.
