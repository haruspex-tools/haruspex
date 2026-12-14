# JSON a function writes is checked for the `json` type's limits

**Date:** 14 Dec 2026

**Amends** [decision 0195](0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md) and
[decision 0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md), under which JSON the generated
function writes for a `json` parameter was checked for its numbers alone.

**Decision.** Where a `json` parameter's content, declared or inferred, may give text past one of the type's limits, the schema
refuses that text before anything is sent: a scalar at the top (the server's error 13609), more than 128 levels of nesting (13645) and
a key of more than 7998 bytes of UTF-8 as written (13646).

**The check** is decision 0203's helper, `jsonTypeRefuses`, on the text `JSON.stringify` writes, in the check decision 0195 put there:
`jsonTypeChanges(text) ?? jsonTypeRefuses(text)`. It reads what is sent, so the levels round a value count, a `toJSON` counts as what it
gives, and a key `JSON.stringify` leaves out doesn't count. It is one check, not two, since both helpers refuse a number past 1e28, and the
numbers' helper speaks first, so its messages are as they were. No IR change.

**Where it is written** is one rule, `JsonTypeLimits.MayPass`, which the emitters share. It asks whether a value the content's schema
gives may pass a limit:

- a scalar may be at the top, or the declared nesting is past 128 levels;
- a key of an object or a map is the caller's own, as in an object the declaration doesn't close, whose schema keeps unlisted keys;
- a part is any JSON, not known, or of a schema the application wrote;
- a type reaches itself, or declares a key of more than 1333 UTF-16 units, which could take 7998 bytes if each were an escape.

Content that closes its every object, and holds only such objects, arrays and scalars below the top, can pass none: both libraries build each object and array
afresh from what is declared. Its output is as short as it was. The rule names the kinds of type that can't pass a limit, and any
other gets the check, since a type it wrongly passed over would go unchecked without a word. A test holds it to every kind the IR has.

**What was observed.** On SQL Server 2025 RTM-CU10, at compatibility levels 160 and 170, through the functions over the Zod and
the Valibot module alike (`MssqlFunctionTests`): the last value inside each limit is taken and the next refused, with any JSON, an open
object, a map, and a part of any JSON inside declared and inferred rows. The server's verdict is observed on the very text each
value was written as.

**The number check on a long string.** `jsonTypeChanges` read each string as one token of a regular expression with a repeated
group, and overflowed the JavaScript engine's stack on a string of some 10 million characters, which the server takes. It skips a string by its quotes
now, as `jsonTypeRefuses` does, and says the same of every JSON text (`JsonTypeNumbersTests`).

**What stays unchecked, and why.**

- *A number `JSON.rawJSON` writes.* A caller may pass one inside an open object, with digits no number of JavaScript's is written with. One of
  more than 128 characters is refused where the limits are checked (13648), and so is one past 1e28 in more than 38 digits (1007), but one rounded to 10 places is sent.
- *A refusal that is wrong.* `jsonTypeChanges` counts the decimal places as written, so it refuses `JSON.rawJSON('1.00000000000e-1')` as
  rounded, where the type keeps 0.1. `JSON.stringify` writes no number of its own with trailing zeros, so only `JSON.rawJSON` reaches it.
- *Nesting of thousands of levels.* The content's schema or `JSON.stringify` itself overflows the engine's stack before either
  helper runs. The function throws the engine's own error, not one that names the parameter, and nothing is sent.
- *The limits of text in an `nvarchar` or `varchar` parameter.* The server takes it as a string, whatever it holds.
- *A caller who doesn't use the schemas.* The plain types' note on such a parameter names the limits.

**Alternatives.**
- *The check on every `json` parameter's JSON.* Simpler, but it adds a helper of 50 lines and a second pass over the text where no value could
  fail it.
- *A check of the value before it is written*, with the path of the part in the issue. It would have to repeat what `JSON.stringify` does with
  a `toJSON`, a date or an undefined value, and any difference would be a wrong verdict.
- *A list of the kinds of type that need the check.* A kind left out of it would go unchecked.

**In the code:** `JsonTypeLimits` and `TypeScriptHelpers` in `Haruspex.Emit.TypeScript`; `ParameterLowering.Sent`, `JsonTypeKeeps` and
`JsonTypeChange` in the Zod and Valibot emitters; `ParameterLowering.Sent` in the plain types' emitter.
