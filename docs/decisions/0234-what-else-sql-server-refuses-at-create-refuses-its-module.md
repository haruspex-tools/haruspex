# What else SQL Server refuses at CREATE refuses its module

**Date:** 21 Dec 2026

**Decision.** A module whose text SQL Server refuses for a `WITH` that defines a CTE for a `SELECT` of values alone (422), or for a
`FOR BROWSE` anywhere but on a `SELECT` statement that returns its rows (176, 198, 171, 16907 and 114), never exists. Nor does one
that holds, as a value or a relation, a `FOR XML AUTO` or `FOR JSON AUTO` over no table (6800, 13600) or a `FOR JSON` with a column
without a name (13605), a name that is no path (13603) or a key two columns share (13601). What reads it is unknown and it gets
[HAR2109](../diagnostics/HAR2109.md), as
[decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) gives its others. The server refuses the
first two as it parses the text, so they are sure whatever the module names, in the text's order among the others found then. The
documents it checks as it binds, so they take their place in decision 0232's order and are sure by its rule.

**Context.** Each was typed: a procedure returned the row of a `SELECT` the server never compiles, a view its columns over a
derived table with a `FOR BROWSE`, and only the refused document was unknown beside a procedure's other columns. Observed on SQL
Server 2025 at compatibility 100, 160 and 170 (`BindingObservationTests.RefusedParsed.cs`,
`BindingObservationTests.RefusedDocuments.cs`).

**A `SELECT` of values alone.** Not reading the CTE isn't what refuses the statement: `WITH c AS (…) SELECT 5 AS z WHERE 1 = 1`
doesn't read it, and is created. The server refuses the statement (`Common table expression defined but not used`) when it needs no
query at all:

- it is a `SELECT` statement of its own, in parentheses or not, never an `INSERT`'s, a cursor's, a view's or an inline
  function's query;
- it has no clause but its select list and a `WINDOW`;
- no value in the list holds a subquery, an aggregate, a window function, `NEXT VALUE FOR`, or a call of a user's function or
  a type's method. `GROUPING` and `GROUPING_ID` don't count as aggregates. In a `SELECT` that sets variables a user's function
  or a method doesn't count either: `SELECT @n = dbo.f(1)` is refused and `SELECT dbo.f(1) AS z` is created.

`ConstantSelect` holds a list of the expressions and functions seen to be refused, and says nothing of a statement that holds any
other. `Each_function_needs_a_query_or_not_as_constant_select_says` calls every scalar function and aggregate in the
catalogue, and each is refused exactly where it says.

**`FOR BROWSE`.** The error depends on the place:

| Where it stands | Error |
|---|---|
| In a derived table, CTE or subquery, or on a view's or inline function's own query | 176 |
| After a statement's own set operation | 198 |
| On a `SELECT INTO` | 171 |
| On a cursor's query, a set operation included | 16907 |
| On a `SELECT` that sets a variable | 114 |

On a `SELECT` statement that returns its rows it is taken. Parentheses around that query change nothing
when the clause follows them. Inside them it is a syntax error (156), as it is after parentheses anywhere else, and in an `INSERT`
the server gives 171 or 156. The parser haruspex reads with takes none of these, so the file is an error already.

**The order.** A `FOR BROWSE` counts where it stands, and a `SELECT` of values alone where its statement ends, since the server
finds it only once it has read the statement (observed: `An_unread_cte_or_for_browse_is_reported_in_the_text_s_order`). Another
error of the parse inside such a statement comes first; for one haruspex doesn't check, `PARSE` into a type it doesn't take (10761),
the warning names 422 and the module is refused all the same. So too for a `FOR BROWSE` after a set operation that sets a variable,
`SELECT @a = 1 UNION ALL SELECT 2 FOR BROWSE`: the server gives 141, which haruspex doesn't check, and the warning names 198.

**Documents.** Where a document is a subquery, a derived table, a CTE or a view's or inline function's own query, the server checks it
at `CREATE`:

- `AUTO` nests by the tables of its `FROM`, and is refused where there is none (6800 for XML, 13600 for JSON): no `FROM`, or only
  built-in rowset functions. A view, a derived table, `VALUES`, a CTE, a table variable and a function of the project are tables.
- `FOR JSON` gives each column a key, so each needs a name (13605). `PATH` splits a name at its dots: an empty part is refused
  (13603), and so is a key that two columns share, or that nests beside columns of another object (13601), compared exactly
  whatever the collation. `AUTO` takes a name twice, and a dotted one as it is.
- They come in that order, 13605 before the first of 13603 and 13601 in the columns' order, all after what the query holds and
  before its relation's own columns.

A statement's own document is checked only when it runs: the server creates the procedure, and it fails there
(`A_statement_s_own_document_is_checked_when_it_runs_and_a_view_s_at_create`). So nothing is warned of, and the result is unknown as
before. `TYPE` is the exception: `FOR XML AUTO, TYPE` over no table is refused at `CREATE`.

`JsonPathKeys` decides the keys for the object inference types and for the refusal, so the two can't differ. `ForQueries` decides
what is a table from the text alone. A rowset function the level lacks is a missing object, so nothing is said where the level lacks
it or isn't known; nor where a column's name isn't known, or is one a deployment changes.

**At which levels.** All hold at every level from 100 to 170 (observed: `A_document_is_refused_alike_at_every_level`,
`What_the_server_refuses_as_it_parses_is_refused_alike_at_every_level`), so an unknown level changes nothing but for a
rowset function's. At a level outside those, nothing is said.

**Left out.** `FOR XML` and `FOR JSON` on a cursor's query or a `SELECT INTO` (6819, 13602), `FOR XML EXPLICIT` over columns it can't
read (6801), `FOR XML AUTO` with a column without a name (6809), `FOR XML RAW` with a name twice (6810) and an attribute after an
element in `FOR XML PATH` (6852) are refused too, and aren't checked: a value or a view's own query with one is typed.

A view or function refused for an error haruspex doesn't check, these among them, counts as created. The server then creates a
procedure over it, deferring the statement, whatever else that statement has wrong. So for a refusal found as the module is bound, such as
6800 or 13601, the warning that the procedure can't be created is untrue: it's created, and fails when it runs (208). This was so
before for a derived table's columns (8155). 422 and `FOR BROWSE` are found as the text is parsed, so theirs stay true. Each refusal
checked narrows it, and it stays for any that isn't.

**Alternatives.**

- *Warn of any CTE a statement doesn't read.* Most of those are created, so it would be untrue.
- *List what saves the `SELECT`, and refuse the rest.* Shorter, but a kind of expression not observed would be said to be refused.
