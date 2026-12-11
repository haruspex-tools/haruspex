# A declared step is checked before it is sent

**Date:** 10 Dec 2026

**Amends** [decision 0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md), which left `multipleOf` to the
server, and rule 5 of [decision 0192](0192-a-declared-number-a-read-changes-is-warned-of.md), which said the generated function
doesn't check it.

**Decision.** In a parameter's declaration, `multipleOf` is a step, and the generated function refuses a number that isn't a
multiple of it before anything is sent, giving the declaration's own verdict on every number a caller passes. This holds for every
step written as a JSON number above 0, a power of ten or not, within a thousand places of 1.

- **The check** is a refine calling a helper the module defines once, `isMultipleOf`, after the number's bounds and its whole
  check: `.refine((value) => isMultipleOf(value, 1n, -2), { error: "Not a multiple of 0.01" })`. The helper reads the text
  `String(value)` writes as whole digits and a power of ten, scales it and the step to the lesser power, and asks whether one whole
  number divides the other, as a `bigint`. Zod's own `.multipleOf` is never used: version 4.6.7 tests the ratio of two doubles with
  a tolerance, so it takes 1.0500000000000003 and 0.07000000000000002 as multiples of 0.01, and 5e-324 as a multiple of 1, which the
  declaration refuses, and refuses the greatest double at a step of 0.5, which it allows. A check doesn't change `z.input` or
  `z.infer`.
- **The IR.** A new facet, `step` (`IrFacets.Step`, an `IrStep` with its value and source): every value is a multiple of the value,
  exact decimal text above 0. The config reader writes it, from `declared`, on a parameter's declared `number` or `integer`, with
  a format or without. A column's, a result's, a function's and a REST response's `multipleOf` are unchanged: HAR3151, not
  checked. The facet joins IR 0.49, which is still provisional, as `whole` did: a document that holds one is labelled 0.49, and
  one that holds none keeps its label. The reader and the IR's schema refuse it on any kind but `number`, at 0 or below, and in a
  document labelled before 0.49.
- **A step that isn't one.** `multipleOf` of 0, of a negative number or of anything but a number isn't a schema (draft 2020-12
  requires a number above 0), so in a parameter's declaration it is an error (HAR3005). A step whose exponent, its digits stripped
  of trailing zeros, is more than 1,000 from 0 is warned of (HAR3151) and not checked: no double's text comes near it, and the
  declaration's own check (`JsonNumber.IsMultipleOf`) answers only within 4,096 places.
- **A listed value.** Beside `enum` or `const`, anywhere, a listed number the step doesn't divide is left out of the value set, as
  the declaration's own check refuses it, and a list left with none allows nothing (HAR3105). `multipleOf` is then not warned of.
- **Where the Zod checks it.** Only in a parameter's declared content, where the number is a caller's double. Where a result shares
  the type, as when a body hands the parameter back, `JSON.parse` has rounded what the server wrote: the server's
  `9007199254740993`, a multiple of 3, parses to the double written `9007199254740992`, which isn't. There the step is a note, not a
  check, which is wider, never narrower. A whole step there leaves the whole check in place; in declared content a whole step
  checks wholeness itself, so the whole check is left out.
- **Elsewhere.** The JSON Schema emitter writes the step as a note, not `multipleOf`, for the reason a decimal's places are a note
  ([decision 0052](0052-a-decimal-s-places-are-a-note-not-multiple-of.md)): many validators divide doubles. Its facts name `step`.
  Under `check --baseline` (decision 0185), a candidate whose declaration adds a step, or changes it to one the baseline's numbers
  aren't all multiples of, is refused. Its witness is one the baseline's declaration allows and the candidate's refuses: where the
  baseline's numbers are multiples of a step of their own (its declared step, 1 for a whole number, a decimal's place), two such
  multiples next to each other inside its bounds, of which one isn't a multiple of the new step; where they may be any number, half
  the new step past the first multiple inside a bound. Where no such number is inside the bounds, the change isn't a break. One that
  drops the step, or takes a step dividing the baseline's, fits. Where a result shares the type, the application's schema takes any
  number, so a change of step there is no break either way. The comparison reports it (`changed from a multiple of 0.01 to a
  multiple of 0.05`). A combined document keeps, on a result, the greatest step both databases' steps are multiples of, and none
  where either has none; on a parameter, the least multiple of both, or the one there is.
- **HAR2108.** The `multipleOf` remedy no longer says the generated function doesn't check it: `Declaring "multipleOf": 0.01 also
  ends this warning, which the generated function checks.` It stays after the remedy of a scale that holds every number, which
  holds for every caller, not only those calling through the generated function.

**Why the check is exact.** A caller passes a double `v`, and the function sends `JSON.stringify` of the value holding it, which
writes a finite number as `ToString(v)` (ECMA-262, the algorithm that writes a property), the text `String(v)` returns; both write -0 as `0`.
The helper reads that text, `-?d+(.d+)?(e[+-]d+)?`, as the exact value n × 10^e, n whole and e the exponent less the digits after
the point. The step is d × 10^f, d whole. The value is a multiple of the step exactly when, at the lesser of e and f, the whole
number d × 10^(f − min) divides n × 10^(e − min), which is what the helper computes in `bigint` arithmetic, exactly, and what the
declaration's own check computes (`JsonNumber.IsMultipleOf`, which also strips trailing zeros, changing no value). That check says
can't say only past a gap of 4,096 places; a double's text has an exponent from about -340 to 308 and the reader keeps a step's within
1,000 of 0, so it always answers. NaN and ±Infinity are refused by `z.number()` first. So the verdicts are equal for every double.
Unlike 0189's bounds and 0190's whole check, no argument about the grid of doubles is needed: the helper reads the text sent.

**Observed** (Node 24, the pinned Zod 4.6.7, 10 Dec 2026). For steps 1, 100, 10^-1 to 10^-6, 10^-15, 10^-17, 0.5, 0.25, 3 and 0.3,
the double nearest each of nine multiples (1 to 1e300 times the step), its two neighbours on each side and its negative, and edge
values: 919 doubles. `JsonNumber.IsMultipleOf` judged the text each is sent as. Zod's `.multipleOf` took 22 to 40 numbers that are no
multiple at each step (`1.0500000000000003` at 0.01, `1e+21` and `9007199254740994` at 3), and at 0.5 and finer refused the greatest
double, whose text `1.7976931348623157e+308` is whole. The check here agreed on all 919.

**What the claim rests on.** `DeclaredStepAgreementTests` runs 24 declared steps (each step above alone, and 1e-300; written with an
exponent and with a trailing zero; on an `integer`, whole and not; nullable; with bounds; beside a list), as an object's key and
as an array's items, in Node against the pinned Zod. For each double, the parameters schema's verdict equals the declaration's
verdict on the text the function sends. The doubles are ±0, the least subnormal doubles, the greatest double, 2^53 and 1e21, each
multiple of each step by ten factors from 10^-300 to 10^300 (among them 7, 1005 and 2^53 + 1), each with three neighbours either
side and its negative, and 4,500 from a seed (`HARUSPEX_STEP_SEED`, 6194 when unset): random bits, short decimals of any size, and
random multiples. With the check dropped, 170,934 verdicts differ; with Zod's `.multipleOf` in its place, 92,274. End to end
(`MssqlFunctionTests.A_declared_step_lets_a_multiple_reach_the_server_unchanged_and_refuses_another_number_before_the_connection`),
1.07 reaches a `decimal(9,2)` column declared `multipleOf: 0.01` and is stored as 1.07; 1.005, which the column would round to
1.01 (`DeclaredRoundingObservationTests`), and 1.0500000000000003 are refused with no connection touched.

**What stays unchecked, and why.**

- A `multipleOf` outside a parameter's declaration, as bounds are (0189): a result's or a column's JSON is the server's or an
  application's, read through `JSON.parse`.
- A step a result shares, as above.
- A step more than a thousand places from 1, as above. 1e-1001 allows every double's text and 1e1001 only 0, so no caller is
  misled.
- In a JSON Schema document the step is a note.

**Context.** HAR2108 (0192) names `multipleOf` of a decimal column's step as a remedy that ends the warning, but the generated
function didn't check it, so a caller could still send 1.005 to a `decimal(9,2)` column declared `multipleOf: 0.01`, which rounds
it to 1.01. 0189 had left `multipleOf` unchecked because Zod's own check has a tolerance. The coordinator approved this design on 10
Dec 2026: the exact rule for every step, not powers of ten only; the facet `step` in 0.49; a note where a result shares the type;
a note in the JSON Schema; HAR2108's caveat dropped, its order kept.

**Alternatives.**
- *Zod's `.multipleOf`.* Its tolerance takes the double next to a multiple, which `JSON.stringify` writes with 16 or 17 digits
  that the declaration refuses, and a column then rounds.
- *Powers of ten only, by counting places.* Exact for 10^-k, but the same text and arithmetic cover every step, so one rule serves
  all.
- *The check where a result shares the type too.* `JSON.parse` rounds first, so it would refuse a multiple the server wrote.
- *`multipleOf` in the JSON Schema.* A validator that divides doubles finds 0.07 no multiple of 0.01, as for a decimal's places.
- *IR 0.50.* 0.49 is still provisional, so the facet joins it.

**Reason.** The generated function now refuses, before any connection, exactly the numbers the declaration's step refuses, so the
remedy HAR2108 names holds against callers of the generated function, and a number a column would round never reaches it from one.

**In the code:** `DeclaredSchema.StepOf`, `DeclaredSchema.Keywords` and `DeclaredSchema.Enum` in the config reader; `IrStep`,
`IrFacets.Step`, `IrNumbers.IsMultipleOf`, `IrJsonSchema.NoWholeOrStep`, `IrFit.StepOf` in the IR; `Facets.Stepped`,
`ZodExpression.MultipleOfStep` in the Zod emitter, and `TypeScriptHelpers.MultipleOfHelper`, which it shares; `Numbers.Of` in the JSON Schema emitter;
`Search.Changing` in the inference.
