# A set operation is refused by the type each column takes

**Date:** 31 Dec 2026

**Decision.** Where the columns of a `UNION`, an `INTERSECT` or an `EXCEPT` can't be converted to one type, or can't be compared, the error named is the one SQL Server gives first. It depends on the type
each column takes, on which operation it is and on whether it is inside another. Where that isn't known, the message says "or another for the same values".

**Context.** The check looked for a value of a type that can't be compared, and named 5335 for it. But the server compares only once a column has one type, which may be another value's. `text EXCEPT uniqueidentifier`
is refused with 206, as a `text` doesn't convert to a `uniqueidentifier`, and nothing is compared. Of 5,184 pairs of types and operations, 164 were given another number than the server's. A number the server
doesn't give for what the warning names is an untrue claim ([decision 0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md)).

**The type a column takes** is that of the highest rank among its values, in all the queries of a chain (observed on SQL Server 2025: `SetOperationOrderObservationTests`, every pair of 36 kinds of value). The rank is the published
[data type precedence](https://learn.microsoft.com/sql/t-sql/data-types/data-type-precedence-transact-sql), with these differences:

- `json` is first and `xml` second, above `sql_variant`, which the list puts above `xml`.
- The types of the CLR (`geography`, `geometry` and `hierarchyid`) come next. They rank alike, and the first one written is taken.
- `varbinary(max)` ranks above `varbinary(n)`, and a `vector` beside the second, where the first one written is taken. `binary(n)` ranks below both. Of two vectors the longer one is taken.
- A `vector` beside a string becomes a string.

**What comes first.**

| Operation | In order |
|---|---|
| `UNION` | column by column, a type that can't be compared (5335) or collations that conflict (468); then the conversions (206, 257 and 42204) |
| `INTERSECT`, `EXCEPT` | collations that conflict (468); then the conversions; then the first column that can't be compared (5335) |
| an `INTERSECT` or `EXCEPT` inside another of the two | the same, but the types have errors of their own: 402 for `text`, `ntext` and `image`, 403 for `geography` and `geometry`, 8117 for `vector` |
| `UNION ALL` | the conversions; it compares nothing |

- **Conversions go query by query,** and through each query's columns in turn. So in `SELECT i, d … EXCEPT SELECT t, u …` the first query's second column comes before the second query's first.
- **Vectors of two lengths** are refused (42204) where the shorter one stands, as any other conversion is.
- **An operation inside another** is refused before anything of the query after it is looked at, over a missing table too: `text EXCEPT text EXCEPT SELECT ABS(d) …` gives 402. `INTERSECT`s of `INTERSECT`s are one operation, with
  brackets or without. An `xml` or a `json` inside isn't refused there. It is left to the operation around it, which refuses it once its own conversions are done.
- **In a `UNION ALL`, a collation conflict (457)** is found as the first query's column is converted. So only a value of that query, in a column before it, can come first.

**What is said with less certainty.** The module is refused in each case, but the message says that it may be for another error, as in "error 5335, or another for the same values":

- A column with a value whose type haruspex doesn't know, which may be the one the column takes.
- An operation with another inside it that has such a column. The inner one is refused first, if it is refused, and before the query after it too. A type inside it that can't be compared, but a `vector`, still refuses the module.
- A `vector` beside a `binary(n)` or a `varbinary(n)`. A view was seen to give another error than a procedure, by the lengths of the two.
- A `vector` beside a string and something of another type.
- Two or more strings beside something of another type, where their collations conflict or one isn't known, though the column takes neither.

**What goes unsaid.** `UNION ALL` refuses vectors of two lengths too (42204), and haruspex doesn't look for that. Where a conversion comes after it, the conversion is said, with "or another for the same values".

**Alternatives.** Naming both errors, "206 or 5335", was what was said beside a type that isn't known. It left out the errors of an inner operation, and one phrase for every such doubt is easier to read. Correcting the
rank for `CASE`, `COALESCE` and `VALUES` as well was left out, since only set operations were observed at this depth.
