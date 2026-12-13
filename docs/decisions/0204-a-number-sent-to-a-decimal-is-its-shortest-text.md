# A number sent to a decimal is its shortest text

**Date:** 13 Dec 2026

**Amends** [decision 0054](0054-a-parameter-is-checked-against-its-declared-type.md), whose check of a decimal's range took its bound
at the nearest double, and [decision 0202](0202-a-decimal-sent-is-held-to-its-places-exactly.md), which noted that a value passing the check may
still arrive changed.

**Decision.** A number a caller sends to a `decimal`, `money` or `smallmoney` passes exactly when its shortest text, which is how JavaScript writes
it, is in the type's range. Where the type's bound is no double's text, the bound checked is the least or greatest double inside it:
`.max(9.999999999999998)` for `decimal(38,37)`, where it was `.max(10)`. It is the rule a declared bound has already
([decision 0189](0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md)), and it holds wherever a decimal is sent: a parameter, an
`OUTPUT` one's input, a table type's column, and JSON inferred from what the procedure reads. A type a result shares keeps the bound at
its nearest double.

**Context.** A bound of more than 15 digits is seldom a double, and its nearest double may lie past it. Observed on 13 Dec 2026 with mssql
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

**Alternatives.**

- *Leave such a number to the server.* It refuses most of them, aloud. It changes others, and in a table type's column, or in JSON, may
  make one NULL.

**Reason.** A number the schema takes is one the type holds.

**In the code:** `Facets.WithinReach` in `Haruspex.Emit.Zod` and `Haruspex.Emit.Valibot`.
