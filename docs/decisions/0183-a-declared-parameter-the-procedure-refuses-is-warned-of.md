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
   the integer type's `minimum` and `maximum` (`tinyint` refuses -1, 244; `int` 2147483648, 248), and `"number"` with a decimal's,
   money's, `real`'s (±3.4028235e38) or `float`'s (±1.7976931348623157e308) (`decimal(9,3)` refuses 1000000, `real` 1e39,
   8115). A date type's range is named in words, as JSON Schema can't state it on a
   string: from 0001-01-01 at `date`, `datetime2` and `datetimeoffset`, from 1753-01-01 at `datetime`, and from 1900-01-01 to
   2079-06-06 at `smalldatetime`; and `time`'s forms, as `"format": "time"` allows some the column refuses (241): an
   upper-case `Z`, an offset within ±14:00, no leap second, and at most nine fractional digits (each observed). `bit` takes `"boolean"` and `uniqueidentifier` `"uuid"`, whole.
7. **Whatever the session's options.** Each conversion counted fails the call under default options and again with
   `ANSI_WARNINGS` and `ARITHABORT` off (observed, `ParameterReadObservationTests`), so no warning rests on them.
8. **What is left silent.**
   - Where the schema can't say: a `pattern`, a `format` other than `date` or `uuid`, `patternProperties` or `propertyNames`
     over an object with keys, a `$ref` beside other keywords, a `$id` below the document's root, or a keyword it doesn't know.
   - A string the declaration lists (`enum` or `const`), at a column that converts some strings: which strings convert isn't
     modelled, so only `"x"` is tried, and a warning is given only where the schema allows that.
   - A string of format `date` at a date column, which converts.
   - Ranges: a number past an integer type's range, a string longer than a column's length, and a string past `JSON_VALUE`'s 4,000
     units. Each fails, or is lost, only for some values; a later row may add them.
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
