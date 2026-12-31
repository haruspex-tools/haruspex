# JSON that may be several objects

This page is a section of the [README of `Haruspex.SqlServer.Inference`](../src/Haruspex.SqlServer.Inference/README.md), whose file names and terms it uses.

`FOR JSON … WITHOUT_ARRAY_WRAPPER` over a query not proved to return one row at most is claimed as one object and warned of, HAR2111
([decision 0240](decisions/0240-json-without-its-array-wrapper-is-claimed-as-one-object.md)). `Cardinality.Of` counts a second time for
it (`Row.CommittedRows`), and no claim rests on that count: every row read is taken as committed, a key may be compared with any expression that
is one value for the whole query (`Cardinality.IsOneValue`). Under `AUTO` the query is one object (`Typer.IsOneObject`) when a column of a second source nests the rows and the outermost source is one
row on its own (`Cardinality.IsOneRow`): its key is fixed whatever the other sources are, or it is a relation of one row that no `APPLY` reads, and
it isn't an outer join's optional side.

The count needs nothing of what the objects hold, so the warning is given where that is unknown too ([decision 0275](decisions/0275-json-is-warned-of-as-several-objects-whatever-it-holds.md)). `Typer.MayBeSeveral` leaves out only
a query that `FOR JSON` itself refuses, by its names even where its values aren't known (`Row.Named`), and `SeveralObjects.In` one in an object or a query file that is refused as a whole, or in a statement refused for a column that isn't there or for a rowset function in it (`NotFoundColumns.Refuses`, `RowsetCalls`).
An aggregate without a `GROUP BY` is one row in this count whatever it reads, and so is one with an aggregate at any depth, `FROM` included, that may read a column of the query's own (`Cardinality.MayBeOneAggregate`), where a claim needs its column's table. A statement under `WITH XMLNAMESPACES` is typed for this warning and its types are dropped (`Typer.WithCtes`). `GROUP BY ALL` is as many rows as it reads, whatever its `WHERE` compares, unless `TOP` or `FETCH` bounds it.
A query that reads `OPENJSON` with a path it can't take, `STRING_SPLIT` with a separator that isn't one character or a `REGEXP` function with a flag there isn't, never returns a row (`Cardinality.GivesNoRow`), unless an outer join or an aggregate makes one.
(Observed: `A_call_with_a_path_or_a_separator_it_can_t_take_never_gives_a_row`, `A_null_pattern_or_flags_give_no_row`, `A_call_in_from_is_refused_for_the_types_it_is_given`, `Json_whose_content_is_not_known_is_several_objects_too`, `For_json_refuses_what_it_can_t_write`, `An_aggregate_is_one_object_whatever_it_reads`, `An_aggregate_of_an_outer_query_s_column_is_refused_elsewhere`.)

Two more facts come into this count. The first serves it alone, and a claim takes the second more strictly:

- **Keys that pass out of a name** (`Row.CommittedKeys`, `Cardinality.KeysOut`), for a derived table, CTE, view or inline function that may return many rows. One kind is
  a key of one of its sources, when taking that source as one row leaves one row at most of every other. The other is the columns of a plain `GROUP BY`. Each column has to be selected
  unchanged. A source on an outer join's optional side gives none, nor one that an `APPLY` reads, nor one read `FOR SYSTEM_TIME` with more than one version of a row.
  (Observed: `A_key_passes_out_of_a_name_with_the_rows_it_keeps_apart`.) A scan takes none of them away, as it takes no key away from this count.
- **How many rows a body's own table holds** (`HeldRows`), on `KnownTable` for a temporary table and in `FlowState.Inserted` for a table variable. It is none when the body creates it, one at
  most after one `INSERT` of one row, and any number after a second, a loop or a write that isn't counted. It never goes down, since a `ROLLBACK` brings deleted rows back
  (observed: `Rows_a_rollback_brings_back_are_beside_the_ones_inserted_after_it`). A trigger that the source doesn't have may insert into any `#table`.
  One filled by a lookup that a scan may repeat is one row here and any number to a claim ([decision 0262](decisions/0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md)).

In this count, what an `APPLY` reads fixes nothing until each source it names to its left is one row (`Cardinality.ReadBy`): its key, or the one row its query gives, holds for one row of theirs. A column it hands
back would otherwise fix the source it came from (observed: `A_key_or_a_row_that_an_apply_reads_is_one_for_each_outer_row_only`). A source is
named by a method called on its column too (`l.x.value(…)`, `l.x.nodes(…)`), and an XQuery with `sql:column()` in it may name any of them
(observed: `A_row_that_an_apply_reads_by_a_method_of_the_outer_row_is_one_for_each`).

A filtered unique index counts for nothing here: another row can enter the filter during the read
(observed: `A_filtered_unique_index_s_one_row_is_read_as_two_when_another_row_takes_its_place`).

A result's warning waits for the walk, since `SET ROWCOUNT 1` bounds a result and no subquery. A walk that only finds the types of a query
file's undeclared variables warns of nothing. What an `INSERT` or a `MERGE` writes to a permanent table is read for this warning only.

`SeveralObjects` then finds what reads each subquery, from the SQL, and words the message by it: `json_query`, `OPENJSON`, `json_value`,
`json_modify` and a conversion to `json`. It looks through what gives the text back (`ISNULL`, `COALESCE`, `CAST`, `REPLACE`, `LTRIM` and their kin)
and through a variable, which the message then names. It says nothing where the text is a part of an array, by the literals before it, or may be
one, after a value that isn't a literal, or where the SQL only asks about it. A variable is found by its name, without following the order of the
statements. Every row and reader is observed in `SeveralObjectsObservationTests`.
