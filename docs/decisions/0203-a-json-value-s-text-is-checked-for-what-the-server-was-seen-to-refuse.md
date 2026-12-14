# A `json` value's text is checked for what the server was seen to refuse

**Date:** 13 Dec 2026

**Amends** [decision 0195](0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md) and
[decision 0196](0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md), under which JSON text a caller
writes was sent unchecked.

**Decision.** Where a caller writes the text itself, for a `json` parameter without content or a table type's `json` column, the
schema refuses text SQL Server was observed to refuse, before anything is sent. It never refuses text the server takes, and it
doesn't claim the server takes the rest. It refuses:

- text that isn't JSON, or whose top is a scalar, `null` included (the server's error 13609);
- more than 128 levels of nesting (13645);
- a key of more than 7998 bytes of UTF-8, counted as written, so `\n` is two bytes and `\u0041` six (13646);
- a number of more than 128 characters, its sign, point and exponent included (13648);
- a number past 1e28, unless it is written without an exponent in 38 digits or fewer (1007).

**The check** is one helper the module defines once, `jsonTypeRefuses`, called by `.refine` in the Zod module and `v.check` in the
Valibot one, for the parameter and the column alike. It returns what would be refused, naming the limit and the error, or
`undefined`. `JSON.parse` decides the grammar; one pass over the text finds the rest. It never throws: where the engine itself fails on
the text, for its size or its depth, it returns `undefined`. No IR change.

**Why a column gains most.** A refused row of a table-valued parameter ends the caller's transaction (decision 0196). Refused by the
schema, it ends nothing.

**What was observed.** On SQL Server 2025 RTM-CU10 (`JsonTextObservationTests`), at compatibility levels 160 and 170 alike, for a
parameter and a column alike (a column adds 8061), sent as `nvarchar(max)`:

- *The grammar is `JSON.parse`'s* on every text tried: which characters are white space (a byte order mark, a no-break space and a
  form feed are not), control characters in strings, escapes, and the forms of a number. Lone surrogates are taken, raw or escaped.
- *The first of two keys written alike is kept*, and of the other's value little more than the grammar is checked: `{"a":1,"a":1e30}`
  is taken. Keys are compared as written: `\u0061` and `a` are two keys. A raw lone surrogate is stored as U+FFFD, so two different
  ones are one key. That discarded value has a nesting limit of its own (13606).
- *A number in 38 digits or fewer without an exponent* is taken whatever its size. Any other is read as a double, and refused past the
  double 1e28. [Decision 0214](0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md) corrects this: one without an exponent is first rounded as
  it is written, and read as a double only where that is 10^28 or more. Which texts are refused is the same.
- *The server reads text as a double differently from JavaScript near 1e28.* The value halfway between the double 1e28 and the
  next is 10000000000000000682631364608. The server takes 10000000000000000683212699999 written with an exponent, and refuses the next
  integer; JavaScript reads both as the next double.
- A string of 20 million characters is taken.

**What reaches the server though it refuses it.** Three kinds of text, each let through on purpose:

- *A number that JavaScript reads as the double after 1e28*, such as `1.0000000000000002e28` (1007). Refusing that double would refuse
  numbers the server takes, so the check starts at the one after it, 1.0000000000000004e28.
- *Nesting too deep inside a repeated key's value* (13606).
- *Text the JavaScript engine can't read or keep the keys of*, for its size or depth. That is the engine's limit, not one the server was
  seen to have, so the server decides. No text tried in Node reached this.

**What is changed without an error** is said in the note, not refused, since the server takes it: a number written with an exponent, or
in more than 38 digits, is rounded to 10 decimal places, and the second of two keys written alike is dropped.

**What the claim rests on.** `JsonTexts.Edges` lists each limit and its nearest neighbours. The server's verdict on each is observed for
the parameter and the column, and the schemas' is held to it in Node, for both modules (`JsonTextTests`). Through the generated
function, each refusal comes before any connection and each accepted neighbour reaches the server (`MssqlFunctionTests`). On 20,000
texts from a seed (`HARUSPEX_JSON_TEXT_SEED`, 203 when unset), weighted to these edges, the check refuses none the server takes, and
lets through only the first two kinds above.

**What stays unchecked, and why.**

- *JSON the function writes*, for a parameter with declared or inferred content: decision 0195's check of its numbers was unchanged here.
  [Decision 0210](0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md), which amends this record, checks such JSON for these limits too, where its type may pass one.
- *Another client*: only the generated schema checks.

**Alternatives.**
- *`jsonTypeChanges`, decision 0195's helper, for this text too.* It refuses a number the type rounds, which the server takes, and it
  passes numbers without an exponent, some of which the server refuses.
- *A parser of haruspex's own.* `JSON.parse` agreed with the server on every text tried, so a second grammar would be more to trust for
  nothing gained.
- *A regular expression over the text's tokens*, as `jsonTypeChanges` had when this was decided. A repeated group over a string of 10 million characters
  overflows the JavaScript engine's stack and throws, where the server takes the text.
- *No margin above 1e28.* It would refuse text the server takes.
- *The check in the generated function.* The schema is where every other value a caller sends is checked, and a caller who checks rows
  with the schema alone gets it too.

**In the code:** `TypeScriptHelpers.JsonTypeRefusalHelper`, which both emitters print; `ParameterLowering.Value`, and
`JsonTypeRefusesNothing` and `JsonTypeRefusal` in each emitter's expressions.
