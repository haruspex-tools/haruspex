# A table type's `json` or `vector` column is JSON text, as its parameter is

**Date:** 10 Dec 2026

**Amends** [decision 0188](0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md), under which a table type with a
`vector` or `json` column stayed unknown. Amended by
[decision 0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md): a `json`
column's text, unchecked under this record, is now checked for what the server was seen to refuse, as a `json` parameter's is.

**Decision.** A table type's column of `json` or `vector(n)` has the type a procedure's parameter of that type has: `json-text`
with no `content` for `json`, and for `vector(n)` `json-text` whose `content` is the array of exactly n non-null reals, each within
±340282356779733623858607532500980858880, that 0188 gives a parameter. The row's field has the same type, nullable only where the
column takes NULL. A table type's column may now hold JSON text as well as a scalar, so the IR's column `type` is either, and a
document in which a column is JSON text is labelled 0.49, as no release has carried that label
([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)).

- **The Zod row checks and sends it as a parameter of its type is.** A `vector(n)` column's array is checked and becomes
  `JSON.stringify`'s text, so the row's exported type, and the parameters' of a procedure that takes it, is `z.input`; a test
  holds a column's schema equal to a parameter's. A `json` column is a string, its text checked as a
  `json` parameter's is (decision 0203).
- **The JSON Schema row describes the value as it is sent**: a string with `contentMediaType` `application/json`, and for a
  vector a `contentSchema` of the array.
- **The mssql function declares the column `sql.NVarChar(sql.MAX)`**, as it sends any JSON text. The function binds what the
  schema gives, so a vector reaches the table already text.
- **Fit and combination treat the column as a parameter of its type.** A vector of other dimensions, or a column that became
  NOT NULL, is refused; a `json` column that became `nvarchar(max)` is refused and reported as one that can't be bridged, as a
  `json` parameter that did so is.
- **What stays unknown, each with its reason**: a type with an identity, computed or `rowversion` column, as before (no row can
  be sent); a `vector(n, float16)` column, which SQL Server refuses in a table type (195) unless the database's preview features
  are on; and a column of an alias type of `json` or `vector`, which SQL Server refuses to create (13657, 42212; 222 or 102 on 2022), so no database
  holds one.

**What the claim rests on.** Observed on SQL Server 2025 RTM-CU10 at compatibility levels 160 and 170, alike, through mssql
12.7.14 over tedious 20.3.9, with each column declared as the generated function declares it (`TableTypeJsonObservationTests`):

- The server parses each row's text as it parses a parameter of the column's type and refuses a row with that parameter's
  error, then 8061, while binding: the procedure's body never runs, and one refused row fails the whole call. A `json` column
  takes the text of an object or an array; a scalar at the top or text that isn't JSON is 13609, nesting past 128 levels 13645,
  and 1e37 or a number of 39 digits is 1007 (decision 0203 gives each limit). A `vector(3)` column refuses as 0188's
  parameter does: 42204, 13671, 13670, 13609 and 42241.
- A nullable column takes SQL NULL; a NOT NULL one refuses it, 515 then 8061. The JSON text `null` is 13609 in a `json` column
  and 13670 in a `vector` one. A vector column's schema never sends it, and a `json` column's refuses it too
  (decision 0203).
- Text sent as `nvarchar` or `varchar` of any length that holds it, `ntext`, `xml` or `nchar` is taken; a declared length too
  short is 8037 and `text` is 206. Sent as `varchar`, a character its code page can't hold is stored as `?` without an error, so
  the function sends `nvarchar`, and an end-to-end test sends text outside every code page. The driver refuses `varbinary`, `float`, `int` and a JavaScript array in a cell itself, and
  sends nothing.
- The generated row schema's verdict on a vector column is the server's on every value tried, nullable and NOT NULL: each edge
  of the range, `-0`, numbers too small for a `real`, the refusals, and 200 numbers drawn with a fixed seed
  (`The_row_schema_s_verdict_on_a_vector_column_is_the_server_s`). Through the generated functions a row with a `json` value,
  a vector of 1998 of the longest numbers and a null in a nullable vector column reaches the server, and a null in a NOT NULL
  vector column, or a vector the server would refuse, is refused before any connection (`MssqlFunctionTests.JsonColumns.cs`).
- **A refused table-valued parameter ends the caller's transaction**, whatever its column refused: a vector's 42204 or 42241, a
  `json` column's 13609, and an `int` column's 515 alike. `@@TRANCOUNT` is 0 afterwards and what the transaction wrote before is
  gone; through SqlClient the errors are the value's, then 8061, then 3621, and through mssql the next request on the
  transaction fails with `ENOTBEGUN`. This holds for any table-valued parameter, not only a JSON one, so a caller that sends rows
  inside its own transaction learns of a refusal by losing the transaction.
- SQL Server creates `vector(1998)` in a table type and refuses `vector(1999)` (2717); refuses a `json` or `vector` column in a
  key (1750); and creates a CHECK on a `json` column and `json NOT NULL DEFAULT '{}'`.

**Context.** Decision 0188 typed a `vector` parameter and left the column unknown, since the IR's table type held a scalar
column only. No corpus or DACPAC haruspex measures has a table type with a `json` or `vector` column. The
design was decided on 10 Dec 2026, choosing the value over the text and an unchecked `json` column.

**Alternatives.**
- *Take the vector column's text*, as a result hands it over. Rejected as 0188 rejected it for the parameter: the schema would
  have to parse text as the server does, and a column and a parameter of one type would read differently.
- *Check a `json` column's text in the schema* (is it JSON, an object or an array, nested 128 levels at most). It would leave the
  numbers the server refuses unchecked, and a `json` parameter is unchecked today; the two are settled together
  ([decision 0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md) settled them).
- *Keep the type unknown.* Its parameter could then only be left out, though the server takes its rows exactly as it takes
  parameters haruspex already types.

**Reason.** The column now says what the server takes, with the nodes a parameter of its type already uses, so every emitter
and reader handles it as it handles that parameter.

**In the code:** `TableTypes.ColumnType` and `TableTypes.Rows` in the inference; `IrTableColumn.Type`, `IrJsonReader.TableColumn`
and `IrDocument.FirstInferredContent` in the IR; `ParameterLowering.TableRow` in the Zod emitter; `JsonSchemaLowering.ObjectType`;
`DriverTypes` in the mssql emitter, unchanged.
