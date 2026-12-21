# What else SQL Server refuses at CREATE refuses its module

**Date:** 21 Dec 2026

**Decision.** A module whose text SQL Server refuses for a `WITH` that defines a CTE for a `SELECT` of values alone (422), or for a
`FOR BROWSE` anywhere but on a `SELECT` statement that returns its rows (176, 198, 171, 16907 and 114), never exists. What reads it
is unknown and it gets [HAR2109](../diagnostics/HAR2109.md), as
[decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) gives the constructs a level
refuses. The server refuses both as it parses the text, so the refusal is sure whatever the module names, and takes its place in
the text's order among the others found then.

**Context.** Each was typed: a procedure returned the row of a `SELECT` the server never compiles, and a view its columns over a
derived table with a `FOR BROWSE`. Observed on SQL Server 2025 at compatibility 100, 160 and 170
(`BindingObservationTests.RefusedParsed.cs`).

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
the warning names 422 and the module is refused all the same.

**At which levels.** Both hold from 100 to 170, so an unknown level changes nothing. At a level outside those, nothing is said.

**Alternatives.**

- *Warn of any CTE a statement doesn't read.* Most of those are created, so it would be untrue.
- *List what saves the `SELECT`, and refuse the rest.* Shorter, but a kind of expression not observed would be said to be refused.
