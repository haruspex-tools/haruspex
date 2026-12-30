# A literal is its own value, and an operand's set is converted with it

**Date:** 18 Dec 2026

**Decision.** A string, integer or decimal literal is its own value: a one-item exact set, with its sign, from the literal, set
where it is typed. An expression that returns one of its operands' values carries their sets, each converted to its type as the
server converts it, by one rule (`Typer.ConvertedSet`): `CASE`, `IIF`, `CHOOSE`, `COALESCE`, `ISNULL`, a set operation's column,
a `VALUES` column and a value stored. A string is cut short to the type's length and padded to a fixed one; a number is rounded or
truncated into the type, and one outside it, which is an error or NULL, is no value. Where the conversion may change a value in
a way not modelled, there is no set: a number into a string or a `bit`, a string into a number or a date, a character beyond ASCII
into a `varchar` whose code page may lack it. Sets of different matches are not merged, but for an exact set beside a padded one, which is read as padded ([decision 0273](0273-a-generated-check-holds-every-fact-the-ir-has.md)). Every other expression builds its value
afresh, and so has no set, unless it returns an operand's value unchanged (parentheses, `NULLIF`, `MIN`, a derived table's
column): **a value keeps its operand's set only where the server returns that operand's value unchanged**, and an operator added
later keeps to that.

**Context.** Before, a literal carried a type and no value, and three places (a `CASE`, a set operation and a write) each read the
literal's text again to make a set. Anywhere else the fact was lost: `'order' AS kind` was `z.string().max(5)` where
`IIF(1 = 1, 'order', 'order')` was `z.enum(["order"])`, and a bare literal as `COALESCE`'s fallback dropped the other argument's
set. A constant column is how SQL tags a row, and is the field a TypeScript reader narrows a union by. Observed on SQL Server
2025 RTM-CU10 (LiteralValueSetObservationTests, under a case-sensitive and a case-insensitive collation):

- `ISNULL` is its first argument's type, so `ISNULL(varchar(3), 'order')` is `ord` and `ISNULL(char(10), 'ab')` is `ab` padded to
  ten; `COALESCE`, `CASE` and `UNION` beside a `char` are `varchar` and don't pad the literal;
- `ISNULL(decimal(3,1), 2.25)` is 2.3, `ISNULL(int, 2.7)` is 2, `ISNULL(bit, 2)` is 1, `ISNULL(varchar(1), 10)` is `*`;
- `ISNULL(varchar under Greek_CI_AS, N'é')` is `e`, and into a UTF-8 `varchar(1)` it is an empty string;
- `'a' UNION 'a  '` gives `a`, and under a case-insensitive collation `'Order' UNION 'order'` gives one of them: a set holding
  both still holds;
- under the caller's `ANSI_PADDING` off, a temporary table may cut a value's trailing spaces, and only sometimes does:
  `SELECT CASE WHEN … THEN 'c  ' ELSE 'debtor' END … INTO #t` stores `c`, while `SELECT 'a  ' AS x INTO #t` keeps `a  `. It
  never adds any, and on it nothing is cut. So a set stored in a temporary table's `varchar`, or its nullable `char`, holds
  each item with and without its trailing spaces, and stays exact: `'c  '` and `'debtor'` give `c`, `c  ` and `debtor`, and
  `'credit'`, `'debtor'` and `'settled'` stay an enum. A value of spaces alone keeps one of them: `'   '` is stored as `' '`, never as
  an empty string, and so is `''` in a nullable `char(3)`, which pads it first; `''` in a `varchar` stays empty, and a
  `varchar(max)` keeps every space. So such an item is held as it is and as one space. Before this decision a declared temporary table's set was made padded
  instead, a regex where an enum holds, and `SELECT … INTO` kept a `CASE`'s `'c  '` alone, which the server may store as `c`.
  The conversion is what cuts, so it is the same in a `CASE`, a `COALESCE`, an `ISNULL`, a set operation and a table variable: a string of another type
  converted to a `varchar(n)`, or one stored in a table variable's, is held with and without its trailing spaces. A conversion to `varchar(max)` or a national type keeps every space,
  but an `INSERT` of several rows of `VALUES` combines them first, as a `varchar(n)` where none is national or of `max`. So a `char` or `varchar(n)` string stored in a table
  variable's `varchar(max)` or `nvarchar` column is held both ways too, whatever the statement that stores it, which is wider than the server for one that isn't such an `INSERT`. A `char(n)`
  pads, but a `char` beside another `char` in a `CASE`, a `COALESCE`, an `ISNULL`, a `GREATEST` or a `LEAST` may still arrive cut, though both are of one length. So the result is then at
  most n characters, not exactly, and its set holds each item both ways. The server cuts a column that comes after a computed value and not one that comes before it. The rule doesn't
  tell them apart: which is a column isn't kept through a derived table or a view, and a wrong guess there would be a wrong claim.
  Where another write to the column stores a padded set, such as a filter's `IN ('open', 'shut')`, the exact set is read as
  padded beside it, each item without its trailing spaces, and the column holds one padded set, as it did before.

**Alternatives.**

- *Make each set where it is used, by reading the literal again.* That is what there was: every new place that wants the fact
  adds a reader, and a negative decimal needs the sign read the same way each time.
- *Join the sets with no conversion.* `ISNULL(varchar(3), 'order')` would claim `order`, which the server never returns.
- *Merge an exact set into a collation set* (`COALESCE(status, 'none')`, `status` under a CHECK): sound only under the result's
  collation, which needs more than this decision; left out, so there is no set.
- *Carry sets into variables.* A variable keeps its declared type's facts for every value it is assigned, a column's set
  included; carrying sets through assignments, loops and `OUTPUT` arguments is a change of its own.

**Reason.** The fact is known where the literal is typed, and one conversion rule says what becomes of it, so no claim depends on
which caller read the syntax, and a set is never claimed of a value the server changed.

**In the code:** `Typer.OwnValue` (from `Typer.FromString`, `Typer.FromNumeric` and `Typer.Integer`), `Typer.JoinedSets` and
`Typer.ConvertedSet` (`Typer.ValueSets.cs`), and their callers `Typer.Results`, `Typer.Coalesce`, `Typer.IsNull`,
`Typer.SetValues`, `Typer.Literals`, `Typer.StoredSet` and `Walker.Stored` in `Haruspex.SqlServer.Inference`. Tested by
`LiteralValueSetTests` and `LiteralValueSetObservationTests`.
