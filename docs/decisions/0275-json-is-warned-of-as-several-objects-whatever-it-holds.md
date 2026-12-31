# JSON is warned of as several objects whatever it holds

**Date:** 29 Dec 2026

**Decision.** [HAR2111](../diagnostics/HAR2111.md) is given wherever `FOR JSON … WITHOUT_ARRAY_WRAPPER` may write more than one object, whether or not haruspex knows what the objects
hold. Where that rests on something haruspex doesn't know, such as whether an aggregate is the query's own, no warning is given, since one that may be untrue is worse than none.
A query that SQL Server refuses is left out, since it never writes any JSON:

- one that `FOR JSON` itself refuses, whatever is known of its values: a column without a name, an alias that `PATH` can't place, a `*` over unknown columns beside another column
  under `PATH`, whose names may be the same, a column that is surely a `geography` or `geometry`, `AUTO` over no table, or over a `UNION` whose first query reads none;
- one in a statement that reads a column which isn't there, or in a procedure refused for one, which [HAR2110](../diagnostics/HAR2110.md) or an unknown reports;
- one in a statement with a rowset function in it that is refused for what it is given, or that the declared compatibility level doesn't have: a string or a step of 0 for
  `GENERATE_SERIES`, a number or an ordinal of 2 for `STRING_SPLIT`, `OPENJSON` below 130. A `NULL` is no number: the server takes it for a string. A call refused only for the types one
  caller gives a temporary table refuses the statement for that caller alone, so the query is warned of;
- one in a view, function, procedure, trigger or query file that haruspex knows SQL Server refuses as a whole, which [HAR2109](../diagnostics/HAR2109.md)
  reports.

**Context.** The IR says that such a result is JSON even where its content is unknown, and
[decision 0240](0240-json-without-its-array-wrapper-is-claimed-as-one-object.md) accepts that claim because of the warning. The warning was left out where the content was
unknown, so the claim stood alone. Two rows of `SELECT 0 AS c … FOR JSON PATH, WITHOUT_ARRAY_WRAPPER` under `WITH XMLNAMESPACES` are `{"c":0},{"c":0}`, and nothing said so.

**How the rows are counted where the query isn't modelled.**

- **`WITH XMLNAMESPACES`**: as without it, since only XML reads the prefixes. A lookup by a whole key gets no warning. The statement's types stay unknown.
- **`GROUP BY ALL`**: as many as it reads, unless `TOP` or `FETCH` bounds it. It returns the groups that the `WHERE` leaves empty too, so a key that the `WHERE` compares proves nothing.
  The columns of such a query are now looked for as any other's are, so HAR2110 is given for one that isn't there.
- **An aggregate without a `GROUP BY`**: one, over a table the project doesn't have too. SQL Server takes an aggregate for the innermost query that has a column in it, so one in a
  subquery or a derived table can be the query's own. Where it reads the query's column and can't be its own, as in `CROSS APPLY (SELECT MAX(e.b) AS x)`, the query is refused (4101,
  8124, 147, 1015). So one anywhere in the query that reads, or may read, a column of the query's own is enough to leave the warning out, whatever else it reads. `(SELECT MAX(a) FROM missing …)` inside another query gets no warning, though `a` may be the outer
  query's column, which gives an object for each row of `missing`.
- **A derived table or CTE that is itself `FOR JSON`**: as a subquery.
- **A call that never returns a row**, because it is refused, fails or has nothing to read: none. This serves the warning alone, and no claim of a type, a NULL or a number of rows uses it. `OPENJSON` with what surely isn't a path, such as `1` or `N'a'`, fails at the first document that isn't NULL (13607), and gives no row for one that is.
  `STRING_SPLIT` does the same with a separator that isn't one character (214), and the `REGEXP` functions with a flag there isn't (19303); a NULL string has no pieces, and a NULL pattern matches nothing. A path that haruspex doesn't read isn't always one the server refuses: it takes a tab or the end of a line where it takes a blank, and a blank after the dot, so all
  white space is left out before a path is held against it. Only a constant tells: a variable
  may hold what the function takes. A pattern that isn't a regular expression fails too (19308), but haruspex doesn't read patterns, so the query is warned of. `STRING_SPLIT` with a NULL separator under `OUTER APPLY` is warned of too, though it fails (214) even over a NULL string, since the call never runs where nothing reads its columns.
  So a query that reads one returns nothing or fails, unless the call is on an outer join's optional side,
  where a NULL keeps the row, or an aggregate without a `GROUP BY` gives a row over none. `GROUP BY ALL` keeps the groups its `WHERE` rejects, but has none where `FROM` gives no row, and neither has `GROUP BY ()`. A `UNION` with such a query is as many rows as its other one.
- **A body's own table that a statement may have changed in a way that isn't followed**: any number. A trigger may have added a row, as in `A_table_not_followed_may_hold_one_row_or_two`.
  After `BEGIN TRAN; INSERT …; ROLLBACK; INSERT …` there is one row, and the query is warned of all the same: the message says that there may be more, not that there are.
  The procedure's results are unknown in both, so the warning is all that is said of them.

**Alternatives.**

- *Make the encoding unknown as well.* A caller would lose the parsing of every such result, right or wrong, for want of a warning.
- *Claim one row of an aggregate over a table the project doesn't have.* It would be true, and it changes claims, which this decision doesn't: the count is the warning's own.
- *Warn of every query whose content is unknown.* One of a single row, such as `TOP (1)`, would be told to do what it does.

**In the code:** `Typer.MayBeSeveral`, `Typer.WithCtes`, `RowsetCalls` and `Cardinality.GivesNoRow`; tests in `SeveralObjectsTests` and `SeveralObjectsObservationTests`.
