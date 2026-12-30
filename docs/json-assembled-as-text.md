# JSON assembled as text

This page is a section of the [README of `Haruspex.SqlServer.Inference`](../src/Haruspex.SqlServer.Inference/README.md), whose file names and terms it uses.

The code is `Typer.JsonAssembled.cs`, `JsonAssembly.cs` with its reader (`JsonAssembly.Reader.cs`) and the pieces (`TextPiece`
and its kinds); the note is `JsonTextNotes.cs`. Before `json_arrayagg`, `json_array` and `json_object`, code built JSON by
joining text: `N'[' + coalesce(string_agg(convert(nvarchar(max), l.line_id), N','), N'') + N']'`,
`concat(N'["', string_agg(…, N'","'), N'"]')`, `'[' + concat_ws(',', case when … then '"retail"' end, …) + ']'`,
`concat('[', a.j, ',', b.j, ']')`, and objects, `'{"id":' + convert(nvarchar(max), o.id) + ',"status":"' + string_escape(o.status,
'json') + '"}'`, often inside `string_agg`. Where such text is read as JSON (`json_query`, `OPENJSON`, `JSON_VALUE`, a variable
or column that holds JSON, a function's result), it is typed exactly where the server guarantees its shape, and unknown, saying
why, everywhere else. Every rule is observed in `JsonAssembledObservationTests` ([decision
0084](decisions/0084-json-assembled-as-text-is-typed-where-each-element-is-one-json-value.md) for arrays and values,
[decision 0086](decisions/0086-a-json-object-assembled-as-text-is-typed-where-each-key-is-written-once-in-a-literal.md)
for objects).

- **Pieces.** What a string's text is made of is a fact of its value (`Value.Pieces`), stated by the rules that build strings
  and passed on by those that keep the text: a literal; a number converted to text (`NumberPiece`); text that needs no escape
  in quotes (`SafeTextPiece`); one JSON value (`JsonPiece`); `string_agg` (`ListPiece`) and `concat_ws` (`JoinedPiece`) of
  pieces; text that is one of several (`EitherPiece`: `COALESCE`, `ISNULL`, `CASE`, or a NULL that counts as empty); text cut
  short (`CutPiece`); and text that may be anything (`OpaquePiece`). `+` and `concat` join their operands' pieces, a scalar
  subquery, a conversion to a string type that loses nothing and adds no spaces, and a place that holds the JSON keep them, and any other rule
  drops them, which claims nothing ("Facts dropped by default" in [the guide](internals/05-values-as-a-lattice.md)).
  `JsonAssembly` reads the pieces where the text is read as JSON, as a parser reads text, each alternative apart, and joins
  what each holds. Its reader keeps a stack of the arrays and objects open, so one may open in a literal and close in a later
  piece, each inside the other, and an item of `string_agg` may be an object built as text; brackets that don't balance on a
  way make that way not JSON.
- **Elements.** An element is typed only where its text is exactly one JSON value: a literal; an integer, a decimal or a `bit`
  converted with no style, `money` with style 2 or 126 (written in full, a decimal with its scale and a leading zero, a `bit`
  as the number 0 or 1, observed: `A_number_converted_to_text_is_written_so`, and the same converted implicitly by
  `string_agg` and `concat`: `String_agg_and_concat_write_a_number_as_convert_with_no_style_does`); live JSON built as
  `nvarchar(max)` (a constructor, a `FOR JSON` subquery with its wrapper: `Live_json_in_plus_and_string_agg_is_its_text`);
  `FOR JSON … WITHOUT_ARRAY_WRAPPER` of one row at most, since of more rows its text is several values, which brackets make an
  array of (`A_for_json_fragment_without_its_array_wrapper_holds_every_row_so_in_brackets_it_is_an_array_of_them`); and a
  string in quotes whose text can't hold a quotation mark, a backslash or a control character: `string_escape(x, 'json')`, read
  back as x; a number, a date, a time or a `uniqueidentifier` converted to text; a value whose every value is known exactly and
  holds none of them; a literal. `money` with no style is rounded to two places, with style 1 it has commas (`[1,234.50]` is
  two numbers), and `float` and `real` keep six digits, so their text is not their value: outside quotes they are unknown.
- **An unescaped value in quotes is unknown.** A value `a","b` makes two elements, `a",1,"b` puts a number among the strings,
  and `a"]x` ends the array, after which `json_query` ignores the rest: each read succeeds and returns another shape (observed:
  `An_unescaped_value_in_quotes_can_make_more_elements_a_number_or_cut_the_array_short`). So it is unknown, naming the value.
- **Separators.** `string_agg`'s and `concat_ws`'s separator must be a literal comma, or `","` inside quotes. A NULL separator
  glues the items together (`String_agg_with_a_null_separator_glues_its_values_together`), so `[1,2]` becomes `[12]`.
- **NULL and empty.** `string_agg` over no rows, or over NULLs only, is NULL. `'[' + NULL + ']'` is NULL, but `[]` under
  `CONCAT_NULL_YIELDS_NULL` off, which the callers' sessions may set unless they are declared not to; `concat` and
  `coalesce(…, '')` make `[]`; `concat(N'["', NULL, N'"]')` makes `[""]`, one empty string, which the element type allows
  (`An_aggregate_over_no_rows_is_null_so_plus_is_null_concat_is_empty_and_quotes_in_concat_make_one_empty_string`,
  `With_concat_null_yields_null_off_plus_over_a_null_aggregate_is_empty_brackets`). So an array claims at least one item only
  where none of these can happen. `concat_ws` leaves out each NULL, so its elements are any subset of its values, none included
  (`Concat_ws_skips_null_values_so_quoted_literals_make_any_subset_and_none_makes_empty_brackets`). An item of empty text is not
  left out, but alone between the brackets it writes nothing, `[]`, which is JSON
  (`An_empty_item_alone_between_the_brackets_leaves_an_empty_array`), so an item that may be empty may be absent too.
- **Values run together.** With no comma between them, a value written straight after one that ends in a number continues it:
  `concat('[', a, b, ']')` of two integers is one number, and a number before a `string_agg` joins its first item
  (`A_number_written_straight_after_a_number_continues_it`). Such text is a bug, but it reads as JSON of another shape, so it is
  unknown; a value written straight after a string, an array or an object is not JSON.
- **Text that is not JSON is an error where it is read** (13609), in `FOR JSON`, in `json_object` and assigned to a variable,
  never NULL (`Json_query_of_text_that_is_not_json_is_an_error_wherever_it_is_and_text_read_without_it_is_a_string`), so a way
  the text can be that is not JSON describes no call and adds nothing: a NULL fragment in `concat`, which leaves a stray comma
  (`A_null_fragment_in_concat_leaves_a_stray_comma_which_json_query_refuses_unless_it_is_the_only_one`), and text a type too
  short cuts at the end, which leaves the array unclosed. Text cut before more text is added, by a conversion or past
  `nvarchar(4000)` before a `max` piece, is unknown, since the cut may fall anywhere.
- **Read without `json_query` it stays a string.** Assembled text returned as a column, or nested in `FOR JSON`, is a string, as
  before, with its type's facets: it is escaped where it nests, and only `json_query` makes it JSON. A variable or column of
  `nvarchar(max)` keeps what the text written to it is made of (`JsonSlot.Pieces`), when every write gave the same, so a list
  `SELECT @ids = string_agg(…)` writes is read as that list in `'[' + coalesce(@ids, '') + ']'`; one assigned a whole array holds
  its JSON for a later `json_query` and reads as its declared string. So does a call of a scalar function of `nvarchar` that
  returns one. A shorter variable cuts the text, so it keeps nothing.
- **Keys.** An object's key is known only where it is written whole in a literal, and is the name it decodes to: `"a\"b"` is
  `a"b` (`A_key_written_with_escapes_is_read_as_the_name_they_make`). A literal without `N` whose key is not ASCII is not read,
  since the code page may change it. A key that may be written twice on one way through the text, in two literals or in two
  items of `concat_ws` that may both write it, makes the object unknown: `json_query` keeps both, and readers differ on which
  value they keep, `JSON_VALUE` the first and `JSON.parse` the last
  (`A_key_written_twice_is_kept_twice_and_readers_differ_on_which_wins`). Different branches of a `CASE` may write one key
  each; that is one key, its value the join of both.
- **Keys from data.** Where every key is built from data in quotes, safe there as a value in quotes is
  (`'{' + string_agg('"' + string_escape(k, 'json') + '":' + v, ',') + '}'`), the object's keys are data, as `json_objectagg`
  builds, and its values the join of all of them ([decision
  0087](decisions/0087-keys-built-from-data-make-an-object-whose-keys-are-data.md)): a key may repeat
  (`Keys_built_from_data_may_repeat_and_are_kept_as_written`), but whichever value a reader keeps is one of those. Over no rows
  such text is `{}`, which is such an object too. Keys from data beside keys in literals are unknown.
- **Keys left out.** `concat_ws` of members inside braces leaves out each item that is NULL with its keys, and all NULL leaves
  `{}` (`Concat_ws_of_members_leaves_out_those_that_are_null_and_a_stray_comma_is_not_json`), so such a key is left out when
  null, for the item's null reasons. A key that may also be JSON null, an item that may be empty text, and an item whose
  branches write different keys can't be said by one presence, so the object is unknown. `concat_ws` that may write nothing
  after a literal comma, or before one, may leave `{"a":1,}` or `{,"b":2}`, which is not JSON on that way and JSON on others,
  so it is unknown.
- **A value that may be NULL.** `'{"a":' + x + '}'` is NULL when x is, so the whole object may be null, not its key; `concat`
  writes `{"a":}`, which is not JSON (13609), so that way describes no call; `coalesce(x, 'null')` writes the key with a JSON
  null (`A_null_value_leaves_an_object_null_under_plus_and_not_json_under_concat`). A JSON `null` written in a literal has no
  type of its own and is read as a string, as `JsonLiterals` reads one, so `coalesce(x, 'null')` over an integer is a union of
  the integer and a string, never wrong.
- **Not read**: text after the closing bracket or brace (which `json_query` ignores:
  `Brackets_that_do_not_balance_are_not_json_and_text_after_the_brace_is_ignored`), a literal with an escape inside a value's
  quotes, a key split across pieces beside a literal key, and more than 64 alternatives.
- **The note.** Wherever the project builds an array or object as text, whether or not anything reads it as JSON, inference
  reports `HAR2025` with the constructor that builds the same JSON ([decision
  0085](decisions/0085-json-built-as-text-is-a-note-wherever-it-is-written.md)): a concatenation whose text is a JSON
  array or object, each part that is not a literal standing for a value, for text in a string, or, where a key goes, for a key or
  members, which shows it is JSON (a comma or a quotation mark in its literals, a brace in an array's, `string_agg`,
  `concat_ws`, or a part that builds JSON); and `concat_ws` with a comma between values one of which is a quoted literal. So
  T-SQL's own brackets, `'[' + name + ']'` quoting an identifier or `'[' + n + ' KEYS]'`, and braces around a name,
  `'{' + name + '}'`, are not reported. An object's note names `json_object`, and an array of objects `json_object` inside
  `json_array` or `json_arrayagg`. It is found in the SQL itself (`JsonTextNotes`), in every module and query file, so it
  is an inventory of code to modernise, not a by-product of an unknown. Where the SQL alone doesn't show it, as in
  `'[' + coalesce(@ids, '') + ']'` over a list held in a variable, typing finds it where it reads the array, and the note is given
  there too (`Summaries.JsonText`), each place once.
