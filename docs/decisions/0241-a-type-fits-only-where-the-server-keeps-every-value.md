# A type fits only where the server keeps every value

**Date:** 23 Dec 2026

**Extends** [decision 0068](0068-a-baseline-fits-when-the-running-application-accepts-every-value.md), under which a change fits
only when every value that flows is taken, and [decision 0185](0185-a-baseline-s-json-content-is-judged-by-a-witness.md), which
judges a parameter's JSON.

**Decision.** Where two types are alike in the IR's kind, format and facets, `IrFit` compares the SQL type each scalar keeps, by what the
server was seen to do with values of the one put into the other. A change that loses a value, with an error or without one, is refused.

| From | To | What the server does |
|---|---|---|
| `float` | `real` | rounds most numbers without an error, and fails past the range (8114) |
| `nchar`, `nvarchar` | `char`, `varchar`, a length or `max` | writes a character outside the code page as another, without an error |
| a date or time | one of a narrower range or a coarser fraction | fails (8114), or rounds without an error |

The other way round, each keeps every value and fits. So do two types that differ in name alone: `decimal` and `numeric`, `varbinary(max)` and
`image`, `binary(8)` and `rowversion`. A name haruspex doesn't know can't be shown to fit, and is refused.

1. **A parameter and a table type's column** are judged as the table says. A string whose length is limited was refused already, since its
   length is counted in another unit; the rule is what refuses one that becomes `varchar(max)`, which has none.
2. **An `OUTPUT` parameter's value comes back** into the type the application declares, so the same table is read the other way as well: `real` to
   `float` is refused, as the `float` that comes back is rounded, and so is `varchar(max)` to `nvarchar(max)`. A `smalldatetime` that becomes a
   `datetime2` is refused: `0001-01-01` comes back with error 8114. One case is only there. A `datetime` comes back into a `datetime2` of more
   than three places with the third of a millisecond it holds, so .997 is .9966667, and a driver that reads milliseconds gives .996.
3. **A date in a result's JSON** is text, and the application's schema takes only the form its own type is written in. The server writes a
   fraction with as many digits as the type has places, and no fraction for a whole second. So a change of scale is refused, except to a type
   that writes no fraction. Two more are refused though the places are the same, or none is written, since the application's schema asks more of the
   seconds than that: `datetime` to `datetime2(3)`, as a `datetime`'s third digit is always 0, 3 or 7 and the new one may be any, and `smalldatetime` to
   `datetime2(0)`, as a `smalldatetime`'s seconds are always 00. This is asked of a `FOR JSON` result and of JSON text in a column. In a row the
   driver gives a date of its own, which every schema takes, so there nothing is asked.
4. **A parameter's JSON.** A key read into a `real` where it was read into another number is refused with a number both take and the `real` rounds, `0.1` or
   `16777217`, unless every number sent is a whole one within 2^24 of 0. A key read into a `char` or `varchar` of a limited length where it was read into a
   Unicode type is a warning (HAR6049), as its length is then counted in bytes, and so is a number read into a type the IR doesn't name, as an `int` that becomes a
   `bit` is (255 is then 1). Unicode text read into a `varchar(max)`, whose length isn't limited, fits: it is among the known gaps below.
   In each the IR says the content takes any such value, so no witness can be named that it refuses.
5. **`generate --baseline`** declares the type both procedures keep every value of: the `real` or the `varchar(max)`, whichever database has it. A
   `varchar(max)` beside an `nvarchar(50)` has no such type, since the longer holds fewer characters, so the procedure is left out (HAR6033).
   A date in a result's JSON whose two types are written with different fractions is a union of the two, so the module takes either. A
   key only one database's object lists, where the other's may hold any key, is any JSON there.

**Objects in a result.** The same promise, that the application takes every value, is held for two shapes of object it was not held for.

6. **A key added to a variant of a union** is refused where another of the union's variants may have it. A schema library takes the first variant that accepts
   a value, so the generated schemas tell variants apart by refusing in each the keys the others list
   ([decision 0008](0008-objects-strip-unknown-keys-by-default.md) strips every other). With `{a}` from one branch and `{b}` from the other, a `b` added to the first makes a value neither takes.
   The rule goes on at every depth, into fields, items and what JSON text holds, as the schemas do. Beside a type that may hold any key, such as a map, a key added is
   refused too. A key no variant lists is stripped as before, and a value that is then another variant whole fits.
7. **An object that may hold keys it doesn't list** (`open`, in JSON a column is declared to hold). One that becomes open is refused under `"objects": "strict"`, whose schema refuses such a
   key, and is set aside otherwise. One that is open and no longer lists a key the application reads is refused, since the key may still arrive, with a value of another type, unless the
   application takes any JSON there. An application whose own object is open keeps a key added, so that fits, under `strict` too.

**What one read of a key keeps of another** (26 Dec 2026). The table above is of values converted from one type to another. A `WITH` column
converts the key's text instead, so it has a table of its own (`IrSqlTypes.ReadTakes`), which the fit doesn't ask yet. A pair is in it only where no value tried was lost:

| Read as | Keeps everything when read as |
|---|---|
| any type but text | `nvarchar(max)`; `varchar(max)`, but for `money`, `smallmoney` and bytes |
| `tinyint`, `smallint`, `int` | a wider integer, `money`, or `smallmoney` for the first two |
| `decimal` | a `decimal` of as many digits on either side of the point, `money` or `smallmoney` that hold as many |
| `smallmoney`, `real` | `money`, `float` |
| `date` | `datetime2`, `datetimeoffset` |
| `time`, `datetime2`, `datetimeoffset` | the same of a finer fraction; for `datetime2`, a `datetimeoffset` of one as fine |
| `datetime`, `smalldatetime` | `datetime2` or `datetimeoffset` of three places or more; for `smalldatetime`, `datetime` |
| `varbinary` | a longer one, but not `max` |
| text | text as long, not in a code page where it wasn't in one, nor of a fixed length where its own wasn't |

- **An `int` isn't taken by a `decimal`**, which fails on the `""` that an `int` takes as 0, nor a `bit` by an `int`, which fails on `true`.
- **No text of a limited length takes a type that isn't text.** An `int` reads `1` with any number of zeros before it.
- **`varbinary(max)` takes no other**, because from a parameter of the type `json` a read of `""` as one doesn't end (SQL Server 2025 CU10).
- **A value the read rounds** may be rounded once more by a wider type, to another value than before.

**Consequences.** Some safe changes are refused, since the IR doesn't say what would show them safe. A `varchar` in a UTF-8 collation holds
every character, but the fit doesn't ask which collation a parameter is in. An application that sends only ASCII, or only whole numbers, loses nothing, but
its types don't say so. `IrReadersTests` lists each property of the IR that the fit or the comparison doesn't read, with the reason.

**Known gaps.** The IR doesn't keep, beside a key of a parameter's JSON, which SQL type reads it. What a key takes is said as kinds, ranges and
lengths, so a change between two types that say those alike fits though the server may change the value: a coarser date or time (`datetime2(7)` to
`datetime2(0)`), a shorter `varbinary` (13613), Unicode text read into a `varchar(max)`, a `bigint` that becomes a `float` for a number sent as a string, and text or a date read
into a type that converts it, which fails the call on what it can't convert (`varchar(50)` to `bit`, 245; `nvarchar(50)` to `varbinary(50)`, 13612). So wherever "fits" is said, the
command names each procedure that reads a parameter's JSON on both sides and whose script changed, or may have. It isn't a warning: nothing is known to be wrong, and a
warning at every edit would be passed over. A procedure whose own script is the same isn't named, though the alias type it reads a key into, or a procedure it
passes the JSON to, may have changed in another script.

A `varchar` parameter is in the database's collation, which the IR keeps ([decision 0254](0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md)) and
the fit doesn't ask. So where the database's collation changes, each still fits, and a character the new code page lacks arrives as another without an error: from `Latin1_General_CI_AS` to `Cyrillic_General_CI_AS`, `é` arrives as `e` or
as `?`. A column of a table type keeps its collation, and a change of it is refused.

**Alternatives.**
- *Refuse any change of SQL type.* It refuses `real` to `float` and `decimal` to `numeric`, which lose nothing. A refusal blocks a deployment.
- *Let `float` to `real` fit, as the same kind of number.* The server gives no error, so an application would store another number than it sent and
  nothing would say so.
- *Refuse a key read into a `varchar` for content too.* A refusal there names a witness its content refuses, and this content refuses none.

**Reason.** A fit is a claim that the application already running goes on working. `SqlTypeFitTests` sends values at the edges of each type to every
other of its kind, as a parameter, back from an `OUTPUT` parameter and through `FOR JSON`, and a pair fits exactly where every one arrives as it was.

**In the code:** `IrSqlTypes`, `IrDateTimes`, `IrFit.Values.cs`, `IrFit.Beside.cs`, `IrFit.Content.cs`, `IrCombination.Scalars.cs`; `IrFitTests.SqlTypes.cs`, `IrFitTests.Unions.cs`,
`IrCombinationTests.SqlTypes.cs`, `IrReadersTests`, `SqlTypeFitTests`, `KeyReadTypeObservationTests`, `CombinedTypesTests`.
