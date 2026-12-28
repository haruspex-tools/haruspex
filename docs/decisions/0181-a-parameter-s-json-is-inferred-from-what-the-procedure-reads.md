# A parameter's JSON is inferred from what the procedure reads

**Date:** 7 Dec 2026

**Extends** [decision 0143](0143-a-parameter-s-json-may-be-declared.md), under which a parameter's JSON was typed only by a
declaration.

**Decision.** A procedure's input parameter of a string type (`char`, `varchar`, `nchar`, `nvarchar`, or an alias of one) or of
`json`, not declared and not table-valued, whose every use in the body is a JSON read haruspex understands, takes the JSON
those reads accept. Its schema is a claim about the procedure: **a value it refuses is one a read certain to run fails on, or
one no read keeps.** It never refuses a value the procedure handles without an error; it may accept one the server then
refuses, which only moves the failure to the server.

1. **The reads understood.** `OPENJSON(@p)` and `OPENJSON(@p, '<path>')`, with or without `WITH`, as a source; `JSON_VALUE(@p,
   '<path>')`; `JSON_QUERY(@p)` and `JSON_QUERY(@p, '<path>')`; and `@p IS NULL` or `IS NOT NULL`, which keep and lose nothing.
   Each path is a literal of keys only (`$`, `$.a.b`, `$."order id"`), lax or strict. Any other use, a path that is not a
   literal or has an index or a wildcard, leaves the parameter a string, with a note (`contentNotInferred`) that names the
   first such use and where it is. `ISJSON(@p)` stops it too, with a note of its own (`isjson-test`): a procedure that tests for it may handle text that isn't JSON,
   which a function taking a JSON value can't send.
2. **What a read keeps.** `JSON_VALUE` keeps a string of at most 4,000 UTF-16 units, a number, a boolean and `null`.
   `JSON_QUERY`, `OPENJSON` without `WITH` and a `WITH` column `AS JSON` keep an object or an array whole, where the statement
   may read what they return (rule 12). A `WITH` column keeps
   what converts from its JSON text without loss, by its type: an integer type keeps an integer in its range and any string;
   `decimal` and `money` a number in range at their scale, and any string; `float` and `real` any number or string; `bit`
   any scalar; date and time types any string, and a number (`20240131` converts); `uniqueidentifier` any string; a string
   type of n a string of at most n, any number and a boolean. A string where only some strings convert is kept with no pattern
   for which: a pattern would have to match SQL Server's conversion exactly. `null` is kept wherever a value is read,
   but a strict `WITH` column of a key fails on it where the parameter is of type `json`, whatever the column's type (observed: 13608). From a string that
   column gives NULL, as `'strict $.n'` in `JSON_VALUE` and `JSON_QUERY` does from both. A key no read names is lost, so an object is closed.
3. **Certain to run** is exactly this, and nothing is added to it by inference: a statement in the body's own list (`BEGIN …
   END` opened), not inside `IF`, `WHILE`, `TRY` or `CATCH`, with no `RETURN`, `GOTO`, `BREAK`, `CONTINUE`, `WAITFOR`,
   `SET ROWCOUNT`, or `SET NOEXEC` or `FMTONLY` on, before it; and in it, either `OPENJSON` as the only source of the statement's own query
   (`SELECT` or `INSERT … SELECT`) with no CTE, `WHERE`, `HAVING`, `TOP` or `OFFSET` (`HAVING` added 8 Dec 2026: one that keeps no group
   stops the read, observed), or `JSON_VALUE` or `JSON_QUERY` as the whole value
   of a `SET`, a `DECLARE`'s initial value or a select list with no `FROM`. A strict read certain to run makes its key
   required and refuses what it fails on; any other read only keeps. The caller's session is taken to run with `ROWCOUNT` 0,
   as the generated function's does: a caller that sets it may stop a strict read before the item it fails on.
4. **Merging reads.** At each path, the values allowed are those some read keeps, less those a read certain to run fails on.
   Facets of one kind join to the wider. A root read by `OPENJSON … WITH` is the union of an object and an array of that same
   object, and `[]` and `{}` are both accepted where no strict read certain to run fails on them. `OPENJSON … WITH` reads no
   row from `{}`, at the root or at a lax row path, so a key its rows require is never read there: `{}` is accepted unless a
   read of the object's own key fails on it, while `[{}]` and an object with some other key are refused.
5. **A declaration wins.** A declared parameter (0143) is never inferred.

**Amended** (8 Dec 2026). A parameter passed whole to a procedure or function of the project takes what that callee
reads of it, and a function's parameter is inferred, for its callers' sake:

6. **Passed on whole.** `EXEC dbo.callee @p` (or `@target = @p`), `INSERT … EXEC`, a table-valued function as a source and
   a scalar function's call are a use of `@p` like a read: the callee's own tree for its parameter joins the caller's at the root.
   What it keeps is always kept. What it fails on, and so a key it requires, is taken only where the call is certain to run,
   by rule 3; so a key is required only by a certain call to a strict read certain within the callee, at every depth. Observed
   link by link (`CalleeReadObservationTests`): a call in an `IF`, in `TRY`, or after `SET ROWCOUNT`, and a callee whose strict read
   is in an `IF`, each keeps the key optional.
7. **Functions.** A multi-statement table-valued function's body follows a procedure's rules. A scalar function's `RETURN`
   value is certain only where that `RETURN` is the body's last statement, with no `IF`, `WHILE`, `TRY` or earlier `RETURN`
   before it. An inline function's select list is never certain: the server may skip a column the caller doesn't read
   (observed). On the caller's side a function in `FROM` is certain only as the only source with no `WHERE`, `HAVING`, `TOP`, `OFFSET`,
   join or CTE, as `OPENJSON` is, though one build was seen to run a multi-statement body under `WHERE 1=0`: one plan is no
   claim. A function isn't an IR object, so its parameters' schemas are written nowhere; only its callers use them.
8. **Conversions.** The callee's tree is taken where the argument converts to the target's type without changing its JSON:
   the same family, `varchar` to `nvarchar`, a string to `json`, and a target shorter than the argument. A cut value is valid
   JSON only where the cut takes trailing blanks away, so no key changes; and a cut value that is no longer JSON fails as a
   read does, which only moves a refusal to the server. A string to `json` fails the call on a scalar or text that isn't JSON,
   which the schema refuses already; a duplicate key, where the server keeps the first, is accepted (observed). Two stay
   strings: `json` to a string type fails every call (257), and `nvarchar` or `nchar` to `varchar` or `char` replaces
   characters outside the code page, in keys too.
9. **What stays a string, with the reason `callee`.** A callee haruspex can't read (a system procedure, one outside the
   project, a CLR or encrypted body, a name defined twice, an unknown name); an `OUTPUT` target; a target whose JSON is
   declared, since the declaration is the user's claim about the callee, not the caller (the note says to declare the
   caller's parameter); a target the callee doesn't infer, repeating its reason; and a cycle. A call to the same routine with
   the same parameter in the same position adds nothing; every other cycle stops, rather than solving the cycle's union.
   `explain` names the callee, and suggests declaring the caller's parameter, never the callee's where it isn't the project's.

The IR value `callee` of `IrNotInferredBecause` joins 0.49, which no release has carried.

**Amended** (25 Dec 2026):

10. **A column at `'$'`** (`WITH (tag varchar(20) '$')`) reads an array's elements themselves, `"a"` and `"b"` of `["a","b"]`, and no key of
    them. Where nothing reads a key there, the place is any JSON object or array, as for `OPENJSON` without `WITH`, whether that is the
    parameter itself or a key such as `$.tags`, whose siblings keep their types. A scalar there gives no row and no error (observed), so no
    read keeps it (`A_column_at_the_element_itself_reads_an_array_s_plain_values`).

    Beside a column that names a key (`WITH (id int '$', n varchar(3) '$.n')`), an item is one of what the columns keep: a plain value of a
    kind the column at `'$'` keeps, or the object the keys describe, closed as it is without that column. So `[1,{"n":"abc"}]` is accepted, and
    `[{"n":"abcdef"}]` is refused. A kind that a strict column certain to run fails on is left out: an object under `'strict $'`, and a
    plain value or null under `'strict $.n'`. An array inside the array is refused: under lax it is a row of NULLs, so all it held is lost, and
    under strict it fails (observed, `An_element_read_itself_and_by_a_key_is_a_plain_value_or_the_object`).

    `AS JSON` returns more. An item that is an object or an array comes back whole from either type of parameter, so an item is any object
    or array, and a plain value only where another column at `'$'` keeps it, since `AS JSON` gives NULL for one, or fails under strict. What a
    strict column certain to run fails on is left out there too: every object and array under `'strict $'`, and an array, or an object without
    `n`, under `'strict $.n'` (observed, `A_strict_column_beside_as_json_fails_on_items_as_json_returns`). An
    object in the array's place comes back whole only from a `json` parameter, and is open only there; any other column at `'$'` gives NULL for
    it, or fails (a binary column, from a `json` parameter), so a key no column names is lost (observed, `A_column_at_an_object_itself_returns_it_only_as_json_of_a_json_parameter`).

    A `null` element under `'strict $'` fails only where a `json` parameter is read by a column `AS JSON` or of type `json`, and is a row of
    NULL otherwise (observed), so HAR2107 says it of a declared parameter only there. An element the column can't convert, such as `"x"` at
    `int '$'`, is warned of as a key's value is, and so is a number the column changes, such as `1.005` at `decimal(5,2) '$'` (HAR2108). From a `json` parameter a few aren't failures: `int`, `smallint` and `tinyint` give NULL for a
    boolean or a fraction, and `bit` for a fraction, so HAR2107 says nothing of them. A binary column gives bytes there for any element, so an
    item is any JSON (observed, `A_column_at_the_element_itself_of_a_json_parameter_loses_what_one_at_a_key_fails_on`).
11. **A key of an object kept whole** is kept with it, whatever it holds and at every depth, though the key's own read cuts it or gives NULL
    for it: `JSON_QUERY(@p)` returns `{"code":"abcdef"}` where `varchar(3)` reads `abc` of `$.code` (observed,
    `A_key_of_an_object_kept_whole_keeps_any_value`). So the key takes any JSON, less what a read certain to run fails on: a boolean beside a
    certain `int '$.code'`, and an object without `n` beside a certain `'strict $.code.n'`. An
    element that `AS JSON` returns (rule 10) is such an object too. `JSON_QUERY` of the key itself keeps no more than an object or an array. The warnings on a declared parameter don't change, since they rest on what the reads fail on.
12. **A read that returns nothing keeps nothing whole.** `OPENJSON` without `WITH` returns an element only in its column `value`, so
    `IF NOT EXISTS (SELECT NULL FROM OPENJSON(@p)) RETURN` and `SELECT COUNT(*)` keep none of it, and each key stays as its own reads have it
    (observed, `An_openjson_whose_value_is_never_read_returns_nothing_of_a_key`). The column is read where the query names `value`, where a `*` or an
    `alias.*` takes it in, and wherever that isn't sure, as under a `PIVOT`. What `EXISTS` itself lists isn't read, and `value IS NULL` and
    `ISJSON(value)` return nothing of it. The same goes for a column `AS JSON` that the statement never names, and for
    `JSON_QUERY` tested for NULL alone. Where no other read describes the place, it is any object or array.

    `type` says only the kind of each value, so it keeps nothing. `key` returns the names of an object's keys: the object may then hold
    others, whose values are lost, and the keys that are read keep their own types.

    A `value` used only in another predicate or by another read (`JSON_VALUE(value, '$.id')`, `CROSS APPLY OPENJSON(value) WITH (…)`) is still
    taken to be returned whole, so a value those reads cut is accepted.

13. **A column of `vector(n)`** takes a JSON array without `AS JSON`, as no other type does. Of a string parameter it keeps an array of exactly n numbers
    in `real`'s range, a string, of which only one that holds such an array converts, and `null`. It fails on every other value, whatever the session's options
    (observed at levels 130 to 170, `A_vector_column_takes_an_array_of_its_dimensions_or_a_string_that_holds_one`). So one certain to run
    refuses an array of any other length, whatever another read keeps, and two of different lengths, which take no value in common, refuse neither's
    array. At `'$'` it fails on an object in the array and gives NULL for one in the array's place (observed). The object's type is the
    same in both places, so neither is refused.

    Of a `json` parameter it keeps any value. SQL Server 2025 RTM-CU10 fails there on the very array the column should take (13612, observed,
    `A_vector_column_of_a_json_parameter_fails_on_the_array_it_should_take`). For another value, such as `{}`, it may give an empty array, or one of
    another length, or fail. That isn't a rule to rest a refusal on. Only a strict path's failure on a missing key or `null` is claimed, as for
    any column. `vector(n, float16)`, which needs the preview features and isn't modelled, keeps any value too.

**The IR, 0.49.** `IrParameter.InferredContent` (`inferredContent`) holds the content, with its object types in
`types`; `IrParameter.ContentNotInferred` (`contentNotInferred`) says why a parameter the body reads as JSON stays a string.
Neither is ever beside `content` or the other. A document that holds either is labelled 0.49, every other as before, so only
the snapshots of parameters that gain one change. No release has carried 0.49, so it may still change
([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)).

**Emitters.** As for 0143's declared content: the Zod parameter takes the value, checks it, sends `JSON.stringify`'s text and
checks that against the parameter's type. An inferred object is `z.strictObject`, and in JSON Schema
`additionalProperties: false`, whatever the `objects` setting, since a key it would strip is a key the procedure loses. Where the content is
any JSON, the generated comment says that the reads don't say what it holds, and that declaring the parameter's JSON gives it a type. The
IR doesn't record which read left it so, so the comment names none.

**Context.** Every read was observed on SQL Server 2025 RTM-CU10 at levels 160 and 170, with the same outcomes
(`ParameterReadObservationTests`): what each read keeps, converts and fails on at the root and below it, that keys are
case-sensitive, and which forms of a strict read run and which don't (`TOP (1)` with a later row lacking the key, a
`WHERE`, a branch not taken, a `SET ROWCOUNT` before it, and `{}` read by `OPENJSON … WITH`). An order's lines read by `insert … select … from openjson(@lines) with (…)`, is certain to run, so
`{"orderID": 3}` against a read of `$.orderId` is refused: no read keeps `orderID`.

**A number or a boolean read as text is held to the text's length.** `OPENJSON … WITH (zone varchar(5))` takes `1234567` and
keeps `12345`, and `varchar(3)` keeps `tru` of `true`, with no error (observed). A column written with no length,
`varchar`, keeps one character (observed). So where a place is read as text of at most n characters, that read keeps a number whose text is at most n characters, `true` only
where n is at least 4, and `false` only where n is at least 5. A JavaScript number is never more than 25 characters, so from there nothing is checked.
Another read of the place keeps what its own type does, whether or not it is certain to run: an integer or a `decimal` the numbers of its range and digits, and no
boolean; a `bit` both booleans; a `uniqueidentifier` neither. A `bit`, a `float`, a `real`, a date or time, bytes and a type haruspex can't resolve are taken to keep any
number. The generated schemas refuse a number or a boolean that none of the reads keeps, which `IrTextLimit` works out from the key's list of reads
([decision 0253](0253-each-key-of-a-parameter-s-json-lists-its-reads.md)). For `varchar(3)` and, in one branch, `int`, that takes `1234567`, which the
`int` keeps, and refuses `true` and `1.005`, which the server cuts without an error where that branch doesn't run
(`A_key_read_as_text_and_perhaps_as_another_type_is_cut_without_an_error`). Where the list isn't given, the limit is that of the string beside the number. JSON Schema has no keyword for the
length of a number's text, and a bound on its value would refuse `1e3`, which `varchar(3)` keeps, so there it is a note.

The check isn't complete. Some consequences of the rule accept rather than refuse:

- **A string at a place read both as short text and as another type**, `varchar(3)` in one read and `int` in another, may be of any
  length, since the `int` keeps `"000012"`. So `"abcdef"`, which neither keeps, is accepted.
- **A value one read keeps and another cuts** is accepted, as `1234567` is there: refusing it would refuse a value the procedure handles.
- **An array's plain value**, read by a column at `'$'`, is no key and has no list of reads. Read as short text and as another type, it is held to no length.
- **A `json` parameter's number written with an exponent** (from 1e21, or nearer to zero than 1e-6) fails at a short text column that
  would hold it as `JSON.stringify` writes it, `1e+21` at `varchar(10)` (8115, or NULL with `ANSI_WARNINGS` and `ARITHABORT` off). There
  an integer too long is `*` rather than cut, and any other number fails the same way, so the limit holds for `json` too (observed).
- **`varchar(n)` and `char(n)` count bytes**, and under a UTF-8 collation a character may take up to four. The Zod and
  Valibot modules hold it to n UTF-16 units, and the JSON Schema to n code points, so each accepts some strings the column
  cuts. It never refuses a string the column keeps: a string of at most n bytes has at most n characters
  (`A_utf8_varchar_column_s_strings_it_keeps_are_never_refused`).
- **A `bigint` past 2^53** is no JavaScript number: the generated function would send the value `JSON.stringify` gives, which
  is another number. The schema takes only a safe integer as a number, and the digits as a string, which the column converts
  exactly (`A_bigint_past_two_to_the_53_is_refused_as_a_number_and_taken_as_its_digits`).

**Combining with a baseline.** The combined parameter keeps the inferred content only where baseline and candidate infer the
same content, with every type it reaches equal but for the place and the words of its null reasons and for how a key is read
([decision 0253](0253-each-key-of-a-parameter-s-json-lists-its-reads.md)); otherwise it has none, and the parameter is a string, which accepts both.
`contentNotInferred` is kept only where neither side infers content. `check` reports a change to inferred content at the
parameter's JSON, as for a field: a key that becomes required is a change of its presence (`IrComparison`). `IrFit`, which judges whether an application built against a baseline still
fits, judges a change to the content under `check --baseline` by a value the baseline admits and the database refuses
([decision 0185](0185-a-baseline-s-json-content-is-judged-by-a-witness.md)); `generate --baseline` compares a parameter's SQL
type only.

**Alternatives.**
- *Leave a parameter with another use an open schema of what can't fail.* No constraint can refuse what a callee or dynamic
  SQL keeps, so the open schema would accept everything, and say nothing a string doesn't.
- *Make a key required by any strict read.* A strict read under `TOP`, a `WHERE` or a branch not taken doesn't run for every
  value; requiring the key would refuse a call the procedure handles (observed).
- *Count a cut string as kept.* Then `maxLength` would never be given, and the caller would learn of the loss only from the
  data. Decision 0054 treats a parameter's own length the same way.
- *`content` with a flag saying it was inferred.* An old reader could take inferred content as declared, and the
  combination's and the declarations' rules differ for the two.

**Consequences.** WideWorldImporters' 36 procedures that insert or update rows from JSON take typed JSON; one, whose
`ISJSON` guard lets other text through, stays a string. An
`OUTPUT` parameter stays a string. A parameter passed on to a callee of the project takes the callee's schema. Where a
declaration allows a value a read certain to run fails on, HAR2107 says so
([decision 0183](0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md)).
