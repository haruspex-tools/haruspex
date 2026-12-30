# A value the server may compute again is proved by no filter

**Date:** 28 Nov 2026.

**Decision.** A column whose value comes from a CLR scalar function's call, or from a T-SQL scalar function's call whose body
reaches one through the functions, views and tables it names, is marked as one the server may compute again. So is a column
that reads a marked column, and a table's computed column over such a call, persisted or not. A filter, a `CASE` branch or
`COALESCE` that tests a marked column proves nothing of the value read: it keeps its reasons and gains the null rule
`computed-again` (IR 0.39), whose detail names the call. The mark passes through derived tables, CTEs, views, inline functions
(their arguments too), `APPLY`, joins, set operations and `VALUES` lists (converted to the column's type or not), `TOP` and `GROUP BY`, and clears where rows are stored: a temporary table,
a table variable, `SELECT … INTO`, `INSERT … EXEC`, a multi-statement function's table. `NEWID()`, `CRYPT_GEN_RANDOM`
and other calls that differ each time are marked in two places alone: a tested parameter of an inline function given one, and a `VALUES` list of several rows or a `UNION ALL` that reads no table.
The clocks and `RAND()` are not marked in such a list. One rule, `Typer.EvaluationsOf`, says what may differ when an expression is evaluated
again, for `COALESCE`'s own arguments and for the mark.

**Context.** The server believes a .NET method's `[SqlFunction(IsDeterministic = true)]`. Believing it, the server copies the
call into the filter and the select list, and runs it for each: `SELECT x.v FROM (SELECT dbo.f(i.id) AS v FROM dbo.item AS i) AS
x WHERE x.v IS NOT NULL` returned NULL in about half the rows from a method that answers NULL at random. The attribute is in
the assembly, which haruspex doesn't read ([decision 0148](0148-a-clr-function-is-typed-from-its-declaration.md)), so it claimed
`v` never null. The filter's and the branch's proofs are kept by source and column, so the call behind a derived column was out
of the sight of the only check that knew a call may differ, `COALESCE`'s.

Observed on SQL Server 2025 RTM-CU10, 28 Nov 2026 (`ComputedAgainObservationTests`), with functions returning NULL or 1 at
random over 2,000 rows, rows kept in a temporary table before they were counted, three runs each (NULLs let through / rows
kept, summed):

| The value | Derived table, CTE, view, inline function, `APPLY`, join, `UNION ALL`, `TOP`, `GROUP BY` | `CASE` / `COALESCE` over it | `ISNULL`, with nothing testing the value |
|---|---|---|---|
| a CLR scalar function marked `IsDeterministic = true` | about half in every shape (derived 1,501 / 2,994; view 1,486 / 2,985; join 1,561 / 3,058) | 1,384 / 6,000; 1,502 / 6,000 | 0 |
| a T-SQL scalar function returning it, one the server may inline or schema-bound | about half (1,433 / 2,935; 1,530 / 3,026) | 1,515 / 6,000; 1,452 / 6,000 | 0 |
| the same with `INLINE = OFF` | 0 | 0 | 0 |
| the marked function of a constant argument | 0: every row or none, computed once | 0 | 0 |
| an unmarked CLR function | 0 | 0 | 0 |
| a computed column over the marked one, persisted or not | about half (in a second run, 492 / 992, persisted 486 / 1,010) | 474 / 2,000 | |
| the same `PERSISTED NOT NULL` | 0 of 5,850: what was stored is read | 0 | |
| the same persisted, with an index on it (read by the index or not) | 0 of 3,033 | 0 of 6,000 | |
| a schema-bound view over the marked function, with a clustered index, read without `NOEXPAND` | 1,531 / 3,040 | 1,501 / 6,000 | |
| the same read `WITH (NOEXPAND)` | 0 of 3,090 | 0 of 6,000 | |
| `NEWID()`, `CRYPT_GEN_RANDOM`, `RAND(CHECKSUM(NEWID()))`, `RAND(i.id)` in a `CASE` or `IIF` | 0 | 0 | 0 |
| `GETDATE()`, `SYSDATETIME()`, `RAND()` (40 runs) | 0: every row or none | 0 | 0 |
| a T-SQL function over a view of `NEWID()`, default, `INLINE = OFF`, schema-bound | 0 | 0 | 0 |
| rows stored first: `SELECT … INTO`, a table variable, `INSERT … EXEC`, a multi-statement function | 0 | 0 | 0 |

A second probe, written apart from the first, agreed, and found the T-SQL wrapper and the computed column. Only `IsDeterministic = true` matters, not
`IsPrecise = true`.

**Alternatives.**
- *Read the assembly for the attribute.* It would spare the unmarked functions, but decision 0148 keeps haruspex to the SQL,
  and a reference package or a build that holds only a stub would then be believed.
- *Mark only CLR calls written in place.* A T-SQL function that wraps one, inlined, and a computed column over one were both
  observed copied.
- *Tell an `INLINE = OFF` wrapper from an inlined one.* Whether the server inlines a function depends on rules it applies at
  run time (a body's form, the database's compatibility level, the caller's query); a function can't be told apart by its
  declaration, and the one held marked costs only what it claims.
- *Mark NEWID and the other per-row values too.* They were never computed again past a filter in any shape tried at first (two places were found later, an inline function's argument and a list that reads no table, and are marked), and
  `COALESCE` already reads them twice in its own arguments; marking them would refuse proofs the server keeps.
- *Keep `function-result` as the only reason* (no IR change). The reader who writes `WHERE v IS NOT NULL` and still gets a
  nullable `v` would not be told why at the place it happens.

**Reason.** The server's behaviour hangs on an attribute haruspex can't see, so the sound reading is that any CLR scalar call may
be computed again, and a value that may be is proved by no test of it.

**What it costs.** A column computed by an unmarked CLR function, or by a T-SQL function over one declared `INLINE = OFF`, or by a
call with only constant arguments, and an indexed computed column or an indexed view read `WITH (NOEXPAND)`, stays nullable after a filter, though the server was observed to keep the filter's proof.
`SELECT … INTO` a temporary table first gives it back. A name read inside a subquery is matched by name (`ClrCallers`), so one
that means another object only marks more. On both vendored corpora and every fetched one (19 documents, 1,481 objects, tSQLt's
114 among them), no result changed: none filters a column a CLR scalar function computes.

**A function the source doesn't hold** may be a CLR one, so a value it computes is marked too: one called with its database's
name, by a synonym of another database's function, or missing from the project. The server was observed to compute a marked CLR
function again when it is called with its database's name or by a synonym
(`A_clr_function_or_aggregate_called_with_its_databases_name_is_as_one_called_without_it`). Its name says nothing: `rep.query(i.id)`
is a method's call only where `rep` is a column of a type that has it (`A_clr_function_or_aggregate_named_as_a_method_is_as_any_other`).

So does a T-SQL function that calls one, by its name, a synonym, a view, an inline function or another function, by a computed column (which can call only its own database's), or
whose own body can't be read, which may call one (`A_function_that_calls_a_clr_function_of_another_database_is_computed_again`). So does one that reads a view, an inline
function or a table that the source doesn't hold, by its name or a synonym, as a table may have a computed column over a CLR function; a table of a
referenced database with no computed column keeps the claim. The reason names what
couldn't be read. A function the server supplies in `sys` counts as none of these: the server's own CLR functions there aren't marked
deterministic, and nobody can make another (`The_servers_own_clr_functions_are_not_marked_deterministic`).

**A value read straight from a view, table or function the source doesn't hold** is marked too, with no function between: one missing from the project, in another
database, on a linked server or behind a synonym, read by name, through `SELECT *`, a derived table, a CTE, a view, a pivot's input or a subquery. A subquery that reads a referenced database's table with such a computed column is marked too. Any of them may compute the column by a CLR
function, and each kind but a missing one was observed to let NULLs through a filter (`A_clr_functions_value_read_from_another_database_is_computed_again`,
`A_value_from_another_server_is_computed_again_unless_its_query_is_sent_as_text`); the server doesn't know what the project is missing, so one of this database stands for it. The
claims lost are those whose type doesn't come from the source, such as `CASE WHEN r.g = 1 THEN 1 END`, since a column of unknown type is claimed nothing of.

- **What keeps its claim:** a value computed only from what the source holds, whatever is joined to it; a referenced database's table with no computed column; and
  `OPENQUERY` or `OPENROWSET` with a query sent as text, whose rows come back once (0 NULLs in the same observation), as a file's do.
- **Persisted is no exception.** A persisted column, indexed or not, let no NULL through where it was the table's only column of its expression
  (`A_persisted_column_a_pivot_and_an_isnull_nothing_tests_were_not_computed_again`), and did where another column of the same expression, not persisted, stood beside it
  (`A_filter_proves_nothing_of_a_computed_column_over_a_marked_clr_function_persisted_or_not`). A table that isn't held doesn't say which it is.
- **`TOP` is no exception either:** ordered by the key, it let NULLs through.
- **Not observed:** `OPENDATASOURCE`, which didn't connect in the test server (7302). It names another server's object as four parts do, so it is marked.
- **The alternative** was to state an assumption, that nothing outside the project computes a column by a CLR function. It would have kept every claim and left untrue ones. No corpus lost a claim to the rule.
- **How to get the claim back:** add the missing function, view or table to the source. For one in another database that isn't enough: haruspex reads no
  function's or view's body from a referenced database, so one there loses the claim though the reference holds its body
  and it calls no CLR function. That is a known loss.
- **Also lost:** a call of `master.dbo` counts as any other database's, and a method of a spatial or `hierarchyid` column read through a
  derived table counts as a function's, since that column's type isn't known there. In a function's body, so does any method in an
  `INSERT … SELECT` or an `UPDATE`, whose queries aren't bound there, an `xml` method of a column that comes through one CTE into another, and `t.doc.nodes('/a')`
  where `doc` is a column of a derived table or a CTE, which the reason then names as a function.

**A test of an aggregate** proves nothing either, where the server may compute its argument again: `HAVING MAX(dbo.f(i.id)) IS NOT NULL`, or a `CASE` that tests `MAX(dbo.f(i.id))` and then reads it. The
value keeps its reasons and gains `computed-again`. Where the server knows that each group is one row, NULLs came back in about half the rows
(`A_test_of_an_aggregate_proves_nothing_of_one_over_a_marked_clr_function`).

- **Every grouping counts,** not only one by a key. The server knew a group for one row by a primary key, the key of a join and a `DISTINCT` below it, and a rule by keys would miss some of them. Groups
  of two rows, groups with no key declared and `ROLLUP` let none through (`An_aggregate_over_more_than_one_row_and_a_count_were_not_null_after_their_test`), and lose the claim.
- **A `PIVOT`** grouped by a key let none through, and keeps its claim.
- **A query with no `GROUP BY` counts too.** It gives a row even over no rows, so its aggregate seemed sure to stay, and under `HAVING` none came back NULL over a `VALUES` row, a query with no `FROM`, another
  aggregate or a key lookup. But a `CASE` over a key lookup, applied to each row of a table, gave NULL in about a quarter of the rows, and `GROUP BY ()` gave NULLs over a `VALUES` row.
- **`COUNT` and `COUNT_BIG` keep their claim.** One tested to be over 0 may come back as 0, but `COUNT` is NULL only past the range of `int`, which a group of one row can't reach.
- **What it costs:** no claim in the corpora, which say little of it: only four of their aggregates are proved by a test, all `COUNT(*)`.

**`ISNULL` of a value that may be null and may be computed again** is nullable too, with `computed-again`, whether anything tests the value or not. Where something keeps the value from being NULL, the server leaves the
`ISNULL` out, and then computes the value again: `SELECT ISNULL(x.g, 0) … WHERE x.g IS NOT NULL` returned NULL in about half the rows, where `x.g` is `dbo.f(i.id)`
(`Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it`). This record called `ISNULL` safe until then.

- **Why whether it is tested isn't asked.** A test can come from more places than can be listed. NULLs came through for `x.g + 1 > 0`, for a test of another column with the same call, for
  `CROSS APPLY (SELECT TOP (1) j.id FROM dbo.item AS j WHERE j.id = x.g)`, and for `JOIN dbo.item AS j ON j.id = x.g` as a loop join, though not by a hash or a merge join. So a form that gave none may give one by another plan. Two
  narrower rules were tried, one by the column tested and one by the query's filters, and each left a claim that wasn't true.
- **It takes away claims that hold.** No NULL came from an `ISNULL` whose value nothing tests, nor from one written inside, before the test, as in `SELECT y.w FROM (SELECT x.g, ISNULL(x.g, 0) AS w …) AS y WHERE y.g IS NOT NULL`, by a loop join or an
  `APPLY` too (`Isnull_inside_the_test_let_no_null_through`). That is what was seen, not something the server promises. Both are marked all the same.
  So is a common way to write JSON, `ISNULL((SELECT i.id, dbo.f(i.id) AS g FROM … FOR JSON PATH), '[]')`: the subquery holds the call, though only having no rows can make it NULL. It was never null before.
- **How to get the claim back:** store the value first, in a temporary table or a table variable, and read it from there.
- **Other functions of such a value.** `COALESCE`, a `CASE` or `IIF` that gives it, `NULLIF` and `CHOOSE` gave NULLs, and were nullable already. `GREATEST`, `LEAST`, `CONCAT` and `CONCAT_WS`, which pass over a NULL, gave none by any
  of the tests above, and keep their claim (`Greatest_least_and_concat_of_a_marked_clr_functions_value_were_not_null_as_the_others_were`).
- **What it costs:** no claim in the corpora, which say nothing of it: none of the 625 `ISNULL` calls typed there is over a value that may be computed again.

**Filters the server has of its own** prove no more than one that is written. Three places took a value's reasons away without asking whether it may be computed again, and each let NULLs through in about half
the rows. Each now keeps them and adds `computed-again`:

- **`UNPIVOT`** leaves out a NULL, and its value column was claimed never null. One listed column over a marked call is enough
  (`The_value_of_an_unpivot_can_be_null_over_a_marked_clr_function`). The columns it keeps and the name column were never NULL, and keep their claim.
- **`INTERSECT`** keeps a NULL of its left side only beside one on the right, so its column was claimed never null when the right side is:
  `SELECT i.id, dbo.f(i.id) … INTERSECT SELECT i.id, 1 …` gave NULLs, by a loop, a hash and a merge join
  (`An_intersects_value_can_be_null_where_a_marked_clr_function_computes_the_left_one`), and wherever it stands: in a `UNION ALL`, a chain, a CTE, a view, an inline function, or beside an `EXCEPT`. A call on the right alone is only compared, so it takes no claim away
  (`An_intersects_other_values_were_not_null`).
- **`EXCEPT`** needed no change. With a NULL on its right it leaves out the left's, and let NULLs through as well (`An_except_beside_a_null_and_an_intersect_in_a_view_or_a_function_let_a_null_through`), but haruspex never took it
  for a proof: its column keeps the left side's reasons.
- **A tested parameter of an inline function,** as in `RETURN SELECT @v AS v WHERE @v IS NOT NULL` or `CASE WHEN @v IS NOT NULL THEN @v ELSE 0 END`: the server puts the argument in the parameter's place, in the test and where it is
  read, through as many functions as pass it on (`A_test_proves_nothing_of_an_inline_functions_parameter_given_a_marked_clr_functions_value`). One given a constant, a variable or a stored column holds one value, and keeps its claim.
- **Such a parameter given any argument that may differ each time,** with no CLR function in it: `NEWID()`, `CRYPT_GEN_RANDOM`, `RAND()`, a subquery or a T-SQL function over them. Given `NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0)`, a function that tests its
  parameter, or gives `COALESCE` of it, returned NULL (`A_test_proves_nothing_of_an_inline_functions_parameter_given_an_argument_that_differs_each_time`, 29 Dec 2026). So the parameter keeps its reasons and gains `read-twice`, by the question
  `COALESCE` asks of its own arguments. `RAND()` gives one number for each place it is written in a query, and the server writes the argument out for each place the parameter is, so the test and the value read are two numbers. The same value read
  from a derived table's column, and a seeded `RAND(i.id)`, gave none (`An_inline_functions_parameter_given_a_value_computed_before_held_after_its_test`). A call that isn't known to read only its arguments counts, so a T-SQL function that does read only them
  takes the claim away too.
- **They take away claims that hold.** No NULL came from an `UNPIVOT` over an `ISNULL` written inside, over a table's computed column or over a `PIVOT`'s cell, from one joined to a table by its key, or from `MAX` of its value
  by the name column alone; from an `INTERSECT` of the value alone; or from a function given `dbo.f(1)`. Nor did any from `ISNULL` of an `UNPIVOT`'s value, of an `INTERSECT`'s or of a parameter after its test. All are nullable now.
- **What else was tried, and keeps its claim:** an outer join's or an `OUTER APPLY`'s row that a filter proves was matched; a `PIVOT`'s groups; `STRING_SPLIT`, `GENERATE_SERIES`, `OPENJSON` and `nodes()` over such a value, whose rows are made from it once.
  `STRING_AGG`, `IGNORE NULLS` and `PERCENTILE_DISC` over a filtered value let NULLs through, and were nullable already.
- **What they cost:** no claim in the corpora, which say nothing of it: none of their scripts has an `UNPIVOT` or an `INTERSECT`.

**A list that reads no table** has its values computed again too, with no CLR function in it. The columns of a `VALUES` list of several rows, or of a `UNION ALL` whose queries read no table, are computed where they are read:
alone in `FROM`, in a join or an `APPLY`, or held by a derived table, a CTE, a view or an inline function (`A_filter_proves_nothing_of_a_column_of_a_list_that_reads_no_table_wherever_the_list_stands`, 29 Dec 2026).

- **What it did.** With `NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0)` as one of the values, a `WHERE`, a `CASE`, `COALESCE`, `UNPIVOT` and `ISNULL` after a `WHERE` gave NULL. A filter to a set, a range or a word let other values through (`WHERE x.v IN (1, 2)`
  gave 0 to 4), and a `FOR JSON` object of the tested value lacked its key. The levels from 130 to 170 did the same (`ISNULL` tried at those two alone).
- **The rule.** Such a column is marked `computed-again` where its own expression, outside a subquery, calls what isn't known to give one value each time. Columns, parameters and constants, which most such lists hold, are not marked,
  but for an inline function's parameter whose argument holds a subquery or a call that counts for a tested parameter (above), `GETDATE()` and `RAND()` included: the server writes the argument out in the parameter's place, in the list
  (`A_filter_proves_nothing_of_an_inline_functions_parameter_in_such_a_list_given_an_argument_that_differs_each_time`).
  Any call counts, one of a function the catalogue lacks too, but for a built-in that reads only its arguments and one whose row in the function table says it gives one value throughout a statement (`FunctionTyping.OnceAStatement`). Those are the clocks,
  `RAND`, `ROWCOUNT_BIG` and `SUSER_SNAME`, each observed (`A_function_that_gives_one_value_throughout_a_statement_held_in_a_list_that_reads_no_table`).
- **Why `RAND()` counts for an inline function's argument and not here.** It gives one number for each place it is written in a query. The server writes the argument out for each place the parameter is, which makes two numbers of one. A list's value is
  written once, so wherever it is computed it is the same number. `RAND(CHECKSUM(NEWID()))` counts in both, for its `NEWID()`.
- **What gave none, and keeps its claim:** a list of one row, `UNION`, `EXCEPT`, a value computed in a derived table over a table and read as a column, a subquery even over `NEWID()`, and stored rows
  (`A_filter_held_of_a_list_of_one_row_a_union_a_table_a_column_a_subquery_and_stored_rows`).
- **Claims that hold and are taken away:** a T-SQL function that reads only its argument, and a list where another query reads a table and so was never computed again. Telling that list apart would rest on how the server simplifies a query.
- **What it costs:** no claim in the corpora, nine of whose scripts have a `UNION ALL` or such a list.

**No set of values is claimed of a number that may be null and may be computed again**, nor a range but its type's, since the value may not be one the query gives. It keeps its type, its digits and its reasons.

- **Which types:** `tinyint`, `smallint`, `int`, `bigint`, `real`, `float`, `money` and `smallmoney`, and an alias type over one of them.
  A `decimal`, a string and every other type keep their sets.
- **Which values:** any that is marked, or has `computed-again` among its reasons, so a set isn't found again by a filter, a `CASE` or a temporary table. An `ISNULL` goes by either argument and its own type, and an `INTERSECT` by its left side,
  whatever is known of its right. A value with the reason `read-twice` loses its set in those two places alone.
- **What keeps its set:** a value never null, such as `CASE WHEN dbo.f(i.id) = 1 THEN 1 ELSE 0 END`.
- **What it costs:** sets that hold are taken away too: an `ISNULL` over a value nothing tests, and a temporary table's column that `SELECT … INTO` made of one with that reason. No claim in the corpora changes.

**What is not known.** All of this was seen on SQL Server 2025. A property of a .NET type's value (`x.shape.Area`), which may be a program's own code, was not tried and is not marked. A search of the other places a value is tested and then read (joins of
each kind, windows, `PIVOT`, `MERGE`, `UPDATE … FROM`, partitioned views, `TOP` by the value) found none computed again but over such a list, at levels 130 to 170. That is a search, not a promise the server makes.
A filter of a whole key by an inline function's parameter, `WHERE k.id = @v`, is claimed to give at most one row, though the argument may be `NEWID()`. It gave no more in any form without a hint, since the server sought the key and computed the value once. A scan
computes it for each row: with `FORCESCAN` or `INDEX(0)` up to 5 rows came back, and there haruspex claims no such limit.

**Notes.** A persisted computed column with an index on it, and an indexed view read `WITH (NOEXPAND)`, held in every run: the
plan read what the index stored. Both are marked all the same, as the computed column and the view are without an index or the
hint: whether a plan reads the index is the server's choice, which haruspex can't see, and the view read without the hint
was observed computed again (`An_indexed_view_over_a_marked_clr_function_computes_it_again_unless_read_by_its_index`). A
`PERSISTED NOT NULL` column stays never null, as before this decision. A CTE over the T-SQL wrapper let no NULL through in three runs, where a derived table did; it is
marked as a derived table is, as a plan that varies is not a rule. The constant-argument and `INLINE = OFF` cases are marked
for the same reason.

**In the code:** `Typer.EvaluationsOf`, `Typer.Projected` and `Typer.Proved` (`Typer.ComputedAgain.cs`); `ClrCallers`;
`Value.ComputedAgain`; `TempColumn.Read`; `Typer.UnreadAt`; `Typer.AfterItsTest`; `Typer.IsNull`; `Typer.ListedValue`; `Typer.SetNulls`; `Typer.Branched`; `DefinitionReads.UnprovenSource`; `ComputedAgainTests`, `UnreadCalleeTests`,
`UnreadSourceTests` and `ComputedAgainObservationTests`.
