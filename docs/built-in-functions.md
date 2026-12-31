# Built-in functions

This page is a section of the [README of `Haruspex.SqlServer.Inference`](../src/Haruspex.SqlServer.Inference/README.md), whose file names and terms it uses. A section named
here that isn't on this page is in that README.

Each is a row of the function table, `Typer.FunctionTable.cs`, the one path a call is typed by, keyed by the
catalogue of functions in Semantics (`BuiltInFunctions`); [the guide](internals/08-the-sql-server-type-system-as-data.md#functions)
says how. `Typer.Functions.cs`, `Typer.DateFunctions.cs`, `Typer.StringFunctions.cs`, `Typer.Names.cs`, `Typer.Session.cs`, `Typer.Catalogue.cs`, `Typer.Security.cs`, `Typer.RegularExpressions.cs`, `Typer.Formatting.cs`, `Typer.JsonPaths.cs`, `Typer.FuzzyMatching.cs`, `Typer.BitsAndBase64.cs` and `Typer.Extremes.cs` hold their typing
methods, with the numeric ones in `Typer.Numeric.cs`. Every rule is observed in `FunctionObservationTests`, and the `funcs` fixture's
runs and `DescribedTypeTests` check them on data. Each is null when an argument it reads is (its reasons), unless said
otherwise; a value it computes has its type's facets only (`LOWER` of a `CHECK`ed column has no set). An argument of a type
not listed is not modelled.

- **`GREATEST`** and **`LEAST`** of values of one kind: strings varying (fixed only when every value is of one fixed-length
  type, and a `char(n)` then at most n characters, since the padding of one may be cut: "Closed value sets through expressions"), as long as the longest, `nvarchar` if any is, max taken as 8000 bytes, a longer value an error (8152) under any
  options; integers as the widest; `float` and `real` as `float` if any is; any other kind when every value is of one type.
  NULLs are skipped, so it is NULL only when every value may be. Values of different kinds take the type of highest
  precedence by a rule of their own (an integer literal beside a decimal counts its own digits), which is not modelled
  (`Greatest_and_least_skip_nulls_and_cap_a_max_string_at_8000_bytes_which_a_longer_value_fails`).
- **`ISJSON(s [, kind])`** of a string or JSON: `int`, 0 or 1 (`min` 0 and `max` 1 `from` `{ "engine": "ISJSON" }`;
  `Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null`), NULL when `s` is. **`NEWID()`**: `uniqueidentifier`, never null, and a
  new value at each call, so it is not read twice as one value
  (`Isjson_is_an_int_null_for_null_and_newid_a_uniqueidentifier_never_null`).

## Clauses

A clause of a call is read only by the rows that say so (`FunctionTyping.Reads`), and a call with any other is unknown, its
reason naming the clause: read as the call without it, the claim would be about another call
([decision 0113](decisions/0113-a-clause-no-rule-reads-makes-the-call-unknown.md); the guide's
[Clauses](internals/08-the-sql-server-type-system-as-data.md#clauses)). Each read is observed in
`ClauseObservationTests`:

- **`DISTINCT`** in `COUNT`, `COUNT_BIG`, `SUM`, `AVG`, `MIN`, `MAX`, `STDEV`, `STDEVP`, `VAR`, `VARP` and `PRODUCT` gives the type and the
  reasons to be NULL the call gives without it. `STDEV` and `VAR` of two equal values are NULL with it, which `too-few-values`
  says already. `ALL` is the call without a clause
  (`Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null`).
- **`WITHIN GROUP`** changes only the order of `STRING_AGG`'s items
  (`String_agg_within_group_keeps_its_type_and_when_it_is_null`); the percentiles need it.
- **`TRIM(LEADING | TRAILING | BOTH chars FROM s)`** is typed as `TRIM(chars FROM s)`
  (`Trim_from_one_side_keeps_the_strings_type_and_when_it_is_null`).
- **A JSON constructor's** pairs, `NULL ON NULL` or `ABSENT ON NULL`, and `RETURNING json`, and `json_arrayagg`'s `ORDER BY`
  (`A_json_constructor_returning_json_is_the_constructor`; [JSON constructors](ir-by-construct.md#json-constructors)).
- **`IGNORE NULLS` and `RESPECT NULLS`** in `FIRST_VALUE`, `LAST_VALUE`, `LAG` and `LEAD` (the Inference README, "Window functions").
- **`WITHIN GROUP (GRAPH PATH)`** makes an aggregate read a shortest path's steps (the Inference README, "Shortest paths"); with a percentile
  it is refused, and unknown (`A_percentile_within_group_graph_path_is_refused`).
- **Unknown:** `JSON_VALUE … RETURNING` (which SQL Server 2025 refuses:
  `Json_value_returning_is_refused_by_this_server`), `WITH ARRAY WRAPPER`, any clause of a user's function, and any clause in a call
  whose row doesn't read it (`UPPER(DISTINCT s)`, which ScriptDom parses).
- **A node the typer doesn't list** (`AcceptedNodes`) is unknown before any rule reads it, so the list of what each property
  means is the list of what is typed.

**`COLLATE`**, on any expression (`Typer.Collated`): a Unicode string keeps its value, characters and all. Any other string keeps
its type and its reasons to be NULL, and nothing else, since its characters are converted to the collation's code page: `'é'`
is `'e'` under `Greek_CI_AS`, and as `varchar(1)` is cut to `''` under a UTF-8 collation, which needs two bytes for it. So a
CHECK's set, a literal's text and JSON's shape don't pass through it. `COLLATE` of anything else is refused by the server
(447) and is unknown, and no rule reads a literal under `COLLATE` as the literal
(`Collate_keeps_a_unicode_strings_characters_and_may_change_or_cut_a_non_unicode_ones`).

## What a compatibility level refuses

Some constructs need a compatibility level, and below it the server refuses them (`LevelNeeded`; the level table,
`Typer.LevelTable`, holds each one). At a level known to be below, from the project or the config file's `compatibilityLevel`,
the construct is unknown (`unsupported-source`), and its reason names the level it needs, what gives the project's, the
server's error, and what follows from it. At a level not known it is typed, since below its level the statement is an error,
never other columns or values, unless the project has a function of its name
([decision 0231](decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)):

- **Refused as the statement is compiled**, so a procedure, view or function that holds it cannot be created: `TRY_CONVERT`
  below 110 (195); the four percentiles below 110 (10762); `WITHIN GROUP` in `STRING_AGG` below 110 (102); a graph path aggregate
  below 110 (102, or 10753 for `LAST_VALUE`); `OPENJSON … WITH` below 130 (319, or 102 where a column has a path); `OVER w`, a
  window the query's `WINDOW` clause names, below 160 (102); `LEADING`, `TRAILING` or `BOTH` in `TRIM` below 160 (102); and
  `AI_GENERATE_CHUNKS` below 170 (102).
- **Not found until the statement runs** (208), so the call fails and a view or inline function that reads it cannot be created:
  `OPENJSON` and `STRING_SPLIT` below 130, `GENERATE_SERIES` below 160, and `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` below
  170. Wherever one stands, a view or inline function over it is unknown and gets HAR2109, and a call of any other module ends at
  the statement that holds it (`Typer.NotFound`; [decision
  0232](decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md)), unless the name
  finds an object of the project, which the server then runs in its place. Such a call is read as an ordinary call of the project's
  function, and where the level isn't known it is unknown (`OwnRowsetFunctions`;
  [decision 0294](decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)).

`Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it` checks every entry at every level. Nothing is
typed from `REGEXP_LIKE`, refused below 170 (195), or from a `WINDOW` clause no `OVER` names, refused below 160 (102), so
neither is in the table. A construct refused as the statement is compiled, these two included, refuses the module that holds
it: what reads it is unknown, and it gets HAR2109 ("Objects the server refuses to create").

The same level decides what a column SQL Server can't find is warned of (HAR2110, "Columns SQL Server can't find"). A rowset
function the level doesn't find is taken for an object that isn't there, so the warning says the procedure is refused at CREATE,
or when the statement runs if the server meets the function first. A construct refused as the statement is compiled, `REGEXP_LIKE`
and a `WINDOW` clause no `OVER` names among them, refuses the module for itself, so nothing is said of a column in it
(`A_column_the_server_cant_find_is_refused_at_create_unless_a_construct_the_level_lacks_comes_first_or_refuses_the_module`).

## Dates

- **`DATEDIFF`** is `int`, **`DATEDIFF_BIG`** `bigint`; **`DATEPART`**, **`YEAR`**, **`MONTH`**, **`DAY`** `int`;
  **`DATENAME`** `nvarchar(30)`, never a closed set, since the names depend on the session's language. **`DATEADD`** is its
  date's own type, or `datetime` for a string or an integer (`DATEADD(day, 1, '2026-01-01')`, `DATEDIFF(day, 0, d)`); its
  number may not be the `NULL` literal, which does not compile (8116), so that is not modelled. The part
  is a keyword and is not read. The date may be a date or time type, a string or an integer
  (`Date_functions_are_typed_by_their_kind_and_dateadd_by_its_dates_type`).
- **`EOMONTH(d [, n])`** is `date`, null only when `d` is: a NULL `n` is taken as 0
  (`A_date_function_is_null_when_an_argument_is_but_eomonth_ignores_a_null_offset`).
- **`DATEFROMPARTS`**, `DATETIMEFROMPARTS`, `SMALLDATETIMEFROMPARTS` and, with a precision that must be a literal,
  `DATETIME2FROMPARTS`, `TIMEFROMPARTS`, `DATETIMEOFFSETFROMPARTS`: of their type, NULL when any part is. Only parts of an
  integer type narrower than `bigint` are read, so no conversion can overflow.
- **A date past its range is an error, not NULL**, under any session options: `DATEADD` (517), `DATEDIFF` (535), `EOMONTH`
  (517), a part out of range (289) (`A_date_overflow_is_an_error_even_under_the_callers_ansi_warnings_and_arithabort_off`).
  So none has `arithmetic-overflow` for that, unlike `+` on a `datetime`.
- **`DATEADD` converts its number first**, and that conversion is arithmetic: past its range it is an error, or NULL under a
  caller's `ANSI_WARNINGS` and `ARITHABORT` off. SQL Server 2025 converts to `bigint`
  (`Dateadd_converts_its_number_to_bigint_which_past_its_range_is_null_under_the_callers_ansi_warnings_off`), and 2022 gave NULL
  past `int`'s range too. So `DATEADD` has `arithmetic-overflow` unless the number always fits an `int`: an `int`, `smallint` or
  `tinyint`, `smallmoney`, a `decimal` or `numeric` of at most 9 integer digits, or a literal within `int`'s range. A `bigint`, which
  `COUNT_BIG`, `DATEDIFF_BIG` and `ROW_NUMBER` give, may not, nor may `money`, a wider `decimal`, a `float` or a `real`
  ([decision 0293](decisions/0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md)).
- **`SYSDATETIME`**, `SYSUTCDATETIME` (`datetime2(7)`), **`GETDATE`**, `GETUTCDATE`, `CURRENT_TIMESTAMP` (`datetime`),
  `SYSDATETIMEOFFSET` (`datetimeoffset(7)`) and **`CURRENT_DATE`** (`date`, written without parentheses) are never null (`The_current_date_and_time_functions_are_never_null`).
- **`DATETRUNC(part, d)`** and **`DATE_BUCKET(part, width, d [, origin])`** of a date or time type: `d`'s type; NULL when `d` or
  the width is, while a NULL origin is the default origin. The width is converted to `int`, so a number that doesn't always fit one, as for
  `DATEADD`, may overflow (`arithmetic-overflow`); a part the type lacks is an error (9810)
  (`Datetrunc_and_date_bucket_keep_the_dates_type_and_are_null_only_for_a_null_date_or_width`,
  `Date_bucket_takes_a_width_that_always_fits_an_int_and_is_null_for_a_wider_one_under_the_callers_ansi_warnings_off`).
- **`SWITCHOFFSET(d, offset)`** and **`TODATETIMEOFFSET(d, offset)`** of a date or time type: `datetimeoffset` of `d`'s
  fractional digits, 7 for a `date`, 3 for a `datetime`, 0 for a `smalldatetime`; NULL when either is. A number of minutes
  is converted to `smallint`, so a wider one may overflow; an offset it can't read, or one past the range, is an error
  (9812, 9813) (`Switchoffset_and_todatetimeoffset_are_datetimeoffset_of_the_dates_fractional_digits`).
- **`d AT TIME ZONE zone`** of a `datetime`, `smalldatetime`, `datetime2` or `datetimeoffset` and a string: `datetimeoffset` of
  `d`'s fractional digits, 3 for a `datetime` and 0 for a `smalldatetime`, so a chain keeps the first date's; NULL only when
  either is. A zone the server doesn't know is an error (9820); moved past either end of the range, a `datetimeoffset` is held
  at it and a date without an offset is an error (9813), under any options, so neither is NULL. A date, a time, a string or a number is refused when the procedure is created
  (8116), and so is a zone that isn't a string
  (`At_time_zone_is_datetimeoffset_of_the_dates_fractional_digits_and_null_only_for_a_null_date_or_zone`). In the catalogue it
  is `scalar.at time zone`, named as T-SQL writes it.
- **`ISDATE(x)`** of a string, a number, a `bit`, a `datetime` or a `smalldatetime`: `int`, 0 or 1 (`min` 0 and `max` 1
  `from` `{ "engine": "ISDATE" }`), never null; `ISDATE(NULL)` is 0 (`Isdate_is_an_int_never_null`,
  `Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null`). Which strings read as dates depends on the session's language and `DATEFORMAT`; the type
  and the nullability don't.
- A string given as the date to any of these is converted at a precision of its own (`datetime2(7)`), and is not modelled.

## Strings

- **`LTRIM`**, **`RTRIM`**, **`TRIM`**: the string's length, made varying (`char(5)` gives `varchar(5)`), max staying max; with
  characters to trim (`TRIM(c FROM s)`, `LTRIM(s, c)`), `nvarchar` if either is
  (`Trimming_and_case_keep_the_strings_length_and_make_a_fixed_length_string_varying`).
- **Lengths counted in characters.** `LEFT`, `RIGHT`, `SUBSTRING`, `STUFF`, `UPPER` and `LOWER` work on characters, while a
  string's length is bytes (`varchar`) or UTF-16 units (`nvarchar`), so SQL Server allows for the widest character of the
  string's collation (`A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow`). In a `varchar` that is 1 byte, 2
  under a double-byte code page and 8 under `_UTF8`; in an `nvarchar` 1 unit, 2 under `_SC` and 4 under a collation of version
  140 that isn't binary (`Every_collation_s_widest_character_is_as_the_catalogue_says`). With `w` that width, `L` the string's
  length and `n` a literal length: `LEFT`, `RIGHT` and `SUBSTRING` give the least of `n × w` and `L`; `UPPER` and `LOWER` of a
  `varchar` the least of `L × w` and 8000, and of an `nvarchar` `L`; and `STUFF` the least of `L` and the greater of `L` less
  the count and `start × w - 1`, and then the replacement's length.
  - The collation is a column's own, a `COLLATE`'s, or that of any string the expression reads; other text has the database's.
    It is followed through derived tables, CTEs, views, functions, table variables and `SELECT … INTO`. A temporary table's
    column declared without `COLLATE` has tempdb's, which no source records.
  - Where the collation isn't known and the width changes the length, the value is unknown. A column the statement itself sends
    is the exception: it is claimed as long as the widest character makes it
    ([decision 0243](decisions/0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md)).
  - What reads such a string for a number, a date or the like is typed all the same, since its type and whether it may be NULL
    are the same whatever the length (`What_reads_a_cut_string_for_a_number_or_a_date_is_of_one_type_under_every_collation`,
    `What_reads_a_cut_string_is_null_only_where_it_is_claimed_to_be_without_a_collation`). They are `LEN`, `DATALENGTH`,
    `CHARINDEX`, `PATINDEX`, `ASCII`, `UNICODE`, `ISDATE`, `ISNUMERIC`, `PARSE`, `TRY_PARSE`, and a conversion to a number, a
    bit, a date or time or a `uniqueidentifier` (`Typer.AnyLength`). They read it directly, or through `NULLIF`, `+`, `TRIM`,
    `LTRIM`, `RTRIM` or another cut (`Typer.Through`). Anything else that reads it is unknown. A predicate needs no such rule,
    since it reads no length.
- **`LEFT`**, **`RIGHT`**, **`SUBSTRING`**: the string's type made varying, as long as an integer literal length, counted in
  characters as above, when that is shorter (at least 1; the start does not count), max staying max. The server folds a constant
  length (`LEFT(s, 1 + 1)` is `varchar(2)`) but not a decimal literal (`LEFT(s, 2.7)` is `s`'s length); neither is modelled. A
  length never folded gives the string's length ("A string's length", under "What the server folds"). Past the end is `''`,
  never NULL; a negative length is an error (536) (`Left_right_and_substring_are_as_long_as_a_literal_length_allows`).
  `SUBSTRING`'s start and length must be an integer or a decimal, `LEFT`'s and `RIGHT`'s length anything that converts to `int`
  implicitly; any other is refused when the procedure is created (8116, 206), so not modelled. Each is converted to `int`, so
  one wider than `int` (a `bigint`, a decimal, `money`, a string) may overflow: an error by default, NULL under the caller's
  options (`arithmetic-overflow`), as for `CHARINDEX`'s start
  (`A_start_or_length_past_int_overflows_in_charindex_substring_left_and_right_and_one_not_a_number_is_refused`).
- **`LEN`** (of a string) and **`DATALENGTH`** (of any scalar): `int`, `bigint` over max. `LEN` ignores trailing spaces
  (`Len_and_datalength_are_int_or_bigint_over_max_and_len_ignores_trailing_spaces`). `DATALENGTH` of a `json`, `text`, `ntext`,
  `hierarchyid`, `sql_variant`, `geography`, `geometry` or `vector` is `int` too, NULL only when that is, whatever it holds, and with no
  range, since it counts the form the server stores
  (`Datalength_is_an_int_over_every_type_without_a_scalar_model_and_null_only_when_its_argument_is`). Its type has to be known exactly
  (`Typer.Opaque`): JSON built here gives an `int` where it is surely of the type `json` (the Inference README, "The type of JSON";
  `One_json_value_makes_a_case_a_coalesce_and_a_union_all_json_and_datalength_of_it_an_int`). Held as `nvarchar(max)` it gives a `bigint` (`Datalength_of_a_case_of_a_constructor_without_a_json_value_is_a_bigint`), and is left unknown, and so is a
  `hierarchyid` or a spatial value read through anything but its own column or variable. An alias type is read as the type under it.
  One can be made over `text`, `ntext` and `sql_variant`, and over no other of these types
  (`Datalength_of_an_alias_type_is_an_int_as_of_the_type_under_it_and_only_four_of_these_types_take_one`).
- **`REPLACE`**: `varchar(8000)`, `nvarchar(4000)` if any argument is national, max only when the string searched is
  (`Replace_widens_to_8000_bytes_unless_its_string_is_max`).
- **`STRING_ESCAPE(s, 'json')`**: `nvarchar(max)`. **`FORMATMESSAGE(format, …)`** with a string format: `nvarchar(4000)`, NULL
  only when the format is: a NULL or missing argument is written `(null)`, and a bad `%d` gives terse error text, not an
  error (`String_escape_is_nvarchar_max_and_formatmessage_nvarchar_4000_writing_a_null_argument_as_null_in_brackets`). A
  message number names a message the project does not hold: not modelled.
- **`JSON_VALUE(doc, path)`**: `nvarchar(4000)`, always nullable (`json-null-or-absent`): NULL for a JSON `null` under any path, and
  under a lax path for a missing property, an object or array, or a string longer than 4,000 characters; invalid JSON is an
  error (13609) (`Json_value_is_nvarchar_4000_and_null_for_a_json_null_a_missing_path_an_object_or_a_long_string`). Its
  arguments are not read: neither changes the type, and `json-null-or-absent` covers a NULL document.

The functions that read characters or codes, or build a string from a count (`Typer.StringFunctions.cs`), are typed for string
arguments, and integer codes, positions and counts, only: the server converts any other value to a string first, at a
length of its own (`REVERSE` of an `int` is `varchar(12)`, of a `decimal` `varchar(41)`), which is not modelled. Several give
NULL for an argument they can't use rather than an error: that is `out-of-range`, which the types alone never rule out
unless a literal does. Observed in `FunctionObservationTests.Strings.cs`, and every typed call is held to the server by the
sweep's grid.

- **`ASCII`**, **`UNICODE`**: `int`; NULL for an empty string (`Ascii_and_unicode_are_int_and_null_for_an_empty_string`).
  `ASCII` gives a byte, 0 to 255 (`min` and `max` `from` `{ "engine": "ASCII" }`), whatever the character or the collation,
  since it reads the string as `varchar`: the first byte of its code page's encoding, or of UTF-8's
  (`Ascii_is_a_byte_from_0_to_255_whatever_the_character_or_collation`). `UNICODE` claims no range but `int`'s: past 65535
  under a collation that reads supplementary characters, it depends on the collation, which isn't modelled.
- **`CHAR(n)`**: `char(1)`; NULL outside 0 to 255, which a `tinyint` or a literal in range can't be; a `bigint` is converted
  to `int` first, an overflow (`Char_is_char_1_and_null_outside_0_to_255_and_overflows_past_int`).
- **`NCHAR(n)`**: its type is the database's default collation's, the first result type that is
  ([decision 0198](decisions/0198-nchar-s-type-is-the-database-collation-s.md)). Under a collation that reads
  supplementary characters (`_SC`, or one of version 140 that is not binary), `nvarchar(2)`, a surrogate pair for a code past
  65535, and NULL past 1114111; under any other, `nchar(1)`, and NULL past 65535. NULL below 0 under both, which a `tinyint` or a
  literal in range can't be; a surrogate code alone is its one code unit. A `COLLATE` on the result changes neither
  (`Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range`). Where the source
  records no collation and the config file's `collation` doesn't give one, it is unknown, never one of the two guessed. As
  `CHAR`'s, a `bigint` is converted to `int`, an overflow, and a code that isn't an integer is not modelled
  (`Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut`). The same test of the collation
  decides how `LEN` counts in a CHECK (`CollationCatalogue.ReadsSupplementaryCharacters`).
- **`CHARINDEX`**, **`PATINDEX`**: `int`, `bigint` when the string searched is max; NULL when an argument is; a start
  below 1 is 1 (`Charindex_and_patindex_are_int_or_bigint_over_max_and_null_only_for_a_null_argument`), and one wider than
  `int` may overflow, as `SUBSTRING`'s may (above).
- **`REPLICATE(s, n)`**: the string varying, as long as `s` times a literal `n` up to 8000 bytes, or 8000 bytes for an `n` never folded
  ("A string's length", under "What the server folds"), max staying max. **`SPACE(n)`**: `varchar` of a literal `n` (at least 1) up to 8000, or 8000 likewise. Both NULL for a negative count.
  The literal count 0 is described as `varchar(2)` whatever the string, and is not modelled
  (`Replicate_and_space_are_as_long_as_a_literal_count_allows_up_to_8000_bytes_and_null_for_a_negative_one`).
- **`REVERSE`**: the string's length, varying (`Reverse_keeps_the_strings_length_and_makes_it_varying`).
- **`STUFF(s, start, length, r)`**: varying, `nvarchar` if `s` or `r` is, max if either is; otherwise as long as both less what
  a literal length deletes from a literal start inside `s`, which is at most what is left from it (a length of 5 from the
  second of three characters deletes two), or 8000 bytes where neither may be folded. NULL for a start of 0 or past the end, a negative length or an empty `s`, so always
  `out-of-range`; a NULL `r` only deletes
  (`Stuff_is_as_long_as_its_strings_less_a_literal_length_and_null_for_a_start_or_length_it_cannot_use`).
- **`QUOTENAME`**: `nvarchar(258)`; NULL past 128 characters, for a value holding U+0000 or for a quote it doesn't read (it reads
  `[ ] " ' ( ) < > { }` and the backtick, a longer quote by its first character). Never NULL where a declared or
  written length, a literal quote or none, and the text (a literal, an exact or padded set, a number, date or GUID converted,
  `DB_NAME()`) rule all three out
  (`Quotename_is_null_for_text_that_holds_u_0000_and_never_for_a_name_or_a_number_as_text`).
- **`STR(x [, length [, places]])`** of a number: `varchar(10)`, or of a literal length (at least 1), or 8000 for one never folded; NULL for a
  length outside 1 to 8000, so `out-of-range` unless the length and the places are literals; a number too long gives stars
  (`Str_is_varchar_of_its_literal_length_10_by_default_and_null_for_a_length_it_cannot_use`).
- **`TRANSLATE`**: as `REPLACE`; strings of different lengths are an error. **`SOUNDEX`** (`varchar(5)`) and **`DIFFERENCE`**
  (`int`): NULL only when an argument is
  (`Translate_is_8000_bytes_unless_its_string_is_max_and_soundex_and_difference_are_fixed`).

## Names

**`PARSENAME`** and **`DB_NAME`** (`Typer.Names.cs`) give a name, `nvarchar(128)` (a `sysname`), whatever they are given.
Observed in `FunctionObservationTests.Names.cs`.

- **`PARSENAME(name, part)`** of a string and an integer: always `out-of-range`, since it is NULL for a part the name doesn't
  have or outside 1 to 4, and for a name it can't read (an empty part, more than four parts, a part past 128 characters, a
  bracket not closed), which no type rules out. The part is converted to `int`, so a wider one may overflow
  (`Parsename_is_nvarchar_128_and_null_for_a_part_it_cannot_find_or_a_name_it_cannot_read`).
- **`DB_NAME()`** names the database the call runs in, so it is never null, to a user granted nothing too. **`DB_NAME(id)`**
  of an integer is `out-of-range`: NULL for an id that names no database or one the caller isn't allowed to see (model and
  msdb, to a user granted nothing), which depends on the server and the caller, not the project. The id is converted to
  `int`, so a wider one may overflow
  (`Db_name_is_nvarchar_128_never_null_for_the_current_database_and_null_for_an_id_the_caller_cannot_see`). The other
  lookups of a name are under "Catalogue functions".

## Session values

What the values a call reads from its session, its database or its server are typed as is on a page of its own, [Session values](session-values.md).

## Cursors and triggers

The cursor and trigger functions follow decision 0146 as the session's values do. Observed in
`FunctionObservationTests.CursorsAndTriggers.cs`, at compatibility levels 160 and 170, with cursors, triggers and a user of the
test's own.

- **`@@FETCH_STATUS`** and **`@@CURSOR_ROWS`** are `int`, never null: before any cursor, and at each step of one (declared,
  opened, fetched, past its end, a deleted row, closed, deallocated), and in each state the session's values were observed in
  (`Fetch_status_and_cursor_rows_are_int_and_never_null_before_any_cursor_and_through_a_cursors_life`).
- **`CURSOR_STATUS(source, name)`** of two strings is `smallint`, -3 to 1 (`min` and `max` `from` `{ "engine":
  "CURSOR_STATUS" }`), never null: -3 for a name that names no cursor, and a NULL source or name an error (16902), so a
  nullable argument adds no reason (`Cursor_status_is_a_smallint_from_minus_3_to_1_never_null_and_refuses_a_null_argument`).
- **`COLUMNS_UPDATED()`** is `varbinary(4000)`, `session-state`: a value only inside a DML trigger, NULL in a procedure or
  dynamic SQL a trigger runs, as in any other call
  (`Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs`). **`EVENTDATA()`** is
  untyped `xml`, `session-state`: a value only inside a DDL trigger, NULL in a procedure one runs
  (`Eventdata_is_untyped_xml_and_null_outside_a_ddl_trigger_even_in_a_procedure_one_runs`). Whether a call runs inside a
  trigger is the call's state, which the rule names; no procedure, function or query file haruspex types is one.
- **`TRIGGER_NESTLEVEL()`** is `int`, never null; with an id, alone or with a type and a category, `int` NULL only when an
  argument is. Two arguments are refused (225), and not modelled
  (`Trigger_nestlevel_is_int_and_null_only_for_a_null_argument_in_and_out_of_a_trigger`).
- **`UPDATE(column)`** is refused outside a trigger (140), so no body haruspex types holds one; in a condition it proves nothing,
  as any other (`Update_of_a_column_is_refused_outside_a_trigger`).

## Partitions and text pointers

Which partition a value is in, and the pointers of the old `text`, `ntext` and `image` types (`Typer.Storage.cs`). Observed in
`FunctionObservationTests.ServerAndStorage.cs`, at every compatibility level from 100
(`Partition_and_the_text_pointers_are_there_at_every_compatibility_level`).

- **`$PARTITION.f(x)`** is `int`, never null, whatever its argument: a NULL is in a partition as any value is (the first, or the second
  where the function's first boundary is NULL and goes to the right), and a value too large for the function's type is an error or,
  with `ANSI_WARNINGS` and `ARITHABORT` off, in the first. So the argument's reasons are not the call's. Whether the project has the
  partition function isn't checked: the server refuses the call otherwise (208). No range is claimed
  (`Partition_is_an_int_never_null_for_a_null_argument_or_one_that_overflows`).
- **`TEXTPTR(c)`** is `varbinary(16)`, always `out-of-range`, beside the column's own reasons (an outer join's among them). It is NULL for
  a value that was NULL when its row was inserted, and for a column of a linked server even when it is `NOT NULL`. A value changed
  to NULL keeps its pointer, so **`TEXTPTR(c) IS NOT NULL` proves nothing of `c`**. It is typed only of a table's own `text`, `ntext` or
  `image` column: the server refuses most other arguments, a view's column among them (280, 8116). It takes a temporary table's or a
  table variable's too, of which only an `image` column is typed, since haruspex doesn't follow what the other two store (`Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null`,
  `Textptr_of_a_not_null_column_of_a_linked_server_is_null`). Where `FOR JSON AUTO` would put one was not observed over every source, so
  it is not placed.
- **`TEXTVALID(name, pointer)`** is `int`, 0 or 1, never null, though the server describes it as nullable: a NULL name or pointer gives
  0, as does a column that isn't there (`Textvalid_is_an_int_of_0_or_1_never_null_for_a_null_name_or_pointer`). A name that doesn't convert
  to `varchar` implicitly, or a pointer that doesn't to `varbinary`, a string among them, is refused, so the call is unknown
  (`Textvalid_takes_a_name_and_a_pointer_of_the_types_that_convert_implicitly`).

## Catalogue functions

The lookups of an object, a schema, a database, a type, a column, an index, a file or a filegroup, `OBJECT_DEFINITION`,
`STATS_DATE`, the property functions and the application locks (`Typer.Catalogue.cs`) have the type the server fixes, and are
nullable unless they are never NULL in any state ([decision
0174](decisions/0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md)). What a name or an id names
when the procedure runs, and what the caller may see of it, are such states: an object the project defines may be dropped or
renamed, or hidden from the caller, so a lookup of it is nullable too. Observed in `FunctionObservationTests.Catalogue.cs`.

- **Lookups by name or id** are `out-of-range`: NULL for a name or an id that names nothing, a name of more parts than the
  function reads, an object of another type than the one asked for, and anything the caller isn't allowed to see (a user granted
  nothing sees none of the database's objects or what they hold, nor model and msdb, but sees its schemas, files and
  filegroups). A NULL argument gives NULL, so the arguments' reasons are the call's too
  (`A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument`,
  `A_lookup_is_null_for_an_object_the_caller_cannot_see`,
  `A_lookup_is_null_for_an_object_hidden_from_an_invented_login_through_execute_as`). `OBJECT_ID(name [, type])`,
  `SCHEMA_ID(name)`, `TYPE_ID(name)`, `DATABASE_PRINCIPAL_ID(name)`, `FILE_IDEX(name)`, `OBJECTPROPERTY`, `COLUMNPROPERTY`,
  `TYPEPROPERTY`, `INDEXPROPERTY`, `INDEXKEY_PROPERTY`, `FILEPROPERTY` and `FILEGROUPPROPERTY` are `int`; `DB_ID(name)`,
  `COL_LENGTH`, `FILE_ID` and `FILEGROUP_ID` `smallint`; `OBJECT_NAME`, `OBJECT_SCHEMA_NAME`, `SCHEMA_NAME(id)`, `TYPE_NAME`,
  `COL_NAME`, `INDEX_COL`, `FILE_NAME` and `FILEGROUP_NAME` `nvarchar(128)`; `OBJECT_DEFINITION` `nvarchar(max)`, NULL for a
  table and for an encrypted module as well
  (`Object_definition_is_nvarchar_max_and_null_for_a_table_an_encrypted_module_or_one_the_caller_cannot_see`). A property
  function is NULL for a property it doesn't know or that doesn't apply to what it is asked of
  (`The_property_functions_of_int_are_null_for_a_property_they_do_not_know_or_that_does_not_apply`). No range or value set is
  claimed: `COL_LENGTH` is -1 for a max type and `xml`, and a property's values depend on the property
  (`Col_length_is_a_smallint_of_a_columns_bytes_and_minus_1_for_max_and_xml`).
- **An id is converted to `int`**, but a filegroup's id and `INDEXKEY_PROPERTY`'s key position to `smallint`, so a wider integer
  may overflow (`arithmetic-overflow`). A name given where an id is read, or a number where a name is, is not modelled: the
  server converts it, which inference doesn't follow
  (`An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow`). `NULL` written bare where a name is read is a
  NULL name, with its own reason: every lookup takes it, and gives NULL
  (`A_bare_null_where_a_lookup_or_a_check_reads_a_name_is_a_null_name`).
- **`DB_ID()`** is `smallint`, never null: the current database's, to a user granted nothing too, as `DB_NAME()` is.
  **`SCHEMA_ID()`** (`int`) and **`SCHEMA_NAME()`** (`nvarchar(128)`) are the caller's default schema's, `session-state`: NULL
  for a user whose default schema doesn't exist
  (`Schema_id_and_schema_name_without_an_argument_are_null_for_a_user_whose_default_schema_does_not_exist`).
- **`STATS_DATE`** is not modelled. It is `datetime`, but NULL for statistics never updated, a state of the database that no
  null reason names yet (`Stats_date_is_datetime_and_null_for_statistics_never_updated`).
- **`FULLTEXTCATALOGPROPERTY`** and **`FULLTEXTSERVICEPROPERTY`** are not modelled: they have not been observed on a server with
  full-text search.
- **`APPLOCK_MODE`** (`nvarchar(32)`) and **`APPLOCK_TEST`** (`int`) are never null: an argument they can't use (NULL, a
  principal that isn't one or that the caller isn't a member of, a mode or an owner they don't know, a transaction's lock
  outside one) is an error, not NULL. The server describes `APPLOCK_MODE` as nullable; it is typed against that, as
  `XACT_STATE()` is (`Applock_mode_and_applock_test_are_never_null_and_an_error_for_an_argument_they_cannot_use`).
- **`OBJECTPROPERTYEX`**, **`DATABASEPROPERTYEX`**, **`SERVERPROPERTY`** and **`ASSEMBLYPROPERTY`** give `sql_variant`, whose
  value's type depends on the property asked for, so each is unknown for the type's own reason, `unsupported-sql-type`
  (`The_catalogue_functions_are_typed_as_the_server_describes_them_and_four_property_functions_are_sql_variant`).
- **`DATABASE_PRINCIPAL_ID()`** names the caller, as the login functions do, and is not modelled until a login through a Windows
  group is observed. **`ORIGINAL_DB_NAME()`** is `nvarchar(128)`, never null: the database the login named, and an empty string
  for a client that names none and in a startup procedure, which no client opened. A login whose default database was dropped
  can't connect without naming one (`Original_db_name_is_the_database_a_login_named_or_empty_and_never_null`, and the
  session functions' never-null and startup observations).
- Each is there at every compatibility level from 100 (`The_catalogue_functions_are_there_at_every_compatibility_level`).

## Security functions

The membership and permission checks, `USER_ID`, `PERMISSIONS`, `PWDENCRYPT`, `PWDCOMPARE` and `LOGINPROPERTY`
(`Typer.Security.cs`) have the type the server fixes, and are nullable unless they are never NULL in any state. A check names a
role, a login, a user, a database, a securable or a permission, which may not exist, or may be hidden from the caller, when the
procedure runs. So a check is typed as a catalogue lookup is, by the same method, and is `out-of-range` whatever the project
defines ([decision 0174](decisions/0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md)). Observed in
`FunctionObservationTests.Security.cs`, with users and logins the tests make and drop.

- **`IS_MEMBER(role)`**, **`IS_ROLEMEMBER(role [, principal])`**, **`IS_SRVROLEMEMBER(role [, login])`**, **`HAS_DBACCESS(database)`**
  and **`HAS_PERMS_BY_NAME(securable, class, permission [, column, class])`** are `int`, 1 or 0, and `out-of-range`: NULL for a
  role, a principal, a login or a database that names nothing, a server role where a database role is read and the other way
  round, a permission or class that isn't one, a permission of another class, and a column without its class
  (`A_membership_or_permission_check_is_null_for_a_name_that_resolves_to_nothing_and_for_a_null_argument`).
  `IS_ROLEMEMBER` is NULL for another principal's membership the caller can't see as well
  (`A_membership_or_permission_check_is_null_for_what_the_caller_cannot_see`). `HAS_PERMS_BY_NAME` gives 0, not NULL, for a
  securable or a column that names nothing, and a NULL securable of the server or the current database names it, so the
  common `HAS_PERMS_BY_NAME(NULL, NULL, permission)` is still `out-of-range` and keeps the bare NULLs' reasons; no value set is
  claimed.
- **`PERMISSIONS(id [, column])`** is `int`, a bitmap, `out-of-range`: NULL for an id or a column that names nothing. Its id is
  converted to `int`, so a wider integer may overflow (`arithmetic-overflow`,
  `An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow`). **`USER_ID(name)`** is `smallint`,
  `out-of-range`: NULL for a name that is no user's or role's.
- **`USER_ID()`** and **`PERMISSIONS()`** read the caller's own user, as `DATABASE_PRINCIPAL_ID()` does, and are not modelled
  until a login through a Windows group is observed ([decision
  0173](decisions/0173-a-session-or-server-value-is-typed-as-observed-in-every-state-a-client-can-make.md)). Every
  state made here gave a value.
- **`PWDENCRYPT(password)`** is `varbinary(128)`, as the server describes it, NULL only for a NULL password: an empty one has a
  hash, and one longer than 128 characters is an error (6607), under any options. Its hash is 70 bytes on SQL Server 2025, but
  no length is claimed below the type's. Its salt is random, so it isn't read twice as one value
  (`Pwdencrypt_is_varbinary_128_and_null_only_for_a_null_password`).
- **`PWDCOMPARE(password, hash [, version])`** is `int`, 1 or 0, NULL only for a NULL password or hash: a hash that is no hash,
  or another password's, gives 0. A NULL version, or one that overflows under the caller's options, is read as none, so the
  version's reasons are not the call's (`Pwdcompare_is_int_and_null_only_for_a_null_password_or_hash`).
- **`LOGINPROPERTY`** gives `sql_variant`, whose value's type depends on the property asked for, so it is unknown as
  `unsupported-sql-type`
  (`The_security_functions_are_typed_as_the_server_describes_them_and_loginproperty_is_sql_variant`).
- A name where an id is read, a number where a name is, a password that is not a string, a hash that is not binary, or a
  version that is not an integer, is not modelled: the server converts it, which inference doesn't follow.
- Each is there at every compatibility level from 100 (`The_security_functions_are_there_at_every_compatibility_level`).

## The system rowsets

`sys.fn_my_permissions`, `sys.fn_builtin_permissions`, `sys.fn_get_audit_file` and `sys.fn_virtualfilestats` in `FROM`, a join or
`APPLY` (`Typer.SystemRowsets.cs`, bound as `SystemRowsetCall`). Observed in `FunctionObservationTests.SecurityRowsets.cs`, with a
user and a server audit the tests make and drop, and in `FunctionObservationTests.ServerAndStorage.cs`.

- **The name.** Each is the server's own when called with `sys.` and when called without a schema, whatever function of that
  name the project defines in `dbo` or the procedure's schema; only `dbo.fn_my_permissions` names the project's
  (`A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines`,
  `Fn_virtualfilestats_is_the_servers_own_without_a_schema_and_is_there_at_every_compatibility_level`). So a call without a schema is never bound to a
  function of the project, nor are its arguments read as that function's parameters. The name and `sys` are matched ignoring
  case, which in a case-sensitive database types more than the server does: there `SYS.fn_my_permissions` and
  `FN_MY_PERMISSIONS` are refused (208), so no row comes and nothing typed is false. A name with a database
  (`master.sys.fn_my_permissions`) is not modelled. The old `::fn_my_permissions` form is refused at every level (195). The
  server still takes `::fn_virtualfilestats`, at every level, but no `::` form is modelled; the others are there at every
  compatibility level from 100
  (`The_security_rowsets_are_there_at_every_compatibility_level_and_the_colon_form_at_none`).
- **`fn_my_permissions(securable, class)`** gives `entity_name` and `subentity_name`, each an `nvarchar(128)`, and
  `permission_name`, an `nvarchar(60)`. **`fn_builtin_permissions(class)`** gives `class_desc`, `permission_name`,
  `covering_permission_name`, `parent_class_desc` and `parent_covering_permission_name`, each an `nvarchar(60)`, and `type`, a
  `varchar(4)` (always four bytes, padded with spaces). Each column keeps a collation of its own, whatever the database's, at
  160 and 170 alike (`The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation`).
- **Each column is never null, though the server describes every one as nullable.** The description is the function's
  declared default, not a fact about its rows, as with `REGEXP_MATCHES`: no row held NULL for any class, a NULL, `DEFAULT` or
  empty class (the server's permissions), a class it doesn't know, a securable that resolves to nothing, a NULL or over-long
  one, or a user granted nothing through `EXECUTE AS`. Those give fewer rows or none, never NULL: "none" is `''`
  (`subentity_name` for a permission on the whole securable, the last three of `fn_builtin_permissions` for one without a
  parent), and `entity_name` is `'database'`, `'server'` or the securable as written
  (`Fn_my_permissions_is_never_null_for_any_class_securable_or_caller`, `Fn_builtin_permissions_is_never_null_for_any_class`).
  The arguments change which rows come, never the columns; one the server can't read is an error, which describes nothing.
  The wrong number of arguments (313, 8144) or a column list (317) is unknown. No key is claimed.
- **`fn_virtualfilestats(database, file)`** gives twelve columns: the numbers of the database and the file, each a `smallint`; a
  time stamp, the reads, writes, bytes and waits counted since the server started, and the file's size, nine in all, each a `bigint`; and the file's handle,
  a `varbinary(8)`. None is ever null: the server describes each so, the function's own definition
  (`OBJECT_DEFINITION(OBJECT_ID('sys.fn_virtualfilestats'))`) fills a table that declares each `NOT NULL`, and none was null in the
  row of a data file, a log file, a file of `tempdb` or a database snapshot's. The container of a memory-optimised filegroup has no row, nor has a file or a database that
  isn't there. A FILESTREAM filegroup, which needs Windows, was not observed; it is the kind of file the server takes that
  container for. A caller without the permission gets an error (297)
  (`Fn_virtualfilestats_gives_twelve_columns_never_null_for_every_kind_of_file_it_has_a_row_for`).
- **`fn_get_audit_file` is unknown** (`unsupported-source`): its columns and their types depend on the version of SQL Server,
  which a project doesn't record. SQL Server 2025 describes 49 columns, the same at 160 and 170. Microsoft's reference marks
  columns added in 2012, 2016 and 2017, and nine as Azure SQL Database's or Managed Instance's alone, all of which this server
  gives too, so by the reference an earlier server gives fewer columns to `SELECT *`; and it gives some a type this server doesn't: `file_name`
  a `varchar(260)` there and an `nvarchar(260)` here, `server_principal_name` a `sysname` there and an `nvarchar(4000)`
  here. Only one version can be observed, so no column is claimed. An audit written to a file here is read back
  with the rows the server describes (`Fn_get_audit_file_gives_the_columns_of_the_servers_version_whatever_the_level`).
  `sys.fn_get_audit_file_v2`, which this server has too, is not modelled either.

## Cryptographic functions

The key, certificate, encryption, signing and random-byte functions (`Typer.Cryptographic.cs`) have the type the server fixes,
whatever their arguments, and are nullable unless they are never NULL in any state. A call that encrypts, decrypts or signs with a
key it may not be able to use is `key-unusable`, a reason of its own, wherever it is read
([decision 0193](decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md)). Observed in
`FunctionObservationTests.Cryptographic.cs`, with a master key, certificates and keys the tests make and drop.

- **`KEY_ID(name)`**, **`CERT_ID(name)`** and **`ASYMKEY_ID(name)`** are `int`, **`KEY_GUID(name)`** is `uniqueidentifier`, and
  **`KEY_NAME(ciphertext or guid)`** is `nvarchar(4000)`; **`CERTENCODED(id)`** is `varbinary(8000)`. Each is a catalogue lookup,
  `out-of-range` whatever the project defines: NULL for a name, an id or a GUID that resolves to nothing, or to a key the caller
  can't see, and for a NULL argument
  (`A_key_or_certificate_function_is_null_for_a_name_or_id_that_resolves_to_nothing_and_for_a_null_argument`,
  `A_key_or_certificate_function_is_null_for_what_the_caller_cannot_see`).
- **`ENCRYPTBYKEY(guid, text [, flag, authenticator])`** is `varbinary(8000)`, `out-of-range` and `key-unusable`: NULL when the key
  isn't open in the session (`A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session`), for a
  GUID of no key, and for a text whose ciphertext would pass 8,000 bytes. **`ENCRYPTBYPASSPHRASE`**, **`ENCRYPTBYCERT`** and
  **`ENCRYPTBYASYMKEY`** are `varbinary(8000)` and `out-of-range`, for a text whose ciphertext would pass what the key takes and,
  in the key forms, an id that resolves to nothing
  (`An_encryption_is_null_for_a_text_whose_ciphertext_would_pass_8000_bytes_and_an_error_for_a_longer_max_text`). A `max` text is
  still `varbinary(8000)`; one over 8,000 bytes is an error (8152). The authenticator's and the flag's reasons are not the call's:
  a NULL authenticator or flag still encrypts.
- **Every decryption**, `DECRYPTBYKEY`, `DECRYPTBYPASSPHRASE`, `DECRYPTBYCERT`, `DECRYPTBYASYMKEY`, `DECRYPTBYKEYAUTOCERT` and
  `DECRYPTBYKEYAUTOASYMKEY`, is `varbinary(8000)` and `key-unusable`: NULL for a closed key, bytes that aren't its key's
  ciphertext, a wrong passphrase or password, and an authenticator that is wrong, missing or not asked for
  (`A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit`). Those that name a certificate or
  an asymmetric key are `out-of-range` as well. A wrong password to an asymmetric key is an error (15466), not NULL.
- **A decrypted value is no proof the key was right.** At compatibility level 160, `DECRYPTBYCERT` and `DECRYPTBYASYMKEY` often
  give bytes for another key's ciphertext (a certificate 42 times in 60, an asymmetric key all 60); at 170 they give NULL
  (`At_level_160_a_decryption_by_another_certificate_or_asymmetric_key_may_give_bytes_and_at_170_gives_null`). This is the server's
  behaviour, and the type claims only that the value may be NULL.
- **`SIGNBYCERT`** and **`SIGNBYASYMKEY`** are `varbinary(8000)`, `out-of-range` and `key-unusable`, and **`CERTPRIVATEKEY`** is too:
  NULL for a key that resolves to nothing, a protected private key without its password, a certificate with a wrong one, and a
  NULL text (`Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text`). A wrong password
  to an asymmetric key is an error (15466), not NULL.
- **`VERIFYSIGNEDBYCERT`** and **`VERIFYSIGNEDBYASYMKEY`** are `int`, NULL only for a NULL key id: an id that resolves to nothing,
  or to a key the caller can't see, gives 0, as do a NULL text and a NULL signature. So they take the id's reasons alone, and no
  value set is claimed (`Verifying_a_signature_is_null_only_for_a_null_key_id_and_0_for_one_that_resolves_to_nothing`).
- **`IS_OBJECTSIGNED`** is `int`, `out-of-range`: NULL for an object not signed by that thumbprint, and for any NULL argument. It
  gave only 1 or NULL, but no value set is claimed
  (`Is_objectsigned_is_null_for_an_object_not_signed_by_that_thumbprint_and_for_any_null_argument`).
- **`CRYPT_GEN_RANDOM(length [, seed])`** is `varbinary(8000)`. Of a literal length from 1 to 8,000 without a seed it is never null
  and exactly that many bytes, a length the engine sets, as `HASHBYTES` of a literal algorithm's is. Any other is `out-of-range`:
  NULL for a length outside 1 to 8,000 and a seed shorter than the length
  (`Crypt_gen_random_is_exactly_its_length_from_1_to_8000_and_null_outside_it_or_for_a_seed_shorter_than_it`). It is marked as not
  reading only its arguments, as `NEWID` is.
- **`CERTPROPERTY`**, **`ASYMKEYPROPERTY`** and **`SYMKEYPROPERTY`** give `sql_variant`, whose value's type depends on the
  property asked for, so they are unknown as `unsupported-sql-type`.
- A bare NULL where the server refuses one (8116), and an argument of a type not observed (an id that isn't `int`, a password that
  isn't a national string, a seed or a thumbprint that isn't `varbinary`), are not modelled
  (`The_cryptographic_functions_refuse_a_bare_null_and_an_argument_of_a_type_they_do_not_read`).
- Each is there at every compatibility level from 100 (`The_cryptographic_functions_are_there_at_every_compatibility_level`).
- `OPEN SYMMETRIC KEY` and `CLOSE SYMMETRIC KEY` are not modelled as statements yet, so a procedure that runs one has no result
  sets listed.

## Formatting, checksums and tests

`FORMAT`, `CHECKSUM`, `BINARY_CHECKSUM` and `ISNUMERIC` (`Typer.Formatting.cs`) have a type the server fixes whatever
they are given, and each is there at every compatibility level from 100
(`Format_rand_checksum_binary_checksum_and_isnumeric_are_there_at_every_compatibility_level`). Observed in
`FunctionObservationTests.Formatting.cs`; [decision 0157](decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md)
says why each claims what it does.

- **`FORMAT(value, format [, culture])`** of a number (not a `bit`) or a date or time, with a format and a culture of any
  string type: `nvarchar(4000)`, always `out-of-range`, since a format it can't apply gives NULL; NULL when the value is. A NULL
  format is the default one, and a NULL, empty or unknown culture is an error (9818), so neither adds its reasons. Past 4000
  characters it is an error (8152) under any options, never cut short or NULL
  (`Format_is_nvarchar_4000_of_a_number_or_a_date_and_null_for_a_null_value_or_a_format_it_cannot_apply`). Without a culture its
  text is the session language's, so no value is claimed. Any other value, the NULL literal among them, and a format or culture
  that isn't a string, it refuses when the procedure is created (8116), and those are not modelled
  (`Format_refuses_a_value_that_is_not_a_number_or_a_date_and_a_format_or_culture_that_is_not_a_string`).
- **`CHECKSUM(…)`** and **`BINARY_CHECKSUM(…)`**, of arguments or of every column (`*`): `int`, never null, over NULL arguments
  too. `CHECKSUM` refuses `xml`, `json`, `text`, `ntext`, `image`, a spatial or vector value and the NULL literal (8116);
  `BINARY_CHECKSUM` skips them, and is refused only when given nothing else (8184). Both read a `hierarchyid` and a `sql_variant`
  (`Checksum_and_binary_checksum_read_a_hierarchyid_and_a_sql_variant_and_no_other_type_without_a_scalar_model`), and an alias type is read as the type under it
  (`A_checksum_of_an_alias_type_reads_skips_or_refuses_it_as_the_type_under_it`). A call either
  refuses is not modelled, and nor is one of a value whose type isn't known exactly (`Typer.Opaque`); the `*`
  form is typed without checking the columns, since a table holding one it refuses gives no value at all
  (`Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls`).
- **`ISNUMERIC(x)`** of a string, a number, a `bit`, binary, a `uniqueidentifier`, a `datetime` or a `smalldatetime`, or the NULL
  literal: `int`, 0 or 1 (`min` 0 and `max` 1 `from` `{ "engine": "ISNUMERIC" }`), never null, since NULL gives 0. The other date
  and time types, `xml`, `json` and `sql_variant` it refuses (8116) (`Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null`).

## Bit and encoding functions

The functions that read a value's bits, `BASE64_ENCODE`, `BASE64_DECODE` and `TERTIARY_WEIGHTS` (`Typer.BitsAndBase64.cs`),
observed in `FunctionObservationTests.BitsAndBase64.cs`. Each is there at every compatibility level from 100
(`The_bit_base64_and_collation_functions_are_there_at_every_compatibility_level`). What the server refuses when the procedure
is created (8116), a bare NULL among it, is not modelled. None is ever NULL for a call that fails: the failure is an error
whatever the caller's `ANSI_WARNINGS` and `ARITHABORT`, so none has `arithmetic-overflow`, and `TRY_CONVERT`, `ISNULL`,
`COALESCE` and a `CASE` branch that is taken raise it too, as they do `SQRT`'s
(`A_bit_or_base64_call_that_fails_is_an_error_in_a_conversion_a_null_test_and_a_taken_branch`).

- **`LEFT_SHIFT(x, n)`**, **`RIGHT_SHIFT(x, n)`** and **`SET_BIT(x, offset [, bit])`** of an integer or a binary value: `x`'s type,
  by the rule the shift operators have ("Bitwise operators, shifts and the concatenation operator"), `varbinary(8000)` of
  `varbinary(max)`. **`GET_BIT(x, offset)`** is `bit`. `n` and the offset are integers, and the bit to set an integer or a `bit`.
  NULL only when an argument is, the bit to set too
  (`The_bit_functions_keep_their_values_type_and_are_null_only_for_a_null_argument`). A `bit`, a `rowversion`, a decimal and a
  string are refused as `x`. An offset outside `x`'s bits (9838), a bit that is neither 0 nor 1 (9839) and more than 8,000 bytes
  (8152) are errors (`The_bit_functions_refuse_what_they_cannot_read_and_fail_outside_a_values_bits`).
- **`BIT_COUNT(x)`** of the same: `bigint`, from 0 to the bits `x` has (`min` and `max` `from` `{ "engine": "BIT_COUNT" }`): 8, 16,
  32 or 64 for an integer, 8 for each byte of a binary type's length, and 64,000 for `varbinary(max)`, since a longer value
  is an error (`Bit_count_is_a_bigint_from_0_to_the_bits_its_value_has`).
- **`BASE64_ENCODE(x [, url_safe])`** of a binary value: `varchar(8000)`, or `varchar(max)` of more than `varbinary(6000)`. The flag
  is an `int` or a `bit`. NULL only when `x` is: a NULL flag is read as 0
  (`Base64_encode_is_varchar_8000_or_max_past_6000_bytes_and_reads_a_null_flag_as_0`).
- **`BASE64_DECODE(s)`** of a `char` or a `varchar`: `varbinary(8000)`, max of max, NULL only when `s` is. Text that isn't Base64 is an
  error (9803), and a national string is refused
  (`Base64_decode_is_varbinary_8000_or_max_and_text_that_is_not_base64_is_an_error`).
- **`TERTIARY_WEIGHTS(s)`** of a `char` or a `varchar`: `varbinary` of two bytes for each of its length, at most 8,000, max of max.
  Always `out-of-range`: it is NULL for a string whose collation has no tertiary weights, as the server's default has not, and
  a collation isn't followed through expressions
  (`Tertiary_weights_is_two_bytes_a_character_and_null_unless_its_collation_has_them`).
- **`COLLATIONPROPERTY`** is `sql_variant`, so unknown (`unsupported-sql-type`, `Collationproperty_is_sql_variant`).

## JSON paths and UNISTR

`JSON_PATH_EXISTS` and `JSON_MODIFY` (`Typer.JsonPaths.cs`) read a document of any string type or JSON and a path of any string
type, and `UNISTR` (`Typer.StringFunctions.cs`) a string; each is there at every compatibility level from 100
(`Json_path_exists_json_modify_and_unistr_are_there_at_every_compatibility_level`). Observed in
`FunctionObservationTests.JsonPathsAndUnistr.cs`. A document or path that isn't a string or JSON, and the NULL literal as a path,
the server refuses (8116), and those are not modelled; so is a literal path it can't read, which it refuses too (13607), read as
`JSON_VALUE`'s is, after `JSON_MODIFY`'s `append`.

- **`JSON_PATH_EXISTS(document, path)`**: `int`, 0 or 1 (`min` 0 and `max` 1 `from` `{ "engine": "JSON_PATH_EXISTS" }`), NULL only
  when the document is (its reasons): text that isn't JSON gives 0, and a NULL path is an error (8116) when it runs
  (`Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document`).
- **`JSON_CONTAINS(document, value [, path [, mode]])`** of a `json` document: `int`, 0 or 1 (`min` 0 and `max` 1 `from`
  `{ "engine": "JSON_CONTAINS" }`). NULL when the document is, and where the path finds nothing, a `strict` path too; without a
  path it looks in an array's items, so over an object it is NULL. So it always has `json-null-or-absent`. A NULL value to
  search for gives 0, and a NULL mode is the default, so the reasons of neither are the call's; a NULL path (8116), a path it
  can't read (13607) and a mode other than 0 or 1 (13692) are errors
  (`Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value`). The value is a string, an integer,
  a decimal or a `bit`, the path a string, and the mode an `int`. The server refuses a document held as text, a `FOR JSON`
  subquery's and a constructor's without `RETURNING json` among them, so one is modelled only where it is known to be `json`: a
  table's column or a variable declared so, a constructor `RETURNING json`, or a conversion to `json` that is itself modelled,
  which is one of a `json` column or of live JSON. `CAST` to `json` of any other text is unknown, and the call with it
  (`Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level`).
- **`JSON_MODIFY(document, path, value)`**: the document with the value written at the path, as live JSON, which `FOR JSON` and
  the constructors nest as JSON, alone, under `JSON_QUERY`, through a subquery or a derived table, and which a variable holds as
  text, escaped as a string (`Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable`). Its text
  is `nvarchar(max)`, `json` of a `json` document. NULL only when the document is: a NULL value removes the key under a lax path
  and writes `null` under a strict one, and a NULL path, a document that isn't a JSON object or array, a path it can't use and a
  strict path that finds nothing are errors
  (`Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document`). Now that its content is typed,
  `FOR JSON` is seen to nest it: the key holds the object, not a string
  (`For_json_nests_json_modify_s_result_as_json_alone_and_under_json_query_but_not_through_a_variable`). A value of a date,
  `money`, binary, `uniqueidentifier` or `xml` type the server refuses, and that is not modelled; live JSON is read as a value,
  though a `json` one is refused, since then no value comes back.
- **What `JSON_MODIFY` writes** (`JsonPathWrite`, the write beside `JsonPathWalk`'s read;
  [decision 0160](decisions/0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md)). Where the
  document's shape is known (a declared column, JSON built here, an earlier `JSON_MODIFY`, a literal document) and the path is a
  literal read as above, it holds that shape with the value written; observed in `FunctionObservationTests.JsonModify.cs`:

  | The path finds | Under a lax path | Under a strict path |
  |---|---|---|
  | a key the object has, or may have | the value replaces it in its place; a value that may be NULL makes the key left out when null, and the NULL literal removes it | the value replaces it, `null` for NULL; where the key isn't there, an error (13608) |
  | a key the object doesn't have | added at the object's end, spelled as the path spells it, the same way | an error: no value |
  | an index of an array | the item replaced, `null` for NULL; past the end, nothing changes | the same; past the end, an error |
  | no place on the way (a missing key, a scalar, `null`, a key of an array) | nothing changes | an error |
  | an index of an object, the last step or one on the way, with `append` too | not known: SQL Server 2025 changes nothing, and 2022 wrote a key called `$` ([decision 0293](decisions/0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md)) | not known |
  | with `append`, an array | the value added as its last item, `null` for NULL | the same |
  | with `append`, a missing key whose object is there | an array of the value | an error |
  | with `append`, anything else | nothing changes | an error (13621) |

  A document of the type `json` doesn't write a `float` or a `real` past the range of its decimals of 10 places. By default that is an
  error, and with the caller's `ANSI_WARNINGS` and `ARITHABORT` off a new key holds `null` and anything else stays as it was
  (`Json_modify_of_the_type_json_does_not_write_a_number_past_its_range`). So unless one of the two is declared on, a write of such
  a number, of a `sql_variant` or of a value whose type isn't known gives JSON whose shape is unknown.

  The value is written as `FOR JSON` writes it (`Json_modify_writes_a_value_as_for_json_does_a_string_escaped_and_json_nested`): a
  string escaped, JSON nested, `bit` as `true` or `false`. A value that may be written raw (a `CASE` of a string and
  `JSON_QUERY`, which is written unquoted where it gives the string:
  `Json_modify_writes_a_value_whose_json_form_differs_by_row_as_raw_text_where_it_is_not_json`) may make text that isn't JSON, so the
  call is unknown, naming the value and keeping its reason; so is one whose document isn't known to be JSON ("Text written raw into JSON"). A document that is a scalar is an error (13609), so any JSON becomes any
  object or array, and `$` alone is refused (13619) unless appended to, which is not modelled. A key the document may hold spelled
  otherwise than the path spells it, as "Paths into JSON" says, isn't found, and the server adds the key a second time
  (`Json_modify_finds_a_key_only_as_it_is_spelled_and_otherwise_writes_it_a_second_time`), so the result is unknown, naming it.
  Anything else is unknown, saying which part isn't known: a path that isn't a literal, a document whose shape isn't known, or a
  write into JSON whose shape refers to itself; and a write that always fails (a strict path to a key the object never has) is
  unknown, saying every call is an error.
- **`UNISTR(s [, escape])`** of strings: `s`'s type made varying, of its length (`nchar(4)` gives `nvarchar(4)`), max staying
  max, whatever the escape character; an escape writes one character, or two for one past U+FFFF, so the text is never longer.
  NULL when an argument is; an escape it can't read is an error (9841)
  (`Unistr_keeps_its_strings_type_and_length_varying_and_is_null_only_for_a_null_argument`). A literal escape character that
  isn't one character from U+0020 to U+007E is refused (9843) and not modelled. A `varchar` needs a UTF-8 collation (9844
  otherwise), which inference doesn't track: it is typed as where the collation is one, since anywhere else the procedure gives
  no value ([decision 0157](decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md)).

## Fuzzy matching

SQL Server 2025's fuzzy-matching functions (`Typer.FuzzyMatching.cs`), observed in `FunctionObservationTests.FuzzyMatching.cs`.
They need no `PREVIEW_FEATURES` and are there at every compatibility level from 100
(`The_fuzzy_matching_functions_need_no_preview_features_and_are_there_at_every_compatibility_level`). Each reads two strings of
one kind, fixed or varying, not max, or the NULL literal, and is NULL only when an argument is
(`The_fuzzy_matching_functions_are_int_but_jaro_winkler_distance_a_float_and_null_only_for_a_null_argument`). The ranges hold
over pairs of strings at their edges, empty, as long as a string may be, and with surrogate pairs, and are the ones Microsoft's
reference gives (`The_fuzzy_matching_functions_stay_within_their_ranges_over_strings_at_their_edges`).

- **`EDIT_DISTANCE(a, b [, maximum])`**: `int`, from 0 (`min` 0 `from` `{ "engine": "EDIT_DISTANCE" }`). The maximum distance is
  an integer, converted to `int`, so a `bigint` may overflow (`arithmetic-overflow`). Past a maximum m from 0 the result is
  m + 1, so a literal m, read through parentheses and one sign (`-0` is 0), gives `max` m + 1 from the same source: with
  `EDIT_DISTANCE(p.name, @search, 2)` the result is 0 to 3. A negative maximum is ignored and a NULL one makes the result NULL,
  so neither bounds it, nor does 2147483647, one more than which isn't an `int`. A variable, a parameter, a column or an
  expression bounds it the same way when the query runs, but inference reads only a literal's value, so it claims no bound
  from one (`Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored`). This is observed on
  SQL Server 2025 RTM-CU10, the build the tests pin; earlier builds, on which the functions were in preview, may differ.

  The result is also never more than the longer declared length of its two strings: a string of n characters is at most n
  edits from any other no longer, and a declared length of n holds at most n characters in every collation, n bytes of
  UTF-8 or double-byte `varchar`, or n code units of `nvarchar`, surrogate pairs among them. A fixed-length string's trailing
  spaces aren't counted, which only makes the distance less
  (`Edit_distance_is_never_more_than_the_longer_declared_length_of_its_strings`). The length is read only where it is
  declared: a column, a variable or parameter, a string literal, or a `CAST`, `CONVERT` or their `TRY_` forms to a type of a
  stated length, each through parentheses and with or without its own `COLLATE`. Of anything else only the longest string
  the function accepts is known, 8000, or 4000 when both strings are `nchar` or `nvarchar`. A NULL literal makes the result
  NULL, so it bounds nothing. With a literal maximum too, the smaller bound is the one claimed: `EDIT_DISTANCE(p.name, 'ab')`
  over a `varchar(40)` column is 0 to 40.
- **`EDIT_DISTANCE_SIMILARITY(a, b)`** and **`JARO_WINKLER_SIMILARITY(a, b)`**: `int`, 0 to 100.
- **`JARO_WINKLER_DISTANCE(a, b)`**: `float`, 0 to 1. A `float` is written into JSON with 16 significant digits, which can't
  carry a value past an inclusive bound of 0 or 1, so the range holds wherever it is read.

A max string, a `varchar` beside an `nvarchar`, a value that isn't a string and a maximum distance that isn't an integer the
server refuses (8116), and those are not modelled. A SQL collation it refuses too (9847), the default of many databases among
them: a procedure that makes such a call is created, and fails when it runs. Inference doesn't track an expression's
collation, so a call is typed as where its collation is a Windows one, since anywhere else no value comes back
([decision 0157](decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md);
`The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation`).

## Vector functions

SQL Server 2025's vector functions (`Typer.Vectors.cs`), observed in `VectorObservationTests`. They need no `PREVIEW_FEATURES`
and are there at every compatibility level from 100 (`The_vector_functions_are_there_at_every_compatibility_level`). Each is
NULL only where a vector, the metric or the norm is, the NULL literal among them, a zero vector giving a value
(`The_vector_functions_are_null_only_for_a_null_argument`). A vector is read as it is declared (the Inference README, "Vectors").

- **`VECTOR_DISTANCE(metric, a, b)`** and **`VECTOR_NORM(v, norm)`**: `float`. Each sums over the items as `float32`, so past
  `real`'s range it overflows: an error by default, and NULL with the caller's `ANSI_WARNINGS` and `ARITHABORT` off
  (`arithmetic-overflow`). The `cosine` metric and the `norminf` norm don't sum, and don't overflow at `real`'s largest,
  most negative and smallest items, so a literal `'cosine'` or `'norminf'`, in any case (and the metric with trailing spaces,
  which a norm may not have), gives no such reason. A variable or any other expression may name a metric or norm that sums, so it keeps the reason
  (`Vector_distance_and_vector_norm_are_float_and_overflow_past_real_only_where_they_sum`).
- **`VECTOR_NORMALIZE(v, norm)`**: a vector of its argument's dimensions, as "Vectors" types one, which SQL Server stores as
  that `vector(n)`. It divides by the norm, and overflows as `VECTOR_NORM` does; a zero vector stays the zero vector
  (`A_vector_scaled_by_its_norm_keeps_its_dimensions_and_a_zero_vector_stays_zero`). Of the NULL literal, whose dimensions aren't
  known here, it is not modelled.
- **`VECTORPROPERTY(v, property)`**: `sql_variant`, and unknown (`unsupported-sql-type`), as the other functions of the type are
  (`Vectorproperty_is_sql_variant_and_null_for_a_property_it_does_not_know`).

A value that isn't a vector where one is read, text and `json` among them, a metric or norm that isn't a string or is a max
one, vectors of
two dimensions, and a literal metric or norm the server doesn't know (42201, 42210) the server refuses, and those are not
modelled (`The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know`).
`VECTOR_SEARCH` stays unknown: on RTM-CU10 it needs `PREVIEW_FEATURES`, so its syntax may yet change.

## AI functions

SQL Server 2025's AI functions (`Typer.AiFunctions.cs`), observed in `VectorObservationTests`. Neither needs
`PREVIEW_FEATURES`. `AI_GENERATE_EMBEDDINGS` compiles at every compatibility level from 100; `AI_GENERATE_CHUNKS` parses only
from 170 (`Ai_generate_chunks_needs_compatibility_level_170`), so in a project known to be below it is unknown, and at a level
not known it is typed
([decision 0067](decisions/0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).

- **`AI_GENERATE_CHUNKS(SOURCE = s, CHUNK_TYPE = FIXED, CHUNK_SIZE = n [, OVERLAP = p])`** in FROM: `chunk`, the source's string
  type made varying (`char(n)` gives `varchar(n)`, `nchar(n)` `nvarchar(n)`, max staying max); `chunk_order` and `chunk_offset`
  `bigint`; `chunk_length` `int`. None is ever NULL, though the server describes each as one that may be: a NULL or empty
  source gives no rows, and a source of spaces, one shorter than a chunk, a chunk of one character, surrogate pairs and every
  overlap, up to the most, 50 per cent, give a value in each column of each row
  (`Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source`;
  [decision 0184](decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md)). A source that isn't `char`,
  `varchar`, `nchar` or `nvarchar` the server refuses (8116), and that is unknown
  (`Ai_generate_chunks_refuses_a_source_that_is_not_a_string`); so is the NULL literal, which gives no rows. The server also
  reads `ENABLE_CHUNK_SET_ID = 1`, which adds `chunk_set_id`, but ScriptDom 180.140 doesn't parse it, so a script that names it
  doesn't parse.
- **`AI_GENERATE_EMBEDDINGS(input USE MODEL m [PARAMETERS p])`**: `json`, as the server stores it, so JSON text in a rowset and
  JSON in `FOR JSON`, whose content is the model's answer, which no schema here says. It may be NULL (`function-result`): the
  model, reached over the network when the query runs, decides what comes back. It compiles given an external model, with
  REST endpoints off on the server (`Ai_generate_embeddings_is_json_and_compiles_without_calling_its_model`, which makes a model
  in a database of its own and never calls it).

## Regular expressions

SQL Server 2025's scalar regular-expression functions (`Typer.RegularExpressions.cs`), observed in
`FunctionObservationTests.RegularExpressions.cs`. **`REGEXP_REPLACE`**, **`REGEXP_SUBSTR`**, **`REGEXP_INSTR`** and
**`REGEXP_COUNT`** are there at every compatibility level from 100, so no level is checked; **`REGEXP_LIKE`** needs 170 (195
below it) and is a condition, which filters rows and chooses branches and proves nothing about a column; where a value goes the
server refuses it (156), and it is unknown, saying so (`Regexp_like_is_a_condition_refused_as_a_value`). Each checks its
arguments when the procedure is created (8116): the string searched and a replacement may be any string, a pattern any string
but max, flags only `char` or `varchar` and not max, and a start, an occurrence, a return option or a group only a `smallint`,
an `int` or a `bigint`, which is converted to `int` and so may overflow (`arithmetic-overflow`). A literal it can check is
refused too (19301, 19303): a start or an occurrence below 1, `REGEXP_REPLACE`'s occurrence or a group below 0, a return
option other than 0 or 1, a flag other than `c`, `i`, `s` and `m`. A call it refuses, or one of a type it isn't observed to
read, is not modelled. A literal pattern it can't read is refused as well, which isn't checked: nothing typed of a procedure
the server never creates is a claim
(`The_regular_expression_functions_but_regexp_like_are_there_at_every_compatibility_level_and_refuse_what_they_cannot_read`).
A pattern it can't read at run time, or a start or occurrence out of range, is an error, never NULL.

- **`REGEXP_REPLACE(s, pattern [, replacement [, start [, occurrence [, flags]]]])`**: `varchar(8000)` or `nvarchar(4000)` as `s`
  is, max when `s` or the replacement is, whatever the pattern is; a longer result is cut short, not an error, in UTF-8 too.
  NULL when any argument is. Of a fixed-length string the server describes `char(8000)` or `nchar(4000)`, a length the value
  doesn't have until it is stored, so that is not modelled
  (`Regexp_replace_is_8000_bytes_or_max_of_its_strings_kind_and_cuts_a_longer_result_short`).
- **`REGEXP_SUBSTR(s, pattern [, start [, occurrence [, flags [, group]]]])`**: `s`'s type made varying, of its length, max
  staying max; always `out-of-range`, since it is NULL when nothing matches, for a start past the end, and for an occurrence
  or a group past those there are (`Regexp_substr_is_its_strings_length_varying_and_null_when_nothing_matches`).
- **`REGEXP_INSTR`** and **`REGEXP_COUNT`**: `int`, over max too, from 0 (`min` 0 `from` the function), 0 when nothing matches;
  NULL when an argument is. A NULL return option is taken as the default, which is not modelled: its reasons are kept
  (`Regexp_instr_and_regexp_count_are_int_from_0_and_null_only_for_a_null_argument`).

**`REGEXP_MATCHES(s, pattern [, flags])`** and **`REGEXP_SPLIT_TO_TABLE(s, pattern [, flags])`** are table sources, in `FROM`, a
join or `APPLY` (`Typer.RegexpTable`, bound as `STRING_SPLIT` is), observed in `FunctionObservationTests.RegularExpressionTables.cs`.
Their columns are fixed, and each is never null, since a NULL string, pattern or flags gives no rows, and so does no match for
`REGEXP_MATCHES`; `REGEXP_SPLIT_TO_TABLE` gives a row for each piece, an empty one `''` too, and one for a string with no
separator (`Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument`):

- `REGEXP_MATCHES`: **`match_id`**, a `bigint` from 1 (`min` 1 `from` `{ "engine": "REGEXP_MATCHES" }`); **`start_position`**
  and **`end_position`**, `int`, with no range claimed; **`match_value`**, of the string's own type and length; and
  **`substring_matches`**, `json`, which `FOR JSON` nests as JSON, alone, under `JSON_QUERY`, through a subquery and a `json`
  variable, and escapes through an `nvarchar(max)` one
  (`Substring_matches_nests_as_json_in_for_json_and_through_a_json_variable_but_not_through_a_string`): an array of
  `{"value", "start", "length"}`, a string and two integers, every key always there, an item for each capturing group, named or not,
  in the order the groups open, or one for the match itself when the pattern has none; a group that takes no part gives `null` in
  all three (`out-of-range`)
  (`Substring_matches_is_an_array_of_value_start_and_length_for_each_group_or_for_the_match_without_one`). A literal pattern's
  groups are read (`RegexpGroups`, checked against the server's count in
  `Substring_matches_has_an_item_for_each_group_of_a_literal_pattern_counted_as_the_server_counts_them`), so the array has that
  many items. A group always takes part, and its item is never null, when neither it nor any group around it may match nothing by
  its quantifier (`?`, `*`, `{0,…}`, lazy or not; `+` and `{1,…}` keep it) and no alternative (`|`) is beside it or beside any group
  around it (`Substring_matches_gives_null_only_for_a_group_that_may_take_no_part`): items of one kind are an array of that many,
  of both kinds a tuple. Any other pattern, or one of a form the reader doesn't read, gives at least one item, any of which may be
  null.
- `REGEXP_SPLIT_TO_TABLE`: **`value`**, of the string's own type and length, and **`ordinal`**, a `bigint` from 1.

Of a fixed-length string the server describes `match_value` and `value` as that type (`char(5)`), a length their values don't
have, so those two are not modelled there. Each call numbers its rows from 1, so under `APPLY` a number repeats across the outer
rows, and no key is claimed; under `OUTER APPLY` every column may be NULL, as any outer side's is
(`Regexp_matches_and_regexp_split_to_table_number_their_rows_from_1_within_each_call`). The arguments are checked as the scalar
functions' are, the string, the pattern and the flags (`Regexp_matches_and_regexp_split_to_table_refuse_what_the_scalar_functions_refuse`).
Both need compatibility level 170 (208 below it), so in a project whose level is known to be below it they are unknown
(`unsupported-source`), and at a level not known they are typed
(`Regexp_matches_and_regexp_split_to_table_need_compatibility_level_170`;
[decision 0067](decisions/0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).
Many rows.

## `STRING_AGG`

`varchar(8000)` for a `varchar` or `char`, `nvarchar(4000)` for an `nvarchar` or anything that is not a string, max over max.
NULLs are skipped, so it is NULL when every value is (the argument's reasons), and over no rows without `GROUP BY`
(`empty-aggregate`); a NULL separator does not make it NULL. Past its limit it is an error (9829) under any session options
(`String_agg_is_8000_bytes_unless_max_and_null_over_no_rows_or_only_nulls`,
`String_agg_past_its_limit_is_an_error_even_under_the_callers_ansi_warnings_and_arithabort_off`).

## `GENERATE_SERIES`

In `FROM`, a join or `APPLY` it is a relation of one column, `value` (`Typer.GenerateSeries`, bound as `OPENJSON` is), never null, of
its arguments' one integer type, or of the type `COALESCE` gives decimals all named `decimal` or all `numeric`
(`GENERATE_SERIES(@n numeric(5,1), 3.25)` is `numeric(6,2)`); any other mix, a `decimal` column beside a decimal literal (a
`numeric`) included, is an error (5373), and is not modelled. A NULL argument, or a step the wrong way, gives no rows
(`Generate_series_gives_value_of_its_arguments_type_never_null_and_no_rows_for_a_null_argument`). Many rows.

## `STRING_SPLIT`

In `FROM`, a join or `APPLY` it is a relation (`Typer.StringSplit`, bound as `GENERATE_SERIES` is) of `value`: the string's
type made varying, of its length (`char(5)` gives `varchar(5)`), max staying max, `nvarchar` if the separator is; never null,
since a NULL string gives no rows and an empty piece is `''`. With the literal 1 as its third argument it has `ordinal` too, a
`bigint` from 1 (`min` 1 `from` `{ "engine": "STRING_SPLIT" }`); with 0 or NULL, or without it, it hasn't. The server reads any
constant integer there (`CAST(1 AS bit)`, `1 - 0`), which only as a literal is read here: any other third argument is unknown.
It refuses a variable or column (8748), another value (4199), and a string or a decimal (8116); a NULL separator or one longer
than a character is an error (214); a string that isn't a string is refused (8116) and not modelled
(`String_split_gives_value_of_its_strings_type_varying_never_null_and_ordinal_only_when_asked`). Many rows. It needs
compatibility level 130 (208 below it), so in a project whose level is known to be below it is unknown (`unsupported-source`),
and at a level not known it is typed, since a statement that can't find it fails rather than giving other columns
(`String_split_needs_compatibility_level_130_and_has_its_ordinal_from_there`;
[decision 0067](decisions/0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).
