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

## A name of a table that has no row there

A `MERGE`'s `INSERT` was read over its target and its source together, though the server reads it over the source alone, and a `WHEN NOT MATCHED BY SOURCE` action over the target alone. So a value that names the other table (4104) was typed, or
refused for its type (206). Each is now read over the table that has a row, and such a name refuses the module.

What the server says first, observed over 70 forms of `WHEN` through six kinds of target and source, and over such names beside other errors with the columns varied:

- Beside another error of what an action's values read (an operator's 206, a `CAST`'s 529, a function's 8116), in the same action or another, either may be first. It goes by which columns the actions write, and that order isn't worked out. So
  the one named may not be the first, though its number is right for what it names ([decision 0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md)).
- A name comes before any value that its column can't store, and after an error in the `ON` or in a `WHEN`'s condition, or a column set twice. It is named in that order.
- A name that no table there has (207), another number of values than of columns (109, 110) and a condition that reads the table with no row (5333, 5334) come before it. Of these haruspex says nothing, and it names the error that comes after them.
  So it does after a `SET` of a column that the target lacks and the source has (207).

Nothing is said where the server may create the module:

- where a table that is read may have a column of the other table's name, since `q.STSrid` is then a property of the column `q`;
- of a method, since the server takes `q.g.STNumPoints()` of the target `q`;
- where the target is a temporary table. Over a missing source, by a synonym too, the server creates the module and the statement fails, so the message says that either may be.

Two tables of one name in two schemas, neither with an alias, are refused for that (5318), and nothing is said of what reads them.

*Alternative: claim the 207 too.* A missing column of a write is given no error today, and [HAR2110](../diagnostics/HAR2110.md) speaks of the others.

**In the code:** `AcceptedQueries.Alone`, `WarningLog.OfOneCaller` and `ExpressionsAtCreate` in `Haruspex.SqlServer.Inference`, and `Binder.HiddenIn` in `Haruspex.SqlServer.Semantics`. Tested by `RefusedObjectTests` and `SettledWarningTests`, and
observed in `RefusedQueryObservationTests`, `TableFunctionObservationTests` and `MergeReadObservationTests`.
