# A JSON number is judged by what the `json` type keeps of it

**Date:** 14 Dec 2026

**Amends** [decision 0195](0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md), whose check counted a number's
decimal places as written, and whose claim to be exact for every double was false; and two records that repeat it,
[decision 0203](0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md) and
[decision 0210](0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md).

**Decision.** `jsonTypeChanges`, the check of the numbers in JSON a generated function writes for a `json` parameter, works out what
SQL Server keeps of each number and compares the two values. A number is kept where what the server keeps reads back, in JavaScript, as
the same number the text does; a number that isn't zero and is kept as zero is changed. How a number is written decides nothing by itself.

**What the server keeps**, observed on SQL Server 2025 RTM-CU10 at compatibility levels 160 and 170 (`JsonTypeNumberObservationTests`):

| The number as written | What is kept |
|---|---|
| In more than 128 characters | Nothing: error 13648 |
| Without an exponent, in at most 38 digits, the `0` alone before a point not counted | The text as written; `-0` becomes `0` |
| Without an exponent, in more digits | The decimal rounded half away from zero to 10 places. Where that is 10^28 or more, as with an exponent |
| With an exponent | The nearest double, its exact value rounded half away from zero to 10 places. 10^28 or more is error 1007 |

**Halfway between two doubles** the server reads the one nearer zero. JavaScript reads the one whose last bit is 0. `JSON.stringify` writes
some doubles as such a text, all of them from 1e21 up: `3.8e+22` is 38000000000000004194304 in JavaScript, and the server keeps
37999999999999995805696. So a plain number a caller passed was stored as its neighbour without a word. The function now refuses it:
"The json type would store 3.8e+22 as 3.7999999999999996e+22, a slightly different number".

The rule held for every text of at most 19 digits tried, 14,687 of them halfway and some 2,600 beside a halfway point. Zeros at either end don't count:
it held too for 80,000 such numbers written out to between 20 and 59 digits with zeros, half of them halfway and half beside it. `JSON.stringify` writes at most 17 digits.

**What changes in the check's answers.**

- `1.00000000000e-1` and `1000000e-11` were refused as rounded, and are kept. Only `JSON.rawJSON` writes such a number.
- `1.23456789012e0`, and a number in more than 38 digits, were let through, and are refused where they are rounded. These too only
  `JSON.rawJSON` writes.
- A number of more than 128 characters is refused with its own message. Decision 0203's helper refused it already.
- `3.8e+22` and the others like it are refused.

On every other double, the answer and its message are what they were.

**What stays unchecked, and why.**

- *A number in 20 digits or more, zeros at either end not counted, at halfway between two doubles or above it by less than a thousandth of the gap between them.* Its
  stored value may be the next double down, the smallest step there is at that size. The server reads most such texts as the lower
  double and the others as the upper, by a rule we didn't find, so any refusal there would sometimes be wrong. The check says nothing. Only
  `JSON.rawJSON` can write one, inside an open object or a part of any JSON. About one text in a thousand of that length, picked at random, falls there.
- *The reason given for a number barely past 1e28*, such as `100000000000000006827e8`. The message is that of error 1007, but the server takes the number and stores it as 1e28.
  The value is changed all the same, so the refusal is right.
- *Text a caller writes*, for a `json` parameter without content: decision 0203's check, which refuses only what the server refuses, is
  unchanged. Its note says what is rounded.

**What the claim rests on.** 582,000 texts were compared with the server while this was designed: no refusal was wrong, and every changed number let through
was of the first kind above. The tests hold a model of the rules (`JsonTypeNumbers`) to the server on each rule's edges and on
some 6,000 texts from a seed, and hold the helper to the model on 30,000 more, through both validators on every double decision 0195 names.

**Alternatives.**
- *Trim the zeros, then count decimal places as before.* It mends `1.00000000000e-1` alone. The count says nothing of a number with a positive exponent or none.
- *Let the halfway doubles through, and say so in the note.* The change is tiny, but the function can't tell whether the caller minds, and
  decision 0195 promises that nothing is changed without a word.
- *Refuse every number the server may read as another double.* It would refuse numbers the server keeps, 42,000 of the 119,000 tried there.
- *JavaScript's BigInt for the arithmetic.* TypeScript knows the name only where an application's `target` or `lib` is ES2020 or later, so a module
  that compiles today could stop compiling. The check works on the digits as text.

**In the code:** `TypeScriptHelpers.JsonTypeHelper`; `JsonTypeNumbers` and `JsonNumberTexts` in `tests/Shared`.
