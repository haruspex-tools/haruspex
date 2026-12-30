# A generated check holds every fact the IR has, and a sent value's type holds what the check takes

**Date:** 29 Dec 2026

**Decision.** Four facts that the generated modules dropped or read loosely are checked, as
[decision 0005](0005-claim-everything-the-engine-guarantees.md) asks.

- **A `bigint` in JSON** is a whole number within its range: the type's, or a CHECK's. `JSON.parse` reads the ends of the type's range
  as the doubles -2^63 and 2^63, so inclusive bounds refuse no value the server writes. The check for a whole number is
  `Number.isInteger`, since Zod's `z.int()` refuses 2^63. A declared `int64` has no range in the IR and gets none, as
  [decision 0190](0190-a-declared-integer-is-checked-whole-before-it-is-sent.md) says.
- **A `date`, `datetime2` or `datetimeoffset` a caller sends** is of the year 1 or later. A `datetimeoffset`'s offset is at most 14:00
  either way, and its instant in UTC is within the years 1 to 9999. SQL Server refuses anything else, so the function refuses it first, with an
  error that names the parameter. The JSON Schema's pattern for a table type's row says the year and the offset, and a note says the instant.
- **A minimum from `LEN` on a single-byte `char` or `varchar`** is in code points. Each byte of such a code page is one character, one
  UTF-16 code unit and one code point, so `CHECK (LEN(code) >= 5)` is `.min(5)`, not `.min(3)`. A double-byte or unknown
  collation keeps code units.
- **A CHECK's or a filter's set on a fixed-length column under a binary collation** is exact, each item followed by spaces to the
  column's length. A `char(3)` checked with `IN ('ab', 'xyz')` holds `"ab "` or `"xyz"`, so its type is that union, not `string`. The spaces are
  counted in the length's own unit: `é` in a UTF-8 `char(3)` is two bytes and one space. An item too long for the column is left out, and where none
  fits, no row can exist and the type is `never`.

**Where the set stays as it was,** exact but for trailing spaces: a `varchar`; a nullable `char(n)`, which `ANSI_PADDING` off may store trimmed; an
unknown encoding; an item with a character outside the Basic Multilingual Plane; and a table type's column, since a caller sends `'ab'` and
the server pads it. Where an exact set meets a padded one, in a `CASE`, a `COALESCE`, a `UNION`, or two databases combined, the exact one is read as padded,
so the result still has a set (`IrValueSet.AsPadded`). `check --baseline` takes an exact item that a padded set of the baseline holds without its trailing
spaces, and refuses the opposite change.

**Where the padding may go.** Converted to a `varchar`, such as in a `CASE` beside `'none'` or stored in a table variable, `"ab "` arrives as `"ab"` where the caller's
`ANSI_PADDING` is off, and a value of spaces alone as one space. The setting is the caller's and isn't in the source, so the set then holds each item both ways and stays exact
([decision 0229](0229-a-literal-is-its-own-value-and-an-operand-s-set-is-converted-with-it.md)).

**What stays unchecked.** `FOR JSON` writes a float with sixteen digits, which rounds the two greatest floats of either sign,
1.7976931348623155e308 and 1.7976931348623157e308, to a number past the range of a double. `JSON.parse` reads that as an infinity, and the
schema refuses it. Taking an infinity would loosen every float for four values, so the emitters' READMEs say it instead.

**Context.** Each of these was a fact the IR held, or the source proved, that a target could check. A fraction passed as a `bigint`. A date in
the year 0, which an unset date often formats as, reached the server, whose error names no parameter. A minimum of five was said as three. And a column of
one-letter codes, made exact by a binary collation, had the type `string`, where a looser collation gave the union.

**Alternatives.**

- *`z.int()` for a `bigint`.* It refuses values the server writes.
- *The type's range for a declared `int64`.* The declaration's own check ignores `format`, so the two verdicts would differ.
- *Pad to a number of characters.* Wrong in UTF-8, where the server counts bytes.
- *Pad in each emitter.* Four places would hold one rule. It is made where a column's facts become the IR's, so every reader of the IR has it.

**Reason.** A type that says less than the server guarantees moves the check into the application. A type that says more refuses the server's own
values. Each rule here rests on an observation of what the server stores, writes or refuses.

**In the code:** `Facets` and `DateTimes` in the Zod and Valibot emitters, `SentScalars` in the JSON Schema emitter; `CheckReader.CountsCodePoints`;
`SqlTypes.AsStored` and `SqlTypes.ToSentShape` in the SQL Server front end; `IrValueSet.AsPadded` in the IR. Observed by `CheckConstraintObservationTests`,
`ParameterObservationTests` and `ForJsonObservationTests`.
