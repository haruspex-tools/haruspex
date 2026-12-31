# A claim covers only the strings, calls and names that meet

**Date:** 31 Dec 2026

**Decision.** A claim about what a query, a call or a write does rests on what SQL Server reads together there, and not on all that the same module holds.

## Strings of two collations

A view or inline function surely exists only where its strings that meet have one collation ([decision 0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md)). It was asked of all the strings of the module, so
a procedure with an error of its own over `SELECT id, first, last FROM dbo.person`, where `last` has a `COLLATE`, got no warning, though the server creates the view and refuses the procedure.

Strings meet inside one of these, and none meets a string of another:

- an item of the select list, of `GROUP BY` or of `ORDER BY`;
- a condition of a `WHERE`, a `HAVING` or an `ON`, each that `AND` joins by itself;
- an argument of a table function. The arguments of a built-in function meet: `CHARINDEX(a, b)` is refused (468), and so is `CONCAT(a, b)` (451);
- one column of a set operation, by its place and not its name, over all its queries: `SELECT a, b … UNION SELECT b AS a, a AS b …` is refused (468).

A derived table or a CTE is read by itself. A subquery in an expression is part of that expression: `a IN (SELECT b …)` is refused (468), with a derived table inside it too.

Where strings of two collations meet, or the collation of one isn't known, the view is in doubt as before. That costs a warning over some that the server creates, such as `a = 'x' OR b = 'y'` and `ISNULL(a, b)`.

Every form was run on SQL Server 2022 and 2025. They are among `ModuleForms`, and views made at random read a column of a second collation (`RefusedQueryObservationTests`).

*Alternative: list only the refused forms, as `CollationRefusals` does.* A form it doesn't know would then give an untrue warning.

## A path that one call's JSON lacks

A table function is read for each call with that call's arguments, and so is a procedure with its caller's temporary tables. [HAR2102](../diagnostics/HAR2102.md) said of `JSON_VALUE(@j, '$.b')` in such a body that it "is always NULL", though
only one call sent JSON without the key, and another gets its value.

The warning stays, at the same place, and speaks of "at least one call", which is true of one call and of all. It says "always" where the body gives the same warning with nothing known of its caller: a function is read once more so, only where it
has such a warning, and a procedure is walked by itself in any case. A procedure that isn't selected isn't walked by itself, so a path over its own JSON is said to fail for "at least one call" where a caller with a temporary table reaches it, which is
true and says less.

*Alternatives: count the calls.* The number would say nothing more of what to correct, and a call through another function has none that is plain. *Give the warning at the call.* The path is in the function, and a function that passes its argument on has several calls to choose from.

**In the code:** `AcceptedQueries.Alone` and `WarningLog.OfOneCaller` in `Haruspex.SqlServer.Inference`. Tested by `RefusedObjectTests` and `SettledWarningTests`, and observed in `RefusedQueryObservationTests` and
`TableFunctionObservationTests`.
