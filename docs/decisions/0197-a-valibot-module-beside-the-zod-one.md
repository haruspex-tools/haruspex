# A Valibot module beside the Zod one

**Date:** 11 Dec 2026

**Amended by** [decision 0215](0215-a-valibot-object-refuses-an-array.md): an object and a record refuse an array, which were two of the limits here.

**Decision.** When `"emit"` names `"valibot"`, haruspex writes a module of [Valibot](https://valibot.dev) schemas and types,
`haruspex.valibot.ts`. It checks what the Zod module checks, from the same IR, under the same names (a procedure's schema, its
parameters' and its output parameters', each with its type), so the generated functions take either: they check through Standard Schema's `validate`,
which both libraries implement. Where Valibot's own check of a thing decides otherwise than Zod's, the emitter writes a check that
decides as Zod's does. It needs Valibot 1.6.0 or a later 1.x, the release every observation below was made on
(`ValibotEmitter.LeastValibot`), and the npm package names it as an optional peer dependency beside zod. No IR change.

- **Shared with the Zod emitter**, in `Haruspex.Emit.TypeScript`: the planner and its refusals (HAR5001 to HAR5009, whose numbers
  stay), the names TypeScript reserves, and the helpers a module defines (`isMultipleOf`, `jsonTypeChanges`, `canonicalOf`, the
  escaped JSON a `varchar` parameter is sent as), which name no library. The planner also refuses a procedure or type named `v`,
  the name Valibot is imported under, whose exported type can't share a name with a namespace import (TS2395).
- **`"emit"`** may name `"valibot"` beside `"zod"`. `"mssql"` and `"mapping"` need one of the two; `"mssql"` with both is refused
  with HAR3005, naming both and saying to pick one, since the functions import one module under one specifier.

**Where Valibot's own check differs, and what is written instead.** Each row is observed in `ValibotObservationTests` on 1.6.0.

| Thing | Valibot's own | Written instead |
|---|---|---|
| A number | `v.number()` takes an infinity | `v.pipe(v.number(), v.finite())` |
| A decimal's step | `v.multipleOf(0.01)` refuses 0.29 and 1.1, by `%` | the shared exact helper, `v.check((value) => isMultipleOf(value, 1n, -2))` |
| An object, a record | `v.object` takes an array that has every key it requires, and `v.record` any object | `noArray` and `plainRecord`, which the module defines ([decision 0215](0215-a-valibot-object-refuses-an-array.md)) |
| A map, an open object | `v.record` and `v.looseObject` drop a value's `constructor` and `prototype` keys, unchecked | `plainRecord` and `openObject`, which list such a key in the schema for a value that has it |
| A tuple | `v.tuple` drops an item past its own | `v.strictTuple` |
| A GUID | `v.uuid()` refuses one that isn't an RFC 4122 UUID, which a `uniqueidentifier` may be | Zod 4.6.7's `z.guid()` pattern, as it is |
| A date, a time | `v.isoTime()` refuses seconds, `v.isoDateTime()` a date-time with them, and `v.isoDate()` takes 30 February | Zod 4.6.7's own date and time patterns, as they are, then the type's own form as before |
| Any JSON value | Valibot has none; `v.record` takes any object, a `Date` among them | a schema the module defines, `jsonValue`, of a plain object's record, an array, a finite number, a string, a boolean or null, under a name nothing else in the module takes |
| A recursive type | TypeScript can't infer a recursive schema's type (TS7022) | the non-recursive keys inferred from a `…Fields` object, the recursive ones written out, and the schema annotated with the whole |

A string's length is counted by `v.length` and `v.maxLength` in UTF-16 code units, and by `v.bytes` and `v.maxBytes` in bytes of
UTF-8, so a length in either, or in bytes of a single-byte collation, is checked as it is; a length in code points is a check of
its own, `[...value].length`. Each is the length the IR states. For a parameter that is Zod's verdict too, since the Zod module counts the type's own units there. For a result the
two count different units, since Zod counts code points ([decision 0095](0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md)).

**The parity held.** `ValibotParityTests` runs every GUID, date, time and date-time schema the Valibot module writes, of a result in
JSON and of a parameter's JSON sent, against Zod's of the same name, on over 100,000 strings: every version and variant nibble of a
GUID and the forms near one; dates across the leap-year rules and each month's edges; times and date-times with each field's edges,
fractions of each length and each kind of suffix. No verdict differs. With `v.uuid()` planted in place of the GUID pattern, 874
differ. `ValibotAcceptanceTests` runs every fixture's real output through the Valibot module, strip and strict, so no pattern
refuses a value the server returns. Two differences are accepted:

- *A result's length.* Zod counts code points. Valibot counts bytes for a UTF-8 `varchar(n)` or `char(n)`, and UTF-16 code units for SQL Server's other strings. So their verdicts differ on some strings,
  none of which the server returns. Valibot refuses these, and Zod takes them:
  - one of more than `n` code units in `n` code points or fewer, such as six emoji for a `varchar(8)` or an `nvarchar(8)`
  - one with fewer code units than the column can hold, though no fewer code points, such as four letters for an `nchar(8)`; a `char(n)` of an unknown collation and a `CHECK` on the least
    `LEN` have the same difference
  - one of more bytes than a UTF-8 `varchar(n)` holds, or of any other number than a UTF-8 `char(n)`'s.

  Valibot takes these, and Zod refuses them: one with as many code units as a `char(n)` of a declared collation other than a UTF-8 one can hold, but too few code points, such as two emoji for a
  `char(4)` under `Latin1_General_CI_AS`, or one emoji under `Japanese_CI_AS`. Neither code page holds an emoji.
- *A decimal's step.* Zod's `multipleOf` allows a tolerance, and the exact helper doesn't. In a result, the tolerance takes
  `0.1 + 0.2` (0.30000000000000004) as a multiple of 0.01, a double neither the driver nor `JSON.parse` gives for a
  `decimal(9, 2)`: each gives the double nearest the value, which `JSON.stringify` writes as `0.3`. In a parameter there is no
  difference: the caller makes the double, so both modules check its places with the exact helper, and refuse a value with places the
  server would round away ([decision 0202](0202-a-decimal-sent-is-held-to-its-places-exactly.md)), as both check a declared step
  ([decision 0194](0194-a-declared-step-is-checked-before-it-is-sent.md)).

The written-out part of a recursive type is the one thing tsc can't tie to its schema. The emit check compiles a parity file for
every fixture, in which each type the Valibot module exports and the Zod module's of the same name must accept each other's values,
so a written type wider than its schema fails there (`EmitCheckTests.A_recursive_type_written_wider_than_its_schema_fails_the_parity_check`).

**Stated limits.**

- *A rowset's decimal of scale 23 or more.* The driver divides the unscaled integer by 10^s in doubles, which seldom gives the
  double nearest the decimal, so the exact helper would refuse values the server returns. The step is a note there, not a check;
  `ValibotVerdictTests` shows a `decimal(38, 23)` value as the driver gives it accepted. Zod's tolerance takes these values, and
  its module checks the step.
- *A recursive type's keys back into its cycle come last* in the object, after the others, as the `…Fields` spread puts them.
- *A recursive type's input type is `unknown`*: its schema is annotated `v.GenericSchema<unknown, X>`, the type it parses to written
  out and the type it takes not, so a parameter's JSON of a recursive type is typed `unknown` before it is checked.

**Context.** Valibot is the other schema library many TypeScript projects choose, smaller in a bundle than Zod. The design was
tried against Valibot 1.6.0 and decided on 11 Dec 2026, with Valibot as the one new dependency, pinned exactly
in the emit check's package and declared as an optional peer in the npm package.

**Alternatives.**

- *Valibot's own GUID, date and time checks.* Each refuses values a server writes, which the soundness principle forbids.
- *`v.multipleOf` for a decimal's step.* It refuses true multiples, so it would refuse real rows.
- *A getter for a recursive key, as the Zod module writes one.* Valibot's inference fails on it (TS7022).
- *One emitter for both libraries, switching syntax.* The two libraries' differences are in what a check decides, not only in how
  it is spelt, so each emitter's lowering says its own; the plan and the helpers, which don't differ, are shared.
- *Allowing both modules beside the functions*, importing one. Which one would be a rule the reader has to know; refusing says it.

**Reason.** A project that uses Valibot gets the same checks the Zod module gives, held to the same claims and to Zod's verdicts on
every value a server returns, without adding Zod.

**In the code:** `Haruspex.Emit.Valibot` (`ValibotEmitter`, `Lowering/TypeLowering`, `Lowering/Facets`, `Lowering/DateTimes`,
`Printing/ValibotPrinter`); `TypeScriptPlanner` and `Printing/TypeScriptHelpers` in `Haruspex.Emit.TypeScript`; `Emitter.Valibot`
and the `"emit"` rules in `ConfigReader`.
