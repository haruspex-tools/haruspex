# A `json` parameter's numbers are checked as the `json` type keeps them

**Date:** 10 Dec 2026

**Decision.** Where a parameter of SQL Server's `json` type holds JSON the generated function writes (declared, [decision
0143](0143-a-parameter-s-json-may-be-declared.md), or inferred, [decision 0181](0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)),
the function refuses the text it would send when the type would change or refuse a number in it, before anything is sent. Its
verdict was meant to be the server's on every double a caller passes. It wasn't on those whose text lies halfway between two doubles, such as `3.8e+22`:
[decision 0214](0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md)
amends this record, and replaces the rule below with one that compares what the type keeps.

- **The check** is a refine on the text, after `JSON.stringify`, calling a helper the module defines once, `jsonTypeChanges`:
  `.pipe(z.string().refine((text) => jsonTypeChanges(text) === undefined, { error: (issue) => jsonTypeChanges(String(issue.input)) }))`.
  The helper scans the text's tokens from the left, each string whole (so a number inside a string or a key, after an escaped
  quote or backslash or a `\u` escape, is never read as one), and lets a number through when it has no exponent, or when its
  exponent is negative and its digits after the point less the exponent are at most 10, or when its exponent is 0 or more and
  its double is at most the double 1e28 in size. Otherwise it names the first such number, and whether the type would round it
  to 10 places or refuse it (error 1007). The issue is the parameter's, not the nested key's: the check reads the text sent, so it
  sees every number in it, those under a part of the content typed `unknown` too. A check doesn't change `z.input` or `z.infer`.
- **Which parameters.** One whose IR type is `json-text` without content, as inference types the `json` type (a `vector(n)`'s
  type gives its array, [decision 0188](0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md), and keeps its own
  rule), or a scalar the document says is `json` (`IrParameter.IsJsonType`). An `nvarchar` or `varchar` parameter's JSON isn't
  checked: text keeps every number as written.
- **A `json` parameter without content**, whose text the caller writes, is sent as it is; its note says what the type does to
  a number (since decision 0203 the text is also checked for what the server was seen to refuse).
- **The JSON Schema emitter** can't say this with a keyword. A named type a `json` parameter's JSON reaches gets a note, "Sent as a
  json parameter's text, where a number below 1e-6 of more than 10 decimal places is rounded, and one past 1e28 refused; the
  generated Zod checks it.", resting on a new fact in the document's description (`JsonTypeNumbers`).
- **No IR change.** Whether a parameter is of the `json` type is derived from its type, as before.

**The rule observed.** On SQL Server 2025 RTM-CU10 (`JsonTypeNumberObservationTests`), a number in text converted to the `json`
type is kept as follows, alike at compatibility levels 160 and 170, nested in objects and arrays, whatever the session's
`ANSI_WARNINGS`, `ARITHABORT`, `NUMERIC_ROUNDABORT`, `ARITHIGNORE`, `ANSI_NULLS`, `QUOTED_IDENTIFIER`, `CONCAT_NULL_YIELDS_NULL`,
`XACT_ABORT` or language, through a parameter sent as `nvarchar(max)` as the generated function sends it, an `EXEC` with a literal,
a variable, `CAST`, and an insert into a `json` column, whose later reads see the same:

- A number written without an exponent, of at most 38 digits, is kept as written (`1.50`, `0.000001`, `999999999999999900000`;
  `-0` becomes `0`). One of more digits is rounded to 10 places or refused; `JSON.stringify` never writes one.
- A number written with an exponent is read as the nearest double, and that double's exact value is kept rounded half away from
  zero to 10 decimal places, as a `decimal(38,10)`: `1e-11` becomes `0.0000000000`, `1.5e-10` (a double a little below 1.5e-10)
  `0.0000000001`, `1.2345678901e-7` `0.0000001235`, `1e+23` `99999999999999991611392.0000000000`, and `1e+28`, whose double is
  9999999999999999583119736832, that. Where the rounded value is 10^28 or more in size the text is refused with error 1007:
  `1.0000000000000002e+28`, the next double, `1e+29`, `1.7976931348623157e+308`.
- `ISJSON` says 1 and `JSON_VALUE` gives the rewritten text; `OPENJSON … WITH (v float)` reads `1e-11` as 0. An `nvarchar(max)`
  parameter keeps every number as written.

The rule was compared with the server on 28,906 texts at level 170 and 28,900 at level 160 while this was designed (random bits,
small, large and plain numbers, the 40 doubles each side of each boundary, the ties at the tenth place), with no difference.

**Why the check's verdict is the server's**, but for the halfway doubles: the argument takes the server to read a text as JavaScript does,
which decision 0214 found false there. A caller passes a double `v`, and `JSON.stringify` writes each finite number as
`ToString(v)` (ECMA-262), the shortest text that reads back as `v`, with an exponent exactly when `v` isn't 0 and is below 1e-6 or
at least 1e21 in size. "Kept" means the server keeps a text that reads back as `v`.

- Without an exponent, the text has at most 21 digits before the point, or at most 17 significant digits after at most 6 zeros: at
  most 23 digits, so the type keeps it as written.
- With a negative exponent, `v` is below 1e-6 in size. If the text has at most 10 places, its decimal is on the grid of 10 places,
  and `v` is within half its last place's unit of that decimal, far below the 5 × 10^-11 to the grid's rounding boundaries, so the
  type keeps that decimal, which reads back as `v`. If the text has more than 10 places, so does every text that reads back as `v`,
  since the shortest one has the fewest places; the kept decimal has at most 10, so it reads back as another double, and the value
  is changed. (`9.999999999999997e-7` becomes `0.0000010000`, which reads back as 1e-6.)
- With a positive exponent, `v` is at least 1e21, so a whole number, and the type keeps its exact value, which reads back as `v`,
  unless that is 10^28 or more. The double written `1e+28` is below 10^28 and the next one above it, so the type refuses exactly the
  doubles above the double 1e28 in size, which is what the helper compares.

NaN and ±Infinity are refused by `z.number()` first. So for every double whose text isn't halfway between two, the helper lets through exactly what the type keeps.

**What the claim rests on.** `JsonTypeNumbersTests` runs a `json` parameter's declared number (alone, nullable, bounded) as an
object's key and as an array's items, and its inferred JSON, in Node against the pinned Zod 4.6.7: for each double, the parameters
schema's verdict equals the declaration's and the type's together on the text the function sends, by the observed rule
(`JsonTypeNumbers`, a test's model). The doubles are ±0, the subnormal and greatest doubles, the 40 doubles each side of `1e-6`,
`1e-10`, `1.5e-10`, `5e-11`, `1e21`, `1e23` and `1e28`, the ties at the tenth place below 1e-6 with their neighbours, multiples of
`1e-10`, and
10,000 from a seed (`HARUSPEX_JSON_NUMBER_SEED`, 6195 when unset). With the check dropped, 79,282 verdicts differ. The same class
runs the helper alone on texts it must read right: numbers in strings and keys, escaped quotes and backslashes, `\u` escapes, a
capital `E`, exponents with and without a sign, `-0`, nested arrays, and which number it names first.
`JsonTypeNumberObservationTests` holds each row of the rule above at both levels under each session, the model to each row, and the
model to the server on the doubles each side of each boundary and 1,200 more from the seed. End to end
(`MssqlFunctionTests.A_json_parameter_lets_a_number_the_type_keeps_reach_the_server_and_refuses_another_before_the_connection`), 0.1,
1.5e-7 and 1e23 reach the server and are kept as the same doubles; 1e-11 and 1e29 are refused with no connection touched.

**What stays unchecked, and why.**

- *The spelling.* The type keeps `1e-7` as `0.0000001000` and `1e+23` as `99999999999999991611392.0000000000`: the same double,
  not the same text. A procedure that reads a number as text (`JSON_VALUE` returns `nvarchar`) sees the type's spelling.
- *A `json` parameter without content, and a table type's `json` column*: the caller's own text, so a number the type rounds is said in
  its note and not refused. [Decision 0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md),
  which amends this record, refuses text the server was seen to refuse there.
- *What else the type refuses of JSON the function writes*, its nesting, its keys and a scalar at the top: [decision 0210](0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md) checks them
  where the content may pass a limit, and lists what still isn't checked.
- *A `vector(n)` parameter*, whose rule is decision 0188's.
- *Another client*: only the generated function checks.

**Context.** While decision 0192 was made, it was observed that a `json` parameter rewrites `1e-11` to 0 and refuses `1e37` with error 1007, so the generated
function took values the server changed or refused (recorded in [decision 0192](0192-a-declared-number-a-read-changes-is-warned-of.md),
"Found in passing"). The coordinator approved this design on 10 Dec 2026: the double's meaning for large numbers, not the text's
(a caller passes a double, and the type keeps that double's value, so refusing `1e+23` would refuse what the server keeps); a check
on the text, the issue at the parameter; the note on a `json` parameter without content; no IR change.

**Alternatives.**
- *The text's meaning for large numbers*, refusing `1e+23` because the type keeps 99999999999999991611392, not 10^23. The double
  the caller held is kept; the rounding from 10^23 happened in JavaScript, before the call. A refusal must never be wrong.
- *A check on each number in the value*, with its key's path in the issue. It would miss a number under a part of the content
  typed `unknown`, and a number a `toJSON` writes; the text is what is sent.
- *A warning at generate time*. The check closes the gap for callers of the generated function, so a warning would say nothing
  they can act on.
- *Refusing every number written with an exponent.* Simpler, but it refuses `1e-7` and `1e+21`, which the type keeps.

**Reason.** A caller of the generated function can no longer send, through a `json` parameter, a number the server would change
without a word or refuse with error 1007; every number it lets through is kept as the double the caller passed.

**In the code:** `IrParameter.IsJsonType` in the IR; `ParameterLowering.Sent`, `ZodExpression.JsonTypeKeeps`,
`ZodExpression.JsonTypeChange` in the Zod emitter, and `TypeScriptHelpers.JsonTypeHelper`, which it shares; `JsonSchemaPlan.JsonTypeContents` and the
caveat `JsonTypeNumbers` in the JSON Schema emitter.
