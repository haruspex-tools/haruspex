# A declared parameter's bounds are checked before it is sent

**Date:** 9 Dec 2026

**Amends** [decision 0143](0143-a-parameter-s-json-may-be-declared.md), whose declaration left a number's bounds unchecked, and
[decision 0183](0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md), whose remedies ask for them.

**Decision.** In a parameter's declaration, a number's `minimum`, `maximum`, `exclusiveMinimum` and `exclusiveMaximum` are read
into the IR, and the generated function checks them before anything is sent, giving the declaration's own verdict on every
number a caller passes.

- **The IR.** A declared `number` or `integer` takes `min` and `max` facets, from `declared`, as exact decimal text: an exponent
  is written out (`1E+21` is `1000000000000000000000`), and nothing is rounded. Where both forms bound one side, the tighter is
  read, the exclusive one where they are equal. A bound that isn't a number (draft 4's boolean `exclusiveMinimum` among them), or
  that no double comes near (past the greatest double's text, 1.7976931348623157e308, on either side, or below 10^-400), is
  warned of (HAR3151) and not read, which leaves the check wider, never narrower. A bound never replaces the range of a format: `"format": "int32"` keeps `z.int32()`. The IR's
  version doesn't move: these are facets every reader already reads.
- **Only a parameter's.** A column's, a result's, a function's and a REST response's declarations still warn of the four
  keywords and don't read them.
- **The check is exact on the caller's double.** A caller passes a JavaScript number, a double `v`, and the function sends
  `JSON.stringify(v)`, the shortest digits that read back as `v`; the declaration judges that text. Those digits lie among the
  numbers that round to `v`, and those ranges are in the doubles' order, so the text grows with the double. So a bound `b` whose
  nearest double is written `b` (any decimal of up to 15 significant digits is) is checked as written: `.min(b)`, `.max(b)`,
  `.gt(b)`, `.lt(b)`. Any other bound is `.min` of the least double whose text the bound allows, or `.max` of the greatest, which
  is the nearest double to `b` or one of its two neighbours, found by comparing their texts with `b` exactly; the generated code
  says so in a comment.
- **The worked example**, 6n-e's remedy at 21 integer digits: `"maximum": 999999999999999868928`, the greatest double under
  1e21. That double is the number itself, but `JSON.stringify` writes it `999999999999999900000`, which the maximum refuses. So
  the check is `.max(999999999999999700000)`, the text of the double below it, which the maximum allows. A caller passing the
  bound's own double is refused before any connection, as the declaration refuses the text it would send
  (`MssqlFunctionTests.A_declared_bound_lets_a_value_inside_it_reach_the_server_and_refuses_one_past_it_before_the_connection`).
- **Where a result shares the type.** A named type a result reaches too, as when a body hands the parameter back, is read by
  `JSON.parse` there, which rounds what the server wrote. There a declared bound is checked as any bound read from JSON is: at
  its nearest double, inclusive, which is sound under that rounding and wider than exact for a caller.
- **What a caller's type says.** Nothing changes: a check doesn't change `z.input` or `z.infer`, so a bounded number is still
  `number`.
- **Exact numbers in the declaration's own check.** `DeclaredSchemaCheck`, which HAR2107 and the agreement test ask, compared
  numbers as `decimal`s, which round `1e-30` to 0 (so `maximum: 0` allowed it, a wrong yes) and can't hold `1e29`. It now
  compares the exact value a number's text writes, at any size, so it answers for every number.
- **Baselines.** A declared baseline's content now has bounds, so under `check --baseline` (decision 0185) a candidate whose
  declaration narrows one is refused, with a witness inside the baseline's bounds, and one that widens it fits
  (`IrFitTests.A_declaration_that_narrows_a_bound_is_refused_with_a_witness_inside_the_baseline_s_and_one_that_widens_it_fits`).

**What stays unchecked, and why.** The server still judges these:

- `multipleOf`. Zod 4.6.7 tests a step by the ratio of the value to the step with a tolerance of 4 ε, so it accepts
  5.000000000000001 as a multiple of 5, and anything past about 2^50 steps, where the declaration is exact. This is now checked
  exactly: [decision 0194](0194-a-declared-step-is-checked-before-it-is-sent.md).
- `pattern`. A pattern is an ECMA 262 regular expression, which the declaration's own check doesn't run, so there is no verdict to
  agree with.
- Whether an `integer` is whole. `z.int()` refuses an integer past 2^53, which the declaration allows (`JSON.stringify(2 ** 60)`
  is an integer's text), so it would refuse a value the declaration allows. This is now checked:
  [decision 0190](0190-a-declared-integer-is-checked-whole-before-it-is-sent.md).
- In a JSON Schema document, which states the declared bounds, an exclusive bound is still written inclusive, as the emitter writes
  every bound a validator reads as a double: wider, never narrower.

**What the claim rests on.** `DeclaredBoundsAgreementTests` runs each of 24 bounded numbers, as an object's key and as an array's
items, in Node against the pinned Zod: for each double, the parameters schema's verdict equals the declaration's verdict on the
text the function sends. The doubles, about 9,000, are each bound's nearest double and three either side, the edges of what a
double holds, integers about 2^53, and ones drawn from a seed (`HARUSPEX_BOUNDS_SEED`, 6189 when unset): 200 short decimals near
each bound, and 4,000 of random bits or short decimals of any size, about 470,000 verdicts in all. A second seed passes too.
Among the numbers are bounds on both sides, inclusive and exclusive, that no double's text equals. Each of an exclusive bound
checked as inclusive, a bound dropped, the nearest double used in place of the exact one, and an upper bound's double sought in
the lower's order or a lower's in the upper's, fails it.

**Context.** 0183's remedies, and 6n-e's, tell a user to declare `minimum` and `maximum` on a JSON parameter's numbers, and `check`
honours them. The generated function didn't, so a caller passing 300 for a declared `maximum` of 255 got past it, and the server
refused the call or, under options the project declares off, read another row's value (6n-e). The coordinator approved this design
on 9 Dec 2026, choosing parameters only.

**Alternatives.**
- *Every bound inclusive at its nearest double*, as for a value read from JSON. Wider than the declaration for a caller: it takes
  `0` for `exclusiveMinimum: 0`, and the bound's own double above, whose text the declaration refuses.
- *Every declaration, not only a parameter's.* A column's or a result's JSON is read, not sent, so only the inclusive check is sound
  there. It would change result types no one asked to change, and is left for a slice that wants it.
- *Read the bounds in the emitter from the schema.* The emitter sees only the IR, whose facets already carry bounds.

**Reason.** The generated function now refuses, before any connection, exactly the numbers the declaration refuses, so the remedy
`check` gives a user is one the generated code keeps.

**In the code:** `DeclaredSchema.Bound` in the config reader; `JsonNumber` and `DeclaredSchemaCheck.Number`; `Facets.Declared` and
`Facets.OnTheGrid`, `TypeLowering.Declaring` and `TypeScriptPlan.DeclaredOnlyTypes` in the Zod emitter.
