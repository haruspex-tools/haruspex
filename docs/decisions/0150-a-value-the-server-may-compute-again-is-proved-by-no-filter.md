# A value the server may compute again is proved by no filter

**Date:** 28 Nov 2026.

**Decision.** A column whose value comes from a CLR scalar function's call, or from a T-SQL scalar function's call whose body
reaches one through the functions, views and tables it names, is marked as one the server may compute again. So is a column
that reads a marked column, and a table's computed column over such a call, persisted or not. A filter, a `CASE` branch or
`COALESCE` that tests a marked column proves nothing of the value read: it keeps its reasons and gains the null rule
`computed-again` (IR 0.39), whose detail names the call. The mark passes through derived tables, CTEs, views, inline functions
(their arguments too), `APPLY`, joins, `UNION ALL`, `TOP` and `GROUP BY`, and clears where rows are stored: a temporary table,
a table variable, `SELECT … INTO`, `INSERT … EXEC`, a multi-statement function's table. `NEWID()`, `CRYPT_GEN_RANDOM`, `RAND`
and the runtime constants are not marked. One rule, `Typer.EvaluationsOf`, says what may differ when an expression is evaluated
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

| The value | Derived table, CTE, view, inline function, `APPLY`, join, `UNION ALL`, `TOP`, `GROUP BY` | `CASE` / `COALESCE` over it | `ISNULL` |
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
- *Mark NEWID and the other per-row values too.* They were never computed again past a filter in any shape tried, and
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

- **What keeps its claim:** a value computed only from what the source holds, whatever is joined to it; `ISNULL`, which reads the value once; a referenced database's table with no computed column; and
  `OPENQUERY` or `OPENROWSET` with a query sent as text, whose rows come back once (0 NULLs in the same observation), as a file's do.
- **Persisted is no exception.** A persisted column, indexed or not, let no NULL through where it was the table's only column of its expression
  (`A_persisted_columns_value_and_one_read_once_were_not_computed_again`), and did where another column of the same expression, not persisted, stood beside it
  (`A_filter_proves_nothing_of_a_computed_column_over_a_marked_clr_function_persisted_or_not`). A table that isn't held doesn't say which it is.
- **`TOP` is no exception either:** ordered by the key, it let NULLs through.
- **Not observed:** `OPENDATASOURCE`, which didn't connect in the test server (7302). It names another server's object as four parts do, so it is marked.
- **The alternative** was to state an assumption, that nothing outside the project computes a column by a CLR function. It would have kept every claim and left untrue ones. No corpus lost a claim to the rule.
- **One gap is known: a test of an aggregate.** Where the query groups by a unique key, each group is one row, and the server may compute an aggregate's argument again after a test of the aggregate.
  The test is still taken as proof, so `SELECT MAX(dbo.f(i.id)) AS v … GROUP BY i.id HAVING MAX(dbo.f(i.id)) IS NOT NULL` is claimed never null, and so is
  `CASE WHEN MAX(dbo.f(i.id)) IS NOT NULL THEN MAX(dbo.f(i.id)) ELSE 0 END` with no `HAVING`. The server let NULLs through both over a CLR function the source holds, and through the first over a view, table and inline
  function of another database. Grouped by a column that isn't unique, one form let none through. A `PIVOT` grouped by a key let none through either, and keeps its claim.
- **How to get the claim back:** add the missing function, view or table to the source. For one in another database that isn't enough: haruspex reads no
  function's or view's body from a referenced database, so one there loses the claim though the reference holds its body
  and it calls no CLR function. That is a known loss.
- **Also lost:** a call of `master.dbo` counts as any other database's, and a method of a spatial or `hierarchyid` column read through a
  derived table counts as a function's, since that column's type isn't known there. In a function's body, so does any method in an
  `INSERT … SELECT` or an `UPDATE`, whose queries aren't bound there, an `xml` method of a column that comes through one CTE into another, and `t.doc.nodes('/a')`
  where `doc` is a column of a derived table or a CTE, which the reason then names as a function.

**Notes.** A persisted computed column with an index on it, and an indexed view read `WITH (NOEXPAND)`, held in every run: the
plan read what the index stored. Both are marked all the same, as the computed column and the view are without an index or the
hint: whether a plan reads the index is the server's choice, which haruspex can't see, and the view read without the hint
was observed computed again (`An_indexed_view_over_a_marked_clr_function_computes_it_again_unless_read_by_its_index`). A
`PERSISTED NOT NULL` column stays never null, as before this decision. A CTE over the T-SQL wrapper let no NULL through in three runs, where a derived table did; it is
marked as a derived table is, as a plan that varies is not a rule. The constant-argument and `INLINE = OFF` cases are marked
for the same reason.

**In the code:** `Typer.EvaluationsOf`, `Typer.Projected` and `Typer.Proved` (`Typer.ComputedAgain.cs`); `ClrCallers`;
`Value.ComputedAgain`; `TempColumn.Read`; `Typer.UnreadAt`; `DefinitionReads.UnprovenSource`; `ComputedAgainTests`, `UnreadCalleeTests`,
`UnreadSourceTests` and `ComputedAgainObservationTests`.
