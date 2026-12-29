# A date or time OUTPUT parameter is bound as its own type

**Date:** 13 Dec 2026

**Amends** [decision 0055](0055-dates-and-times-are-sent-as-iso-8601-strings.md), under which every date or time was sent as text.

**Decision.** A generated function binds a date or time `OUTPUT` parameter as the driver's own type for it, with its scale, so that it comes back as the
`Date` a column of the type gives. The caller still gives the ISO 8601 text decision 0055 describes, and the function makes of it a `Date` that the driver
writes as that clock time, whatever the process's time zone and the pool's `useUTC`. A parameter that is only an input is still sent as text, and
so are a table type's column and a query file's parameter, none of which comes back.

| Type | Bound as |
|---|---|
| `date` | `sql.Date` |
| `time(n)` | `sql.Time(n)` |
| `datetime`, `smalldatetime` | `sql.DateTime` |
| `datetime2(n)` | `sql.DateTime2(n)` |
| `datetimeoffset(n)` | `sql.DateTimeOffset(n)` |

**Context.** One type serves both ways: the driver sends an `OUTPUT` parameter's value as the type it is declared to come back as. Bound as text, the value
came back as text, which the schema of a `Date` refused, so a function whose procedure set one always failed. Observed on 13 Dec 2026 with mssql 12.7.14
(tedious 20.3.9) on SQL Server 2025 RTM-CU10, at levels 100 and 170:

- The text that comes back is SQL Server's, not ISO 8601: `Nov 16 2026  8:30AM` for a `datetime`, whose seconds are gone.
- Bound as its own type, the value is the one a column holding the same gives, with the digits past a millisecond (`nanosecondsDelta`) and NULL as `null`.
- The driver's own types read text with `Date.parse`, in the process's zone, and keep milliseconds of it. A `time` they refuse.
- Given a plain `Date`, the driver sends its UTC fields, or its local ones where `useUTC` is off, so no plain `Date` is right for both.
- `datetime` bound as `sql.DateTime2` comes back as another time: .997 of a second as .996.
- `smalldatetime` bound as `sql.SmallDateTime` with `useUTC` off can change its day without an error, in zones whose offset in 1900 had seconds, such as Monrovia's: a
  midnight arrives as the day before's, and the driver fails to write 1900-01-01T00:00:00. It counts the days from 1900 in the zone it loaded in. `sql.DateTime` holds
  every `smalldatetime`, so the server changes none.

**What is sent.** An object of a class the module writes, a `Date` whose local fields are its UTC ones, so that the driver sends the same with `useUTC` on or off. It carries the digits past a
millisecond as `nanosecondDelta`, where the driver looks for them, and a `datetimeoffset`'s offset as its `getTimezoneOffset`, so that both reach
the parameter. `clockTime` makes one of the text, and is written only into a module that has such a parameter.

**What it relies on.** The getters and `nanosecondDelta` are how the driver is written, not what it documents: a driver that read a date in another way could move an
input without an error. mssql is pinned in the tests, which would show it there. An application chooses its own, so versions were tried by hand, each with
1,462 values in New York and in Kathmandu, with `useUTC` on and off. Every value arrived as its text does in mssql 10.0.6 (tedious 16.7.1), 11.0.3 (18.6.2),
12.0.0 (19.2.2), 12.7.14 (20.3.9) and 12.8.4 (20.4.4).

**What a caller may notice.**

- A value the type can't hold is refused by the schema, before the connection is touched: a `date`, `datetime2` or `datetimeoffset` before the year 1, and a
  `datetimeoffset` with an offset past 14 hours, or one that puts the instant outside the years 1 to 9999 (`0001-01-01T00:00:00+14:00`)
  ([decision 0273](0273-a-generated-check-holds-every-fact-the-ir-has.md)). As text it was the server's error 8114. The function, `clockTime`, refuses the offset itself: sent as it is, `+15:00` gave error 8023, a broken stream, and the caller's
  transaction had ended (`ENOTBEGUN` at the next request).
- Nothing is rounded that was not before. The server makes of each value what it makes of the text.
- A test double that keeps what is bound sees a `Date` where it saw text, and one that gives an `OUTPUT` parameter's value gives a `Date`, as it does for a column.

**Alternatives.**

- *Bind as text and read the text back.* A `datetime`'s text has no seconds, and the month's name follows the session's language.
- *Bind as text and have the schema take a string.* The same, and a value would be a `Date` in a row and a string beside it.
- *A plain `Date` of the clock time in UTC.* Right with the driver's default, and moved by the zone with `useUTC` off, which the function can't see.
- *Run the procedure in a batch that converts the value.* Exact, but a procedure run inside a batch is called otherwise than the rest are: its
  result sets and the batch's share one list, and its return code has to be carried by hand.
- *Send every date as its own type.* One rule for all, but text is exact without relying on how the driver is written, so it stays wherever nothing comes back.

**Reason.** What comes back is what the schema says, and what goes in is still exactly what the caller wrote.

**In the code:** `DriverTypes.OfOutput`, `Conversion.ClockTime` and the helper `MssqlPrinter` writes; `OutputParameterTests` sends every type's
edges and values from a seed through the generated functions.
