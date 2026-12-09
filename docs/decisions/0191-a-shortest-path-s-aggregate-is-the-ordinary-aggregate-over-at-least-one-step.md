# A `SHORTEST_PATH` aggregate is the ordinary aggregate over at least one step

**Date:** 9 Dec 2026

**Decision.** `COUNT`, `COUNT_BIG`, `SUM`, `AVG`, `MIN`, `MAX`, `STRING_AGG` and `LAST_VALUE` `WITHIN GROUP (GRAPH PATH)` are
typed as the ordinary aggregate of their argument, over a path of at least one step, and a query that has one gives a row per
path, never one row. Each is NULL only where its argument may be NULL at every step, or at the last step for `LAST_VALUE`;
`COUNT` and `COUNT_BIG` are never NULL but for a count past their range. `STRING_AGG` keeps its type and its bound, and claims
nothing of its items. `LAST_VALUE` of a graph id is the id; any other aggregate of one is unknown. A `FOR PATH` table's column
read anywhere else, an aggregate the server refuses over a path, and `FOR JSON AUTO` over a `FOR PATH` table are unknown. The
anchor and the other tables of the `MATCH` keep their declared nullability. The IR doesn't change.

**What the claim rests on.** Every observation below holds alike at compatibility levels 160 and 170, on SQL Server 2025.

*Types.* Over 162 pairs of an aggregate over a path and the same aggregate over a table's rows, of 18 column types, the
describe gives the same type for each: 128 are typed and 34 refused alike, with 8117 and 8116
(`A_graph_path_aggregate_has_the_ordinary_aggregates_type`).

*Rows.* `SHORTEST_PATH` gives a row for each node it reaches, and its aggregates are read per row, so a query holding one is
many rows. `GROUP BY`, or an ordinary aggregate, beside one is refused (8120)
(`A_graph_path_aggregate_gives_a_row_per_path_and_refuses_group_by_beside_it`). Before this decision the typer read such a
query as an aggregate without `GROUP BY`, one row, which the server contradicts.

*Nulls.* A path has at least one step: the pattern's quantifier is `+` or starts at 1, and one that starts anywhere else is
refused (13942).
`SUM`, `AVG`, `MIN`, `MAX` and `STRING_AGG` are NULL only where every step's value is, and `LAST_VALUE` only where the last
step's is (`A_graph_path_aggregate_is_null_only_where_its_argument_is`). `COUNT` and `COUNT_BIG` count the steps whose value
isn't NULL, and are never NULL. The describe calls `COUNT_BIG` nullable, and this decision doesn't follow it: the rows say
otherwise, and `COUNT` is not nullable there either. `SUM` past `int` is NULL with `ANSI_WARNINGS` and `ARITHABORT` off and
error 8115 otherwise, as the ordinary one is.

*`STRING_AGG` is cut silently.* Past 8000 bytes, a `STRING_AGG` of a type shorter than max over a path is cut short, with no
error, where the ordinary one raises 9829
(`A_graph_path_string_agg_past_its_limit_is_cut_short_without_an_error`). The type is the same, so the claim holds; a
caller who expects error 9829 doesn't get it, and gets a shorter string instead. The Inference README says so.

*Ids.* `LAST_VALUE` of `$node_id` or `$edge_id` is the id, which `FOR JSON` nests as its object. `STRING_AGG` and `MAX` of an
id are text that `FOR JSON` escapes; those, and every other aggregate of an id, which was not observed over one, are unknown
(`A_graph_path_aggregate_of_an_id_is_the_id_only_in_last_value`).

*What the server refuses.* `STDEV`, `STDEVP`, `VAR`, `VARP`, `CHECKSUM_AGG` and `APPROX_COUNT_DISTINCT` (13951),
`FIRST_VALUE` (10753), `GROUPING` (13961) and `json_arrayagg` (174); an argument that reads no `FOR PATH` column (13952), or
reads the anchor (13954); `DISTINCT`, `IGNORE NULLS` and `OVER` (syntax errors 102 and 156)
(`The_server_refuses_what_a_graph_path_aggregate_cannot_read`). A `FOR PATH` table's column in the select list, `WHERE`,
`ORDER BY` or an ordinary aggregate is refused (13961), at `CREATE` too, and so is the edge after `LAST_NODE`
(`A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate`). Each is unknown, its reason the server's error.

*The other tables.* The anchor's and every other `MATCH` table's NOT NULL columns are never NULL, in every shape tried: the anchor
at the path's start, with the arrows reversed and at its end; a node matched after `LAST_NODE`; and a node and an edge matched
before the path. The
describe calls a node table's columns nullable there, and the rows don't
(`The_anchor_and_every_other_match_tables_not_null_column_is_never_null`).

*Wrappers.* A CTE, a view and a derived table may hold `SHORTEST_PATH`, and pass its aggregates on as columns; an outer join over
one makes them NULL where nothing matches. A scalar subquery (13957) and an inline function (13955) are refused
(`A_cte_over_a_path_passes_its_aggregates_on_and_an_outer_join_over_it_makes_them_null`).

*`FOR JSON AUTO`* nests `LAST_VALUE` under the `FOR PATH` table's alias
(`For_json_auto_nests_a_graph_path_aggregate_under_its_for_path_table`); one observation is no rule, so it is unknown.

**Context.** GR1 ([decision 0186](0186-a-graph-id-is-json-text-holding-its-object.md)) left `SHORTEST_PATH`'s columns
unmodelled. The coordinator approved this shape on 9 Dec 2026, with the cardinality fix first as its own commit. The `routes`
fixture holds procedures over paths and their runs.

**Alternatives.**
- *Follow the describe:* `COUNT_BIG` nullable and the node columns nullable. Safe, but false of every row the server gives, and
  a caller would check for a NULL that never comes.
- *Keep `STRING_AGG`'s pieces*, the items it joins, as the ordinary one does. Nothing was observed of how the items are cut past
  the limit, so a claim of whole items could be false.
- *Leave the aggregates unknown.* True, but it gives nothing where the server's rule is plain and observed.

**Reason.** The aggregates are the ordinary ones over a set that is never empty, which every observation shows; the typer
already holds those rules, and an argument read in another row is read as one. What wasn't observed stays unknown.

**See also:** inference's [README](../../src/Haruspex.SqlServer.Inference/README.md), "Shortest paths"; `Typer.ShortestPath.cs`;
`tests/fixtures/routes`.
