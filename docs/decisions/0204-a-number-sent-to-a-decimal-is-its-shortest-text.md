# A number sent to a decimal is its shortest text

**Date:** 13 Dec 2026

**Amends** [decision 0054](0054-a-parameter-is-checked-against-its-declared-type.md), whose check of a decimal's range took its bound
at the nearest double, and [decision 0202](0202-a-decimal-sent-is-held-to-its-places-exactly.md), which noted that a value passing the check may
still arrive changed.

**Decision.** A number sent to a `decimal`, `money` or `smallmoney` is its shortest text, which is how JavaScript writes it: that text is what is
checked, and what the server is given where the driver would give it another number.

**What is checked.** A number a caller sends to a `decimal`, `money` or `smallmoney` passes exactly when its shortest text, which is how JavaScript writes
it, is in the type's range. Where the type's bound is no double's text, the bound checked is the least or greatest double inside it:
`.max(9.999999999999998)` for `decimal(38,37)`, where it was `.max(10)`. It is the rule a declared bound has already
([decision 0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md)), and it holds wherever a decimal is sent: a parameter, an
`OUTPUT` one's input, a table type's column, and JSON inferred from what the procedure reads. A type a result shares keeps the bound at
its nearest double.

**What is sent.** The generated functions send a decimal of more than 15 digits, and `money`, as that text: `sql.VarChar(41)` with
`decimalText(p.rate)`, which writes out an exponent, since the server refuses one. 41 characters hold a sign, a zero, a point and 38 places.
An `OUTPUT` one is read back from its text with `fromDecimalText`, and a table type's column goes as text in the same way. A `money` `OUTPUT`
parameter is sent and read as the 8 bytes it is, `sql.VarBinary(8)`, a whole number of ten-thousandths, because `money` comes back as text cut to
two places. Its whole number is read from the value's text, never multiplied out: `1.005 * 10000` is `10049.999999999998`. A decimal of 15 digits or
fewer, and `smallmoney`, of 10, is sent as `sql.Decimal`, as it was. JSON was text already.

**Context for the check.** A bound of more than 15 digits is seldom a double, and its nearest double may lie past it. Observed on 13 Dec 2026 with mssql
12.7.14 (tedious 20.3.9) on SQL Server 2025 RTM-CU10, at levels 160 and 170, with numbers the schemas took:

| Sent | To | Arrives |
|---|---|---|
| `10` | `decimal(38,37)` | `9.9999999999999997748809823456034029568` |
| `-922337203685477.6` | `money` | `-922337203685477.5808` |
| `922337203685477.6` | `money`, in a table type's column | an error (8115), or NULL without one |
| `{"v":10}` | `OPENJSON … WITH (v decimal(38,37))` | an error (8115), or NULL without one |

The NULL is what a session with `ANSI_WARNINGS` and `ARITHABORT` both off is given.

**Why a result keeps the nearest double.** The server may return the type's greatest value, and `JSON.parse` reads its text as the nearest
double, past the bound or not. Refusing that would refuse a value the server returned
(`SentDecimalBoundsTests.A_declared_type_a_result_shares_takes_the_greatest_value_the_server_can_return`).

**Why the check is exact.** The shortest text of a double lies among the values that round to it, and those intervals are in the doubles'
order, so a greater double has a greater text. One double is then the last whose text is inside a bound, and every double up to it is inside too.

**Context for the sending.** The driver writes a decimal as `Math.round(value * 10 ** scale)`, a double. Observed, with the same versions:

| Sent | To | Arrived as `sql.Decimal` | Arrives as text |
|---|---|---|---|
| `0.1` | `decimal(38,30)` | `0.100000000000000009025336901632` | `0.100000000000000000000000000000` |
| `7827744917143.57` | `money` | `7827744917143.5696` | `7827744917143.5700` |

**Why the line is at 15 digits.** The driver's whole number is the value's while the error is below half a unit of the last place. The value is rounded
twice on the way, each time by at most one part in 2^53: the decimal to its nearest double, and the product with the power of ten, which is exact itself
up to 10^22. A decimal of 15 digits has fewer than 10^15 units, so its error is below 2 × 10^15 / 2^53, about 0.22 of a unit. One of 16 digits has
up to 10^16, where the same sum gives 2.2 units. Of 4,000,000 random values of each size, none of 15 digits came out as another, and 442,082 of 16 did.
`SentDecimalAgreementTests` sends seeded values of 15 and of 16 digits, at no places, some and all.

**What a caller may notice.**

- A test double that keeps what is bound sees text or bytes where it saw a number. What a double returns for an `OUTPUT` parameter may still be a
  plain number. Anything but a number, NULL, or text or bytes of the form the driver hands over is left as it is, and the result's
  schema refuses it.
- A number past the type's range that reached the server would be error 8114, a conversion that failed, where it was 8023, a broken stream.
  After 8023 the caller's transaction has ended. After 8114 it goes on, so code that catches the error and commits would commit the rest. The
  schemas refuse such a number first, so neither was seen from a generated function.
- In a session with `ANSI_WARNINGS` and `ARITHABORT` both off, text past the range of a table type's column is NULL without an error. That
  too is refused first, which is why the bounds checked have to be exact. In one with `NUMERIC_ROUNDABORT` on, text with too many places is an
  error, and the schemas refuse that as well.

**Not observed: Always Encrypted.** Whether a decimal sent as text reaches a parameter whose column is encrypted with Always Encrypted has not been
tried, and nothing is claimed about it.

**Alternatives.**

- *Send every decimal as text.* It would be one rule for all, but would change every function that sends a small decimal, for values the
  driver was shown to send exactly.
- *Refuse the values the driver would change.* It would refuse `0.1` to a `decimal(38,30)`.
- *A `money` `OUTPUT` parameter as `sql.Decimal(19, 4)`, read back as a number.* What comes back would be right, but what goes in would
  still be the driver's number.
- *Bind it as text and take the two places.* It would lose what the procedure set.
- *Leave such a number to the server.* It refuses most of them, aloud. It changes others, and in a table type's column, or in JSON, may
  make one NULL.

**Reason.** A number the schema takes is one the type holds, and it arrives as JavaScript writes it.

**In the code:** `Facets.WithinReach` in `Haruspex.Emit.Zod` and `Haruspex.Emit.Valibot`; `DriverTypes`, `Conversion` and the helpers
`MssqlPrinter` writes in `Haruspex.Emit.Mssql`.
