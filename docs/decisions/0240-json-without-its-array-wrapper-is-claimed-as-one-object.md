# JSON without its array wrapper is claimed as one object, with a warning where it may be several

**Date:** 23 Dec 2026

**Decision.** A query `FOR JSON … WITHOUT_ARRAY_WRAPPER` is typed as one object, whether or not haruspex can prove that it returns one row at
most. Where it can't, the query gets a warning, [HAR2111](../diagnostics/HAR2111.md), which says what SQL Server writes for two rows and, where
a function of SQL reads the text, what that function makes of it.

**Context.** Over two rows SQL Server writes `{…},{…}`. Whoever wrote `WITHOUT_ARRAY_WRAPPER` meant one object, and often knows that there is
one row for a reason the source doesn't show. The claim was made without a word, and the first sign that it was wrong was an error in the
caller once the data had a second row. Observed on SQL Server 2025 (`SeveralObjectsObservationTests`).

**Why the claim stays.** Two rows can't be wrong without an error where a caller parses the text: it isn't JSON, so the parser fails before
any schema is applied. Readers in SQL are the exception. `json_query` and `OPENJSON` take the first object and drop the rest without an
error, and `json_value` reads the first alone. What they give is still an object of the claimed type, so the types hold, but rows are lost.
That is why the warning speaks of each reader in words of its own.

**What counts as one row.** What the result's cardinality counts, with seven differences, each of which leaves a warning out and changes no
claim:

- A whole key compared with `=` gets no warning though the table is read `WITH (NOLOCK)`, at `READ UNCOMMITTED` or `FOR SYSTEM_TIME AS OF`, in the query itself or in one it reads. Such a read can return a
  row twice, so the cardinality stays `many`, but the SQL already does what the warning would ask for.
- Nor does it where SQL Server may read the table by a scan, which can return the row twice too ([decision 0242](0242-a-scan-can-repeat-or-miss-a-row.md)): under a hint that scans; in a
  join or an `APPLY` by the key; in a subquery whose key is compared with a column of the query around it; for a call of a scalar function that reads a table; through a view or
  another name that has `TOP`, `OFFSET` or a window function; and over a table with a columnstore index or an indexed view. The warning is for a query whose author may have forgotten
  a key. Given for every join, it would teach people to ignore it. The README's assumptions say what a scan may do.
- The key may be compared with any expression that is one value for the whole query, such as `SCOPE_IDENTITY()` or `ISNULL(@id, 0)`, and with
  `IN (@id)`. The cardinality follows variables, literals and columns only. Either way the comparison has to leave the key as it is: a `varchar` key
  compared with an `int` can match several rows. Where the expression's type isn't known, a string key isn't taken to be fixed and any other
  is, so a warning can be missing for a `float`.
- A CTE whose query returns one row at most is one row here. The cardinality of a query over a CTE is still `many`, which claims less.
- A derived table, CTE, view or inline function has a key that a comparison outside it can fix: a key of one table inside it, where each row of
  that table meets one row at most of the others, or the columns of a plain `GROUP BY`. The cardinality takes a key only through a view or
  an inline function that reads one table.
- A temporary table or table variable that one statement filled, with one row at most, is one row, even if that was a lookup that a scan may repeat. The cardinality
  takes only one filled with one row whatever a scan does ([decision 0262](0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md)).
- Under `AUTO` only the outermost table has to be one row, since the others' rows nest inside its object. That needs a column of another
  table in the select list: an expression over one nests nothing. The outermost table has to be one row for the
  whole result: a table on the optional side of an outer join, or one that `CROSS APPLY` reads for each outer row, gives several objects.

**A filtered unique index is not one row.** A query that compares the index's columns and repeats its filter still gets the warning. The index
allows one such row at a time, but a read isn't one moment. With no hint, a query returned two rows when one left the filter and another entered it
during the read (observed: `A_filtered_unique_index_s_one_row_is_read_as_two_when_another_row_takes_its_place`). A read `WITH (NOLOCK)` can
repeat a row too, and so can a scan, and neither gets a warning, but there a whole key is compared, which the warning would ask for. Here none is.

**Where nothing is said.** Where the text is a part of an array: `'[' + @rows + ']'` is an array of every row. The literals before the text decide:
an open `[` is an array, and an open `{`, a key's colon or no bracket at all isn't, so `N'{"item":' + @row + N'}'` is warned of. After a value
that isn't a literal nothing is said, since it may have opened the array. A variable has to be used in an array only, so a message that
prints it doesn't hide the `SELECT` that returns it. `ISJSON`, `IS NULL` and functions that measure or cut the text only ask about it.

**Alternatives.**

- *Make the result unknown.* It would take the type from procedures that are right, for a failure the caller sees at once.
- *Claim one object or several.* No JSON type describes `{…},{…}`, so there is nothing to claim.
- *Say nothing where the text goes to a caller, and warn only for the readers in SQL.* The caller's error comes only when the data has a
  second row, which is late to learn it.
