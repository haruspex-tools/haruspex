# A table row's text is sent as nvarchar

**Date:** 31 Dec 2026.

**Decision.** A generated function declares each `char(n)` and `varchar(n)` column of a table-valued parameter's row to the driver as `sql.NVarChar(n)`, or `sql.NVarChar(sql.MAX)` past 4,000,
whatever the column's collation is.

- **Everything the column can hold arrives**, whatever the database's code page is.
- **A character the column can't hold arrives as the nearest one its code page has**, or as `?` where it has none, without an error, as a `varchar(max)` column's does. `Ω` sent to a column of a Western
  European collation arrives as `O`. The nearest may be a quotation mark, `;`, `%` or `\`: `ʼ` (U+02BC) arrives as `'`. That matters to a procedure that builds SQL, a `LIKE` pattern or a path from the
  column's text.
- **A value that takes more bytes than the column holds is refused** (2628, or 8152 below compatibility level 150 or where the database has `VERBOSE_TRUNCATION_WARNINGS` off), with the driver's own settings. Blanks at its end are the exception: those past the
  length are cut off without an error.
- **With the driver's `enableAnsiWarnings: false`, such a value is cut short without an error.** Only a column whose bytes the schema can't count is open to it: one of a double-byte collation, or one whose
  collation the project doesn't declare.
- **A parameter of its own is sent as its declared type**, `sql.VarChar(n)`. Its collation is always the database's, so it loses only what that code page lacks, nearly always to `?`.

**Context.** For `sql.VarChar` the driver writes the text in the database's code page, and a character that page lacks is `?` before the server sees it. The server then converts the text to the column's
collation. So a character had to be in both code pages, and `日本` was lost in a Western European database even where the column was UTF-8. The conversion also came after the server had held the text to its
declared length: four `é` sent to a Chinese `varchar(4)` in a Western database arrived as two with no error. As `nvarchar` the text is converted once, by the server.

Observed on SQL Server 2022 and 2025, in a database of a Western, a UTF-8 and a double-byte collation (`MssqlFunctionTests`):

| What | Observed by |
|---|---|
| Everything a column holds arrives | `A_table_row_s_text_keeps_every_character_its_column_can_hold_whatever_the_database_s_code_page` |
| The nearest character may be a quotation mark, `;`, `%` or `\` | `A_character_a_row_s_column_lacks_arrives_as_its_nearest_which_may_be_a_quotation_mark` |
| Too many bytes are refused, but for blanks, and cut with the option off | `A_row_s_text_of_too_many_bytes_is_refused_but_for_blanks_and_cut_where_the_driver_turns_warnings_off` |
| A column longer than 4,000 | `A_row_s_text_past_4000_characters_arrives_whole` |
| A key compares what arrives | `A_row_s_key_compares_the_characters_that_arrive` |
| Sent as `varchar`, a value may be cut | `A_row_s_value_outside_its_column_s_type_is_changed_without_an_error` |

The nearest characters are the server's, and 2022 and 2025 differ in a few.

**Alternatives.**
- *Only the columns of a UTF-8 or a double-byte collation.* A Greek column in a Western European database would still lose `Ω`, and one of an undeclared collation would need a rule of its own. It would keep `?`
  in a single-byte column, which shows that something was lost where a nearest letter looks right.
- *Refuse a character the column lacks before it is sent.* It needs the collation, which many projects don't declare, and tables of code pages in the generated code. It can be added later where the collation is known.
- *Send parameters as `nvarchar` too.* They lose nothing that their column could hold but a few control and private-use characters, so all they would gain is the nearest character in place of `?`.

**What it costs.** ASCII text takes two bytes a character on the wire in place of one. The column inside the procedure is as it was: its type, its collation, and the padding of a `char`.

**In the code:** `DriverTypes.OfColumn` and `FunctionPlanner.Table` (mssql), `SentTextNotes` (the comments of the Zod and Valibot modules), `SentScalars` (JSON Schema), `ScalarNotes` (plain types).
