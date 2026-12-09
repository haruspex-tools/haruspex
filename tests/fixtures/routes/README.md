# Fixture: routes

An invented ferry network, a graph of stops and crossings, whose procedures read journeys through `SHORTEST_PATH` and its
aggregates `WITHIN GROUP (GRAPH PATH)`. Each aggregate is typed as the ordinary aggregate is, over a path of at least one step:
a row for each path, never one for the whole query; NULL only where the argument may be NULL at every step, or at the last
step for `LAST_VALUE`; COUNT and COUNT_BIG never NULL but for a count past int's range; `LAST_VALUE` of an id the id itself
(the README of `Haruspex.SqlServer.Inference`, "Shortest paths").

The seed (`tests/fixtures/routes/seed.sql`) reaches what the paths allow: journeys of one, two and three crossings; stops
whose kiosk and fare are NULL, reached last on one journey and passed on another, so `LAST_VALUE`, `MIN` and `AVG` are NULL
on some paths and not on others; crossings with a toll and a note and without; a stop no crossing leaves, whose journeys are
no rows and whose JSON is NULL; and a stop no crossing reaches or leaves, NULL on the optional side of an outer join.

| Procedure | Covers |
|---|---|
| `transit.journeys` | `STRING_AGG`, `COUNT`, `COUNT_BIG`, `SUM`, `MAX` and `LAST_VALUE` over a path's steps, beside a column of the anchor |
| `transit.journey_ids` | `LAST_VALUE` of a node's and an edge's id, with `MIN` and `AVG`; under `FOR JSON PATH`, the id nested as its object |
| `transit.reach` | a path of one or two crossings in a CTE, read through an outer join, and a `UNION ALL` beside it |
