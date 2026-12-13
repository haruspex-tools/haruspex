# A decimal sent is held to its places exactly

**Date:** 12 Dec 2026

**Amends** [decision 0054](0054-a-parameter-is-checked-against-its-declared-type.md), whose check of a decimal's places the Zod
module made with a tolerance, and [decision 0197](0197-a-valibot-module-beside-the-zod-one.md), which accepted the difference
between the two libraries there.

**Amended** by [decision 0204](0204-a-number-sent-to-a-decimal-is-its-shortest-text.md): a decimal of more than 15 digits is sent as text, so the
limit below, the driver's own rounding, is gone from the generated functions.

**Decision.** Where the Zod module checks a `decimal`, `money` or `smallmoney` value a caller sends, it checks the type's places
exactly, with the helper a declared step uses and the Valibot module uses already:
`.refine((value) => isMultipleOf(value, 1n, -2), { error: "Not a multiple of 0.01" })` for two places. That is a parameter, an
`OUTPUT` one's input included, a table-valued parameter's column, and a number in JSON inferred from what the procedure reads. A
whole decimal of 15 digits or fewer stays `z.int()`, which is exact. What is read, from a row or a result's JSON, keeps
`.multipleOf`. No IR change.

**Context.** Zod 4.6.7's `.multipleOf` divides the two doubles and allows the ratio a relative tolerance of 4 ε, so it takes a value
with a place too many where that place is small beside the value. The server rounds such a value without an error, which is what
decision 0054 has the client refuse. Observed on 12 Dec 2026 with mssql 12.7.14 (tedious 20.3.9) on SQL Server 2025 RTM-CU10, each
taken by `.multipleOf`:

| Sent | To | Arrives |
|---|---|---|
| `1e-46` | `decimal(5,2)` | `0.00` |
| `1.0500000000000003` | `decimal(5,2)`, `smallmoney` | `1.05`, `1.0500` |
| `2390270291.3619576` | `decimal(18,6)` | `2390270291.361958` |
| `18327737855.72499` | `money` | `18327737855.7250` |
| `{"v":1.0500000000000003}` | `OPENJSON … WITH (v decimal(5,2))` | `1.05` |

The exact check refuses each, and takes the values on the step beside it (`ParameterAcceptanceTests`,
`MssqlFunctionTests.A_decimal_the_server_would_round_is_refused_before_anything_is_sent_and_its_neighbours_arrive`).
`SentDecimalAgreementTests` holds both modules to the server, and to each other, on seeded values.

**Why a result keeps the tolerance.** There it costs nothing: a result's value is already the server's, so the check can only be
weaker than it might be, never wrong. And in a row of scale 23 or more the exact check would be wrong. The driver divides by 10^s,
which no double holds past 10^22, so its quotient may be written with more places than the scale, and the check would refuse a value
the server returned (`ZodVerdictTests.A_row_s_decimal_of_a_scale_past_22_is_taken_as_the_driver_divides_it`).

**What a caller may notice.**

- A value read from a row at a scale of 23 or more may be refused when it is sent back: the double the driver gave has more places
  than the column, and the server would round it. The Valibot module refuses it too.
- `z.toJSONSchema` of a parameters' schema has no `multipleOf` for a decimal, as it has none for a declared step.

**A limit: the driver's own rounding.** The check says the value has no more places than the type. It doesn't say the value arrives
unchanged. The driver writes a decimal as `Math.round(value * 10 ** scale)`, in doubles, and from about 2^51 units of the last place
the digits it sends may differ from the value's. Observed, each value on the step and taken by both modules: `0.1` sent to
`decimal(38,30)` arrives as `0.100000000000000009025336901632`, and `7827744917143.57` sent to `money` as `7827744917143.5696`.
Below 2^51 units none was seen to change, in 20,000,000 simulated values and in the agreement test, which takes that as its bound for
what the driver sends. A check of places can't see this, and refusing such values would refuse `0.1`, so it is left to how the value
is sent. JSON is sent as text, and the same two values read from it arrive as they are. What the driver does is held by
`MssqlDriverObservationTests.A_decimal_the_driver_writes_may_arrive_as_another_number_and_its_text_never_does`.

**Alternatives.**

- *The exact check on results too.* It would refuse real rows past scale 22, so it would need `.multipleOf` beside it there, and
  elsewhere it would lengthen every result's schema to refuse values no server returns.
- *A tighter tolerance.* One wide enough for the error of rounding and dividing two doubles, which a true multiple may show, also
  takes a value whose place too many is within it, as that of `1.0500000000000003` is. Only the number's text tells them apart.
- *Rounding the value in the function.* It would change what the caller passed without saying so, which is what the check is for.

**Reason.** A value the server would change without an error is refused before it is sent, on the text of the number the caller
passed, and the two schema libraries give one verdict on everything sent.

**In the code:** `Facets.Number` and `ParameterLowering.Number` in `Haruspex.Emit.Zod`; `Unions`, in which a bare number still covers
a decimal so checked; `TypeScriptHelpers.MultipleOfHelper`.
