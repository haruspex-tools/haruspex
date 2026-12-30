# An exact length is a fact of the value, not of its type

**Date:** 30 Dec 2026.

**Decision.** A value of `char(n)`, `nchar(n)` or `binary(n)` is claimed to be n long only where something is known to have padded it. Otherwise it is at most n.

- **Converted from another type or length**, it is padded.
- **An expression that gives back one of its operands** (`CASE`, `COALESCE`, `ISNULL`, `UNION`, `LAG` with a default, a shift) is n long where each operand is, or is converted from another type or length.
- **A sum**, by `+` or `||`, is as long as the values it adds.
- **A cast or an assignment to the value's own type** keeps what is known of the value.
- **A `char(n)` under `COLLATE`** is n long only where it is directly a table's own column, and not a computed one.
- **A `binary(n)` or `nchar(n)`** column of `OPENJSON … WITH` or of `WITH RESULT SETS`, a parameter read in the body, a function's result and what an `OUTPUT` parameter gives back are at most n.
- **Stored or assigned as `varchar(n)` or `varbinary(n)`**, a value is at most its length, whatever it was before.

What a client may send to a parameter is unchanged.

**Context.** The claim came from the type, so each expression that didn't pass on what was known of its operand claimed the full length again. SQL Server gives a shorter value for two reasons, which are apart.

*The server doesn't pad, whatever the caller's settings are.* This happens with the default settings, and only to `binary(n)` and `nchar(n)`.

| Form | A short value |
|---|---|
| a column of `OPENJSON … WITH` | arrives short |
| the same, cast to its own type, given to a variable or parameter of it, returned by a function that isn't inlined, or in a declared result set of it | stays short |
| the same, given to a variable by `SET @v = t.c = …`, which pads it in the column | stays short in the variable |
| the same, cast to another type or length, or stored in a `NOT NULL` or table variable's column | is padded |
| an `OUTPUT` parameter given one | gives it back short, to the client too |
| a sum with one | is short by as much |
| a `char(n)` in any of these | is padded |

*The server cuts trailing spaces and zero bytes while the caller's `ANSI_PADDING` is off*, of `char(n)` and `binary(n)`, and that setting is one haruspex doesn't see.

| Form | With the setting off |
|---|---|
| a nullable column of a temporary table, or of a table created so | is cut |
| a conversion or a store into `varchar(n)` or `varbinary(n)` | is cut |
| into `varchar(max)` or `varbinary(max)` | is kept |
| a computed `char(n)` under `COLLATE`, or a derived table's, a view's, an inline table function's or a computed column | is cut |
| a table's own stored column under `COLLATE` | is kept |
| a cut value given back by `CASE`, `ISNULL`, `UNION` and the like | stays cut |
| a `char(n)` column that a `CASE` gives beside a computed `char(n)`, cast to its own type, through a derived table too | is cut |

Each was observed on SQL Server 2025, as the length the client receives (`ExactLengthObservationTests`). `DATALENGTH` in the same query isn't enough, since it may read a value before it is cut.

**Alternatives.**
- *Correct each expression that was seen to be wrong.* The next one that forgets to pass the fact on would claim too much again. Now one that forgets claims too little.
- *Follow the arguments of each call, and each function's body.* It would keep the length of a parameter that only a client sends, and of a function that always returns a padded value. The server also decides
  which functions it inlines, and that changes whether they pad.
- *Claim "at most" everywhere.* It would lose true claims, such as of a `NOT NULL` column.

**What it costs.** These lose an exact length though nothing was seen to make it wrong:

- a cut column cast to its own type, which is padded;
- a `binary(n)` or `nchar(n)` parameter that only clients send, an `OUTPUT` parameter given a padded value and a function that returns one;
- a declared result set's column whose value was converted;
- some assignments to a `varchar(n)` or `varbinary(n)` variable, such as by `FETCH`;
- a temporary table's column under `COLLATE`.

A cast to another length and back, such as `CAST(CAST(@b AS binary(9)) AS binary(8))`, gives the claim again.

**What is not known.** Only SQL Server 2025 was tried. No `rowversion` that ends in a zero byte was made in a table, so one stored as `varbinary` is claimed as at most 8 bytes.

**In the code:** `SqlTypes.AtMostItsLength` and `SqlTypes.AtMostWherePassedShort`, `Typer.OfLength` and `Typer.MayBeShort` (`Typer.ValueSets.cs`), `Typer.SumOfLengths`, `OutputParameterTypes`; `ExactLengthTests` and
`ExactLengthObservationTests`. It adds to [decision 0095](0095-a-length-is-the-server-s-and-a-target-claims-the-fewest-code-points-it-can-hold.md) and [decision 0229](0229-a-literal-is-its-own-value-and-an-operand-s-set-is-converted-with-it.md).
