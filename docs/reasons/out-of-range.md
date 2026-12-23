# The null rule `out-of-range`

A null rule, `IrNullRule.OutOfRange` in the IR's model. A value may be null, or a result missing, because a function given an index, code or position outside what it reads, or a name or id that resolves to nothing the caller can see, gives null.

## What it means

It is given an argument outside the range it reads, an index, a code, a position, a count or a length, for which it gives NULL rather than an error: a `CHOOSE` whose index may be below 1 or above its count of values, or a string function such as `CHAR` of a code past 255, `ASCII` of an empty string, `STR` of a length of 0, or `STUFF` at a start past its string's end. `QUOTENAME` gives NULL for text that holds the character U+0000, which a string's type doesn't rule out. A name or an id is such an argument too (worded so since 5 Dec 2026, with no change to the format): a lookup gives NULL for one that resolves to nothing, or to something the caller isn't allowed to see. `DB_NAME(id)` and `IDENT_CURRENT` used it so already, and the catalogue functions (`OBJECT_ID`, `OBJECT_NAME`, `COL_LENGTH`, `OBJECTPROPERTY` and the rest) do now. Neither the project nor the procedure's text rules it out, even for an object the project defines: it may be dropped, renamed or moved when the procedure runs, or hidden from the caller ([decision 0174](../decisions/0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md)).

A column with nothing to look up is one too: `TEXTPTR` gives NULL for a `text`, `ntext` or `image` value that has no text pointer, one
never written or one on another server, so its detail says so.

## What it rests on

Observed against SQL Server in `Char_is_char_1_and_null_outside_0_to_255_and_overflows_past_int` (`FunctionObservationTests`), for a
name or an id in `Db_name_is_nvarchar_128_never_null_for_the_current_database_and_null_for_an_id_the_caller_cannot_see`,
`A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument`,
`A_lookup_is_null_for_an_object_the_caller_cannot_see` and `A_lookup_is_null_for_an_object_hidden_from_an_invented_login_through_execute_as`,
and for a text pointer in `Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null`.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
