# A declared integer is checked whole before it is sent

**Date:** 9 Dec 2026

**Amends** [decision 0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md), which left whether an
`integer` is whole to the server.

**Decision.** In a parameter's declaration, `"type": "integer"` is a whole number of any size, and the generated function refuses
a fraction before anything is sent, giving the declaration's own verdict on every number a caller passes.

- **The check** is `.refine((value) => Number.isInteger(value), { error: "Not a whole number" })`, after the number's bounds. Not
  `.int()` or `z.int()`, which in Zod 4.6.7 take only safe integers and so refuse 2^53, 2^60 and 1e21, which the declaration
  allows. Not `.multipleOf(1)`, which takes 1.0000000000000002, 0.9999999999999999 and 5e-324 (its tolerance), which the
  declaration refuses. A check doesn't change `z.input` or `z.infer`: a whole number is still `number`.
- **The IR.** A new facet, `whole` (`IrFacets.Whole`, an `IrWhole` with its source): every value is a whole number, of any size; it
  states no range. The config reader writes it, from `declared`, on a parameter's declared `integer` of no format. `int32` and
  `int64` say the number is whole already, so they don't get it. A column's, a result's, a function's and a REST response's
  declared `integer` are unchanged: any number, as before. The facet joins IR 0.49, which no release has carried, as `callee`,
  `mayBeRequired` and `itemsMayBeNonNull` did: a document that holds one is labelled 0.49, and one that holds none keeps its label. The schema refuses it
  on any kind but `number`, and in a document labelled before 0.49 wherever it is.
- **A listed value.** An `integer`'s `enum` or `const` holds only the whole numbers it lists: where the types allow `integer` and
  not `number`, a listed fraction is a value the declaration's own check refuses by its type, so the reader leaves it out, as it
  leaves out a listed string, and a list of no whole number allows nothing (HAR3105). A value set states each value exactly, so
  it takes no `whole`. Beside `number`, a fraction stays.
- **Where the Zod checks it.** On a number the IR marks whole, wherever it is read, and on a `bigint` read from JSON, declared or
  not. A column's `bigint` is held to its type's range too; a declared `int64` has no range in the IR, and its own check ignores the
  format, so it gets none ([decision 0273](0273-a-generated-check-holds-every-fact-the-ir-has.md)). `z.int32()` checks it already, and
  gets nothing more.
- **Elsewhere.** The JSON Schema emitter writes a whole number as `"type": "integer"`, as the declaration did; 2020-12 counts `1.0`
  as an integer, as the declaration's own check does. Since every value is whole, an exclusive bound is written as the inclusive
  one a whole step inside (`exclusiveMaximum: 256` is `maximum: 255`), which is exact. Under `check --baseline` (decision 0185),
  a candidate whose declaration makes a number whole is refused, with a fraction inside the baseline's bounds as its witness
  (`IrFitTests.A_declaration_that_makes_a_number_whole_is_refused_with_a_fraction_inside_the_baseline_s_bounds_and_one_that_widens_it_fits`),
  and one that drops it fits. The comparison reports it (`changed from any number to a whole number`). A combined document keeps
  it on a result only where both databases' are whole, and on a parameter where either's is.

**Why the check is exact.** A caller passes a double `v`, and the function sends `JSON.stringify(v)`; the declaration judges that
text, and counts a number with a zero fractional part as an integer (draft 2020-12), whatever its size. So the check is exact if,
for every finite double, `Number.isInteger(v)` is true exactly when the text's value is whole.

- *A whole double is written as a whole number.* ECMA-262's Number::toString picks integers n, k and s, with s of k digits, such that
  s × 10^(n−k) is a decimal that reads back as `v`, and k as small as possible. Say `v` has m digits before the point. `v` itself is
  such a decimal, with k ≤ m, so the chosen k is at most m. The chosen decimal reads back as `v`, so its first digit stands where
  `v`'s does or one place higher, and n ≥ m. So n − k ≥ 0, and the text's value is whole, whether it is written plainly (below
  1e21) or with an exponent (`1e+21`, `1.5e+300`).
- *A fractional double is written as a fraction.* A double with a fractional part is less than 2^52 in size. If its text's value t
  were whole, t would be an integer less than 2^53, which a double holds exactly, so t would read back as itself, not `v`. But
  the text reads back as `v`.
- `-0` is written `0`, an integer, and `Number.isInteger(-0)` is true. NaN and ±Infinity are refused by `z.number()` first.

**Where a result shares the type**, as when a body hands the parameter back, `JSON.parse` reads the number from the server's text.
An integer's text reads as a whole double: exactly below 2^53, and every double from 2^53 up is whole. Too large a text reads as
Infinity, which `z.number()` already refuses. So the same check is sound there too, never refusing an integer's text, and wider only
for a fraction within rounding of a whole number. Unlike 0189's bounds, one rule serves both.

**What the claim rests on.** `DeclaredIntegerAgreementTests` runs eleven declared integers (alone; with bounds inclusive, exclusive,
fractional, past 2^53 and past 1e21; nullable; `int64` with and without a bound; an `enum` listing fractions, nullable or not, and
a `const`), as an object's key and as an array's items, in
Node against the pinned Zod. For each double, the parameters schema's verdict equals the declaration's verdict on the text the
function sends. The doubles are ±0, halves, the least subnormal doubles, whole numbers where the doubles' spacing changes (1, 2^52,
2^53, 2^60, the greatest double under 1e21, 1e21, 1e300, the greatest double), each with its three neighbours either side, and
6,000 from a seed (`HARUSPEX_INTEGER_SEED`, 6190 when unset): random bits, those rounded to whole numbers, and short decimals. With
`.int()` in place of the check, 22,534 verdicts differ; with the check dropped, 17,220; with a `number` declared whole, 164,152 of
`DeclaredBoundsAgreementTests`' differ. On the server (`DeclaredIntegerObservationTests`), a `decimal(38,0)` column read by
`OPENJSON … WITH` rounds `1.5` to 2 without an error, and a `tinyint` column refuses it. End to end
(`MssqlFunctionTests.A_declared_integer_lets_a_whole_number_past_2_53_reach_the_server_and_refuses_a_fraction_before_the_connection`),
2^60 reaches a `decimal(38,0)` column as `1152921504606847000`, and 1.5 is refused with no connection touched.

**What stays unchecked, and why.**

- NaN where the declaration allows null (`["integer", "null"]`). `JSON.stringify(NaN)` is `null`, which the declaration allows, but
  `z.number().nullable()` refuses NaN. That is narrower than the declaration, as it is for every number since 0189; a caller who
  passes NaN didn't mean null, so it is left.
- `int32` stays `z.int32()`, which refuses a whole number past int's range that the declaration's own check allows, since that
  check ignores `format` on a number (as 0189 kept it).
- Draft 4's narrower `integer`, a number written without a fraction or an exponent, under which `1.0` and `1e+21` aren't
  integers. The check takes both in a draft 4 schema too, which is wider ([decision 0289](0289-a-schema-is-read-by-the-draft-it-names.md)).
- A server column may still refuse a whole number the declaration allows: a `tinyint` refuses `1.0` and `1e+21` as it refuses 256
  (error 245). `JSON.stringify` never writes `1.0`; an exponent it writes from 1e21 up, which no integer column holds anyway.

**Context.** 0189 checked a declared number's bounds exactly, and left integer-ness to the server, since `z.int()` would refuse
an integer past 2^53. So a caller passing 1.5 for a declared `integer` got past the generated function, and a `decimal(p,0)`
column stored 2. This design was decided on 9 Dec 2026, choosing the facet `whole` (not a general `step`), in 0.49,
and `"type": "integer"` in the JSON Schema.

**Alternatives.**
- *`.int()`*, Zod's own check. It refuses every whole number from 2^53 up, which the declaration allows.
- *A general `step` facet* (`multipleOf: 1`), which `multipleOf` could use later. No other step is checked (0189), and `whole` says
  exactly what the declaration says.
- *`digits` with a scale of 0*, an existing facet. It needs a precision, which the declaration doesn't state.
- *The facet on `int32` and `int64` too.* The format says the number is whole already; the facet would move such a document's label
  to 0.49 and add nothing.
- *IR 0.50.* No release has carried 0.49, so the facet joins it rather than starting a version of its own.

**Reason.** The generated function now refuses, before any connection, exactly the fractions the declaration refuses, at any size,
so a value the declaration refuses can't reach a column that would round it.

**In the code:** `DeclaredSchema.Typed` and `DeclaredSchema.Enum` in the config reader; `IrWhole`, `IrFacets.Whole`, `IrDocument.FirstInferredContent`,
`IrJsonSchema.NoWholeOrStep` in the IR; `Facets.Whole` and `ZodExpression.WholeNumber` in the Zod emitter; `Numbers.Of` in the JSON Schema
emitter.
