# A declared parameter the procedure refuses is warned of

**Date:** 8 Dec 2026

**Extends** [decision 0143](0143-a-parameter-s-json-may-be-declared.md), under which a declared parameter's JSON is a claim about
every caller, and [decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md), whose rules say which
values a procedure's reads fail on.

**Decision.** Where a procedure's parameter is declared to hold JSON of a schema, and the schema allows a value that a read
certain to run fails on, haruspex gives HAR2107, a warning that names such a value. The declaration still wins: the generated
types and the IR are as they were. The warning is never wrong, so it is given only with a value that proves it, and silence
says nothing.

1. **The tree.** The procedure's reads of the parameter are read as 0181 reads an undeclared one, with what a callee it passes
   the parameter to whole reads (6n-b), into the same tree: what each place keeps and fails on, now with each failure's read and
   each `OPENJSON … WITH` column certain to run that converts the value there, by its type. The tree is only consulted: what is
   inferred and typed doesn't change.
2. **What is counted.** Four failures, each from a read certain to run by 0181's rule 3:
   - a key a strict read requires, which the declaration leaves optional;
   - a kind a strict read fails on (an object at a scalar column, a scalar at `JSON_QUERY`, null at a row path, an array where
     the path starts with a key), which the declaration allows there;
   - a value a `WITH` column can't convert, which the declaration allows there: a boolean at a numeric or date and time type; a
     number at `uniqueidentifier`; a string that doesn't convert, at every numeric, date and time, `bit` and `uniqueidentifier`
     type; a number with a fraction at an integer type;
   - a scalar at the top, which every JSON read fails on (13609).
3. **The value.** Each warning names a JSON value built to reach the failing place: an object for each key on the way, and for
   each row a one-item array, or the object itself, since `OPENJSON … WITH` reads an object as one row. Each key the declaration
   requires is filled, and so is each key a strict read on the way requires, with a value every read there takes, so the value
   fails where the warning says. A string that must not convert is `"x"`, repeated to the declaration's least length: no number,
   date or GUID is a string of `x` (a `"-"` converts to 0 at `int`, observed). The value is written as the observation test sends
   it, without spaces, and never shortened: it is the smallest the declaration allows, and the fixture's longest is 112
   characters. At a `char` or `varchar` parameter, a value with a character past ASCII isn't named: the code page may turn it
   into another by best fit (`ŭ` into `u`) where a caller sends it as written, and a caller may send it so or escaped (0143), so
   it may reach the read as a value the read takes (observed). Nor is a value longer than the parameter, which is cut short and
   fails as text that isn't JSON (13609), not at the read. Each counts as can't say.
4. **The schema is asked.** The declared schema translated into the IR is wider than the schema (`"integer"` is any number,
   `pattern` is dropped), so it can't prove a value allowed. Each value is put to the schema itself, by an evaluator of its
   keywords that answers yes, no, or can't say. A warning needs a yes.
5. **Certain to run covers the value.** A read certain to run is reached by every call that doesn't fail first, as nothing before
   it in the body can end the call without an error (0181's rule 3). A call that fails first, on another read of the value, still
   fails, and the fillers are chosen so that the reads before it take the value. So a value that reaches the read fails the call.
6. **The remedies.** Each warning says what to declare, or how to relax the read. What to declare at a column that converts the
   value is a type every value of which it converts, with the column's range where JSON Schema can state it: `"integer"` with
   the integer type's `minimum` and `maximum` (`tinyint` refuses -1, 244; `int` 2147483648, 248), and `"number"` with
   `real`'s (±3.4028235e38) or `float`'s (±1.7976931348623157e308) (`real` 1e39, 8115); a decimal's or money's range, without
   the numbers written with an exponent, as amended below (`decimal(9,3)` refuses 1000000, 8115). A date type's range is named in words, as JSON Schema can't state it on a
   string: from 0001-01-01 at `date`, `datetime2` and `datetimeoffset`, from 1753-01-01 at `datetime`, and from 1900-01-01 to
   2079-06-06 at `smalldatetime`; and `time`'s forms, as `"format": "time"` allows some the column refuses (241): an
   upper-case `Z`, an offset within ±14:00, no leap second, and at most nine fractional digits (each observed). `bit` takes `"boolean"` and `uniqueidentifier` `"uuid"`, whole.
7. **Whatever the session's options.** Each conversion counted fails the call under default options and again with
   `ANSI_WARNINGS` and `ARITHABORT` off (observed, `ParameterReadObservationTests`), so no warning rests on them; but for a
   number past a column's range, amended below, which rests on the session the project declares.
8. **What is left silent.**
   - Where the schema can't say: a `pattern`, a `format` other than `date` or `uuid`, `patternProperties` or `propertyNames`
     over an object with keys, a `$ref` beside other keywords, a `$id` below the document's root, or a keyword it doesn't know.
   - A string the declaration lists (`enum` or `const`), at a column that converts some strings: which strings convert isn't
     modelled, so only `"x"` is tried, and a warning is given only where the schema allows that.
   - A string of format `date` at a date column, which converts.
   - Ranges: a number past a column's range where the project declares no session that makes an overflow an error (amended
     below), a string longer than a column's length, and a string past `JSON_VALUE`'s 4,000 units. Each fails, or is lost, only for
     some values or some sessions.
   - A key a closed declared object never has: HAR2102 says so of the path already.
   - A function's parameter: its reads run only as its callers call it.
   - A read not certain to run, or a parameter assigned before it.
   - A number written with a fraction of zero (`1.0`, `1e2`) at an integer type: JSON Schema's `"integer"` allows it, and the
     column refuses it (245, observed), but `JSON.stringify` never writes it, so a caller through the generated code never sends
     it, and no declaration could rule it out.
   - A value with a character past ASCII at a `char` or `varchar` parameter, and a value longer than the parameter (rule 3).

**Consequences.** HAR2107 is given where a declaration and the procedure disagree. The fixture `tests/fixtures/waybills` holds each warning and
each case left silent, and `DeclaredContradictionObservationTests` calls each procedure with each value named and holds that it
fails, then with the remedy in the SQL applied and holds that it doesn't. No corpus declares a parameter's JSON, so no corpus
gains a warning; `parcels.quote_options` reads its declared parameter lax only, so it gains none. `check --baseline` judges a
parameter's content by a value of the same kind
([decision 0185](0185-a-baseline-s-json-content-is-judged-by-a-witness.md)).

**Alternatives.**
- *Compare the translated declaration with the inferred schema.* Simpler, but the translation is wider than the schema, so it
  would name values the schema refuses, and be wrong.
- *Replace the declaration by what is inferred where they disagree.* A declaration is a person's claim about every caller (0143);
  haruspex reports where the procedure refuses it, and leaves it to them.
- *Warn wherever the inferred schema is narrower.* That includes values a read only loses, and values a column converts for
  some strings only, so it would be wrong where the server takes the value.
- *Shorten a long value, with the whole in `explain`.* `explain` reads only the IR, so keeping the value there would change the
  IR; the values are small by construction instead.

**Amended** (6n-e, 9 Dec 2026). Three failures at a `WITH` column that converts a number are added to rule 2's list: a number
past the column's range, where the project declares a session under which an overflow is an error; a number written with an
exponent, whatever the session; and a number with a fraction at `bit`, whatever the session. Observed at compatibility levels 160 and 170 alike, under each of the four combinations of the
caller's `ANSI_WARNINGS` and `ARITHABORT` (`ParameterReadObservationTests`):

- **Past the range, by the session.** A number past an integer type's range fails with 244 or 248, and one past a decimal's,
  money's, `real`'s or `float`'s with 8115, where either option is on; a decimal or money value with a digit past the column's
  scale is rounded first, so `999.995` overflows `decimal(5,2)`. With both off the call goes on. The project knows its callers'
  options only from the config file's `session` block (0038), so the warning is given only where it declares `ansiWarnings` or
  `arithAbort` on (`SessionOptions.OverflowIsAnError`). With nothing declared it is silent, and counted (`ParameterReads.Refused.Overflows`): a
  caller with both options off is a caller the declaration allows, as 0038 says, and a driver's defaults say nothing of the other
  clients that call the same procedures. A `SET ANSI_WARNINGS OFF` or `SET ARITHABORT OFF` in the procedure, or in any routine it
  may call, overrides the caller's for what runs after it, so that option counts as not declared: with both set off the call runs
  whatever the caller set, and with one, it runs for a caller with the other off
  (`A_set_of_either_option_off_in_the_body_or_a_callee_overrides_the_callers`). `SET ANSI_DEFAULTS OFF` sets `ANSI_WARNINGS` off
  as well, and leaves `ARITHABORT` as it was, so it counts as `SET ANSI_WARNINGS OFF`. Which statements run before the read isn't
  followed, so a `SET` anywhere in those routines counts.
- **The value past the range** is the nearest on each side, written out: an integer type's least less one and greatest plus one;
  a decimal's or money's greatest and least with a 5 in the next place (`999.995`, `-922337203685477.58085`); `real`'s
  ±3.4028236e38. The schema decides as before (rule 4), so a declared `minimum`, `maximum`, `exclusiveMinimum` or
  `exclusiveMaximum` that refuses that value keeps the warning silent, and one that allows it doesn't. The generated function now
  checks those bounds too, so it refuses a caller's value past them before anything is sent
  ([decision 0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md)); the schema as written still decides here. Where the schema can't say, it is silent; it says of `multipleOf` exactly since 6n-h
  (amended below). A number is compared as the exact value its text writes, whatever
  its size or exponent: a `decimal` rounded `1e-30` to 0, so `maximum: 0` allowed it, and couldn't hold `1e29` (fixed in 6n-f,
  `A_number_is_compared_exactly_whatever_its_size_or_exponent`).
  `float` is silent: no number a double holds is past its range.
- **A number written with an exponent.** The column converts the JSON text as a string is converted, and the integer types, `bit`,
  the decimals and money take no exponent in a string: `1e+21` fails with 245 at an integer type and `bit`, 8114 at `bigint`, a
  decimal and `numeric`, 235 at `money` and 293 at `smallmoney`, and so does `1e-7`, whatever the options. `real` and `float`
  take it. `JSON.stringify` writes a number of 1e21 or more, and one under 1e-6 but for 0, this way (`1e+21`, `1e-7`), so the
  witness is the text the generated function sends for a number the declaration allows: `1e+21` and `-1e+21` at an integer type,
  `bit` or a decimal (a decimal of more than 21 integer digits holds the number, and still refuses the text), and `1e-7` at a
  decimal or money, within any range they have. Rule 8's `1.0` and `1e2` stay silent, as the generated code never writes them.
- **Not through `json`.** A `json` parameter keeps each number written out (`1e+21` as `1000000000000000000000.0000000000`), so
  a column reading it converts the number, not the text: `1e-7` converts at a decimal or money, `1e+21` is an overflow at an
  integer type and converts at a decimal that holds it, and only `bit` still fails on it, whatever the options; a number past a
  range overflows as before (`A_json_parameter_writes_its_numbers_out_so_an_exponent_fails_only_at_bit`). So where the parameter
  is `json`, or any routine the procedure may call takes a `json` parameter (a string passed to one becomes `json` there), only
  `bit`'s exponent is named.
- **The remedy** at an integer type stays rule 6's: its `maximum` is under 1e21. At a decimal or money, the range alone still
  allows `1e-7` (and, at a decimal of more than 21 integer digits, `1e+21`), so the remedy is `"anyOf": [{"const": 0}, {"type": "number", "minimum": 1e-6, "maximum": 999.99}, {"type":
  "number", "minimum": -999.99, "maximum": -1e-6}]` (at `decimal(5,2)`), each branch with its own type and bounds: a bound beside
  `anyOf` isn't read into the generated types, which would then take any JSON. `multipleOf` of the scale would also rule the
  exponent out, but validators disagree on a fractional `multipleOf` (some refuse 0.07 as a multiple of 0.01), so it could refuse
  values the server takes. Or read the path as `float`, or as a string converted with `TRY_CONVERT`. The bounds are written in
  each branch, with its type, rather than beside `anyOf` with `minimum` and `maximum` alone in the branches: that is stricter,
  and keeps the generated parameter a number (`Each_exact_numeric_remedy_applied_is_silent` applies it, with a session declared
  and without). At a decimal of 21 integer digits or more each branch stops at 999999999999999868928, the greatest double under
  1e21, and -999999999999999868928 instead of at the range's end: past 21 digits the range holds 1e21, and at 21 its greatest
  (999999999999999999999) is 1e21 as a double, so a validator that compares doubles would take 1e21, which `JSON.stringify`
  writes as `1e+21`. An exclusive bound of 1e21 would allow 999999999999999999999.5 at 21 digits, past the range.
- **A number with a fraction at `bit`.** `bit` converts every whole number (`2` and `-1` to 1) but fails on a fraction, `0.5`,
  `-0.5` or `1.5`, with 245 under all four combinations, as the integer types do (rule 2's last conversion, which named only
  those). So `0.5` is its witness too, whatever the session, and the remedy stays `"boolean"`.
- **A known server behaviour.** With both options off, a `WITH` column whose number overflows gives the value it last read in an
  earlier row of the same run (`[{"a":7},{"a":256},{"a":3}]` at `tinyint` gives 7, 7, 3). Where the run has read none, it gives
  NULL, or the value an earlier run of the statement last read, as a second call of a procedure may. That value goes with the
  statement's cached plan: a new plan, after a recompile, gives NULL, and one the server keeps may give either. `CAST` of
  `JSON_VALUE` gives NULL. Either is NULL or a value of the column's type, and every type haruspex gives such a column holds
  both: one that may overflow is nullable with the reason `arithmetic-overflow`, and a value set is kept only where every value
  fits (`Typer.ConversionNull`, `Typer.Converted`).
  Nothing claims the column is NULL there.

`CAST` and `CONVERT` of `JSON_VALUE` fail alike, but the tree records only `WITH` columns, so they stay silent, as before. The fixture
`tests/fixtures/scales` declares `ansiWarnings` on and holds each range warning and each case left silent;
`DeclaredRangeObservationTests` sends each value named under each session the declaration allows and holds that the call fails,
that it doesn't with both options off, and that the remedy in the SQL lets it through. In `waybills`, `ship.weigh` gains `1e-7`
at `decimal(9,3)`, and `ship.narrow_lines` declares `int`'s range, so that it stays a declaration narrower than the read.

**Amended** (6n-h, 10 Dec 2026). The schema is asked of `multipleOf` too, exactly, as draft 2020-12 defines it (the value divided
by the step an integer, on the values the texts write), where it answered can't say. So a declared step that allows a value a read
fails on is now warned of (256 at `tinyint` under `multipleOf: 2`), and one that refuses each value tried stays silent. A number a
read changes rather than fails on is HAR2108's
([decision 0192](0192-a-declared-number-a-read-changes-is-warned-of.md)).

**Amended** (27 Dec 2026). A column of `vector(n)` fails on every value but `null`, an array of n numbers and a string that holds one
([decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md), rule 13), so rule 2's list gains an array of any other length. The
arrays tried are `[]`, one of a single number (of two at `vector(1)`), and the smallest the declaration allows that isn't of n items: a declaration of exactly
3,072 numbers at `vector(1536)`, as after a change of embedding model, allows neither of the first two. Such a value is written whole, as rule 3 says, though it is long.
