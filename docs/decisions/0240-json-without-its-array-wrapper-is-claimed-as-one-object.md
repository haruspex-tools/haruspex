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

**What counts as one row.** What the result's cardinality counts, with three differences, each of which leaves a warning out and changes no
claim:

- A whole key compared with `=` gets no warning though the table is read `WITH (NOLOCK)` or at `READ UNCOMMITTED`. Such a read can return a
  row twice, so the cardinality stays `many`, but the SQL already does what the warning would ask for.
- A CTE whose query returns one row at most is one row here. The cardinality of a query over a CTE is still `many`, which claims less.
- Under `AUTO` only the outermost table has to be one row, since the others' rows nest inside its object. It has to be one row for the
  whole result: a table on the optional side of an outer join, or one that `CROSS APPLY` reads for each outer row, gives several objects.

**Where nothing is said.** Text joined to other text, directly or through a variable, since `'[' + @rows + ']'` is an array of every row.
Nothing checks that the other text is brackets, so a warning can be missing there. `ISJSON` and `IS NULL`
only ask about the text.

**Alternatives.**

- *Make the result unknown.* It would take the type from procedures that are right, for a failure the caller sees at once.
- *Claim one object or several.* No JSON type describes `{…},{…}`, so there is nothing to claim.
- *Say nothing where the text goes to a caller, and warn only for the readers in SQL.* The caller's error comes only when the data has a
  second row, which is late to learn it.
