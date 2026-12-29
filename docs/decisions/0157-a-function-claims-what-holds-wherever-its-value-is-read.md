# A function claims what holds wherever its value is read

**Date:** 30 Nov 2026

**Decision.** Each built-in function added in this batch is typed from what SQL Server 2025 was observed to give, and claims a
fact only where the fact holds at every place its value can be read: in a row, through a driver, and written into JSON by
`FOR JSON`. So `FORMAT` is `nvarchar(4000)` with no set of values, `RAND` is `float` with no range, `CHECKSUM` and
`BINARY_CHECKSUM` are `int` never null, `ISNUMERIC` and `JSON_PATH_EXISTS` are `int` from 0 to 1, `JSON_MODIFY` is JSON whose
content is unknown, `UNISTR` keeps its string's length, and the fuzzy-matching functions have the ranges observed and documented,
`JARO_WINKLER_DISTANCE`'s a `float`'s from 0 to 1. `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` are table sources of fixed columns,
never null, with no key. A call the server refuses, when the procedure is created or when it runs, is not
modelled where inference can see the refusal (an argument's type, the NULL literal); where the refusal rests on what inference
doesn't read (the columns `CHECKSUM(*)` covers, the collation `UNISTR` needs of a `varchar`, the Windows collation the
fuzzy-matching functions need), the call is typed as where it is accepted.

**Context.** Observed on SQL Server 2025 RTM-CU10 (`FunctionObservationTests.Formatting.cs`):

- `FORMAT` is `nvarchar(4000)` whatever it formats, NULL for a NULL value and for a format it can't apply; a NULL format is the
  default one, and a NULL or unknown culture an error. Without a culture its text follows the session's language.
- `RAND` is `float`, NULL only for a NULL seed; a seed past `int` overflows, NULL under the caller's options. Over two
  hundred thousand seeds its values were from 0 and below 1. The server computes it once for each call in a query.
- `CHECKSUM` and `BINARY_CHECKSUM` are `int`, never NULL, of NULL arguments too; `ISNUMERIC` is 0 or 1, and 0 for NULL.

And in `FunctionObservationTests.JsonPathsAndUnistr.cs`:

- `JSON_PATH_EXISTS` is 0 or 1, NULL only for a NULL document. `JSON_MODIFY` is `nvarchar(max)`, or `json` of a `json` document,
  NULL only for a NULL document, nested as JSON by `FOR JSON` as `JSON_QUERY`'s result is.
- `UNISTR` is its string's type made varying, of its length; of a `varchar` it needs a UTF-8 collation, refused when the procedure
  is created otherwise (9844).

And in `FunctionObservationTests.FuzzyMatching.cs`: `EDIT_DISTANCE` is `int` from 0, the similarities `int` from 0 to 100, and
`JARO_WINKLER_DISTANCE` `float` from 0 to 1, each NULL only for a NULL argument, at every compatibility level and with
`PREVIEW_FEATURES` off. They refuse a SQL collation (9847), the shared test database's among them: a procedure that makes such a
call is created, and fails when it runs.

And in `FunctionObservationTests.RegularExpressionTables.cs`: `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` have fixed columns,
none of them NULL; a NULL argument gives no rows; each call numbers its rows from 1, so under `APPLY` a number repeats across
the outer rows; `substring_matches` is `json`; and both need compatibility level 170.

**Alternatives.**
- *Give `RAND` its range, from 0 inclusive to 1 exclusive.* The IR can state it (an exclusive bound), and it is what the engine
  gives. But a `float` read through `FOR JSON` is written with 16 significant digits, so a value below 1 may be read back
  as 1, outside the bound; a range from 0 to 1 inclusive would survive that rounding, but is not what the engine states.
- *Give `FORMAT` the values a literal format allows.* Its text depends on the session's language and the culture's data, which
  the project doesn't fix.
- *Type the content `JSON_MODIFY` gives, from the document's shape and the value written.* A later step: the content is
  unknown, with the reason, as a `json` column's is, which claims nothing false meanwhile.
- *Leave `UNISTR` of a `varchar`, and the fuzzy-matching functions, unknown unless the collation is known to be one they take.*
  Inference doesn't track an expression's collation, and a folder of scripts doesn't say the database's, so this would give up
  nearly every such call to guard against one the server never creates.
- *Give `JARO_WINKLER_DISTANCE` no range, as `RAND` has none.* Its bounds are inclusive, 0 and 1, which rounding to 16 significant
  digits can reach but never cross, so they hold wherever the value is read, unlike `RAND`'s exclusive 1.
- *Key `REGEXP_MATCHES` by `match_id` and `REGEXP_SPLIT_TO_TABLE` by `ordinal`.* Each is unique within one call, but not across
  an `APPLY`'s outer rows, where the call is made again; a key would need to say which, and none is claimed.
- *Check the columns `CHECKSUM(*)` reads.* Possible, but a table holding a column it refuses makes a procedure the server
  doesn't create, or one that fails when it runs, so the check would only turn a claim about nothing into an unknown.

**Reason.** A fact in the IR is read wherever the value goes: a schema checks it in a row and in JSON alike. A bound that one
of those readings can cross is a claim the server can break, so it is left out, and the type and nullability, which every
reading keeps, are claimed in full. Where a call can't run, nothing typed of it is ever compared with a value, so typing it as
where it runs claims nothing false and keeps the common case working.

**See also:** [built-in functions](../built-in-functions.md), "Formatting, checksums and tests"; [decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md).
