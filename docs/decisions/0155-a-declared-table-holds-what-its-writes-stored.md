# A declared table holds what its writes stored

**Date:** 29 Nov 2026.

**Decision.** A column of a temporary table the body creates with `CREATE TABLE #t (…)`, or of a table variable, holds what the
body's writes stored in it, met with its declaration. Both tables start with no rows, and every row in them was put there by a write
the walk reads, so the column's value is the join of every value written to it, each converted to the column's type, from every
write reached on any path, a loop's every pass included. An insert that leaves the column out adds its default, its next identity
value or NULL. A read takes the join met with the declaration: null only where both allow it, with the facets of both. Before any
write, the column reads as its declaration.

- **The value converted, never the value written.** The server converts on the way in (`'G'` into `char(4)` is `'G   '`), so a
  value set survives only where each item can be converted: strings into a string type, cut short to its length and padded to a
  fixed one, and exact numbers into an exact number type, rounded or truncated, with an item outside the type left out. A string
  set holds into `char` or `varchar` only when it is printable ASCII, and canonical and collation sets only into an `nvarchar` as
  long. Anything else gets its type's facets, and keeps whether it may be null.
- **The callers' session decides where a conversion is NULL**, as for any conversion ([decision 0038](0038-the-callers-session-is-declared.md)):
  an overflow is NULL only under `ANSI_WARNINGS` and `ARITHABORT` both off, and a decimal rounded to fewer places only under
  `NUMERIC_ROUNDABORT` on as well; an option not declared is assumed to be the one that makes it NULL. `ANSI_PADDING` can't be
  declared, so a temporary table's `varchar` and nullable `char` are assumed either way: their values may have lost their trailing
  spaces. It is a candidate for the callers' declared session ("The callers' session" in the Inference README).
- **A path that writes nothing adds nothing.** A table with no row on one path joins there as nothing, the bottom, not as its
  declaration, so an `IF` without `ELSE` keeps the other path's facts.
- **NULL adds only its reasons.** A NULL written, or a column left out, says nothing of the non-null values, so the column that holds
  `'G'` or NULL is `'G'` when it is not null. It is stored apart from the values as a value of no shape
  (`Value.StoredNull`), joined by `Value.JoinStored`.
- **Later writes join in**: `UPDATE`, `MERGE`, `OUTPUT … INTO`, `INSERT … EXEC` and a callee writing the caller's table. An `UPDATE`
  of a column that holds no row changes nothing. A write whose values aren't read, `ALTER TABLE … ADD` and `ALTER COLUMN` store the
  declaration, which every later join keeps. `DELETE` and `TRUNCATE` change no fact.
- **`INSERT … EXEC`** stores the callee's columns by position through the same conversion. A callee whose results are not known
  stores the declaration; a callee whose results are declared stores the declaration's facts, and the caller's results list the
  declaration's claim with `via`, as a direct call's do: a declaration is checked when it runs, not proven.
- **A table the body doesn't create** is the caller's, holding rows haruspex can't see, and stays `caller-temp-table` when the
  procedure is read alone. A `ROLLBACK` still makes the temporary tables the body touched unknown. It leaves a table variable's rows,
  so its stored facts still hold.
- **No IR change.** The facts are the values' own (a literal's set has the source `expression`), carried through the table.

**Context.** Comparing haruspex's output with a real application's hand-written schemas showed temporary tables and table variables
throwing away what was put in them. `SELECT … INTO` already kept its columns' facts, but a declared table was always its
declaration. `declare @lines table (kind varchar(20) null); insert @lines (kind) select 'goods' union all select 'carriage'; select
kind from @lines` typed `kind` as `varchar(20)`, nullable, and not as `'goods' | 'carriage'`, never null.

Observed on SQL Server 2025 RTM-CU10, 29 Nov 2026 (`StoredFactsObservationTests`):

| Written | Stored |
|---|---|
| `'G'` into `char(4)` | `'G   '`; into a nullable `char(4)` or a `varchar` of a temporary table created under the caller's `ANSI_PADDING` off, `'G'` and `'ab  '` as `'ab'`; a table variable pads whatever the setting |
| `'abcdef'` into `varchar(3)` | error 2628; under `ANSI_WARNINGS` off, whatever `ARITHABORT` is, `'abc'`; a default too long is the same |
| `7` into `decimal(5,2)` | `7.00`; `4.565` as `4.57`, `-4.565` as `-4.57`, `99.995` as `100.00` |
| `4.7` and `-4.7` into `int` | `4` and `-4` |
| `12345` into `decimal(5,2)` | error 8115; NULL under `ANSI_WARNINGS` and `ARITHABORT` both off; by `INSERT … EXEC`, error 8114 even then |
| `N'é'` into `varchar` of `Greek_CI_AS` | `'e'`; `N'Ω'` into `Latin1_General_CI_AS` as `'O'`; ASCII unchanged in every code page tried |
| a `datetime2` into `date` | the date |
| a column left out | its literal or expression default, its next identity value, or NULL; a computed column computed |

A `ROLLBACK` left a table variable's rows and undid a temporary table's. A trigger can't be created on a temporary table (167), and
`TRUNCATE TABLE` and `ALTER TABLE` of a table variable are syntax errors.

**Alternatives.**

- *Keep the inserted values as they are.* Wrong for every conversion above: a `char(4)` column would claim `'G'`, which it never
  holds.
- *Track only nullability.* Sound and simpler, but it leaves the value sets the slice was asked for, and the conversion rules are
  the same work for both.
- *Treat a NULL as any other value.* The join would drop every value set as soon as one insert leaves the column out, which is the
  common case.

**Amended** (27 Dec 2026). "Every row in them was put there by a write the walk reads" left out one way in: `ALTER TABLE #a SWITCH TO #t`
moves every row of `#a` into `#t`, which must be empty, so a `#t` that had held only 1 was claimed to hold 1 when it held what came from
`#a`. Observed on SQL Server 2025 RTM-CU10 (`A_switch_moves_every_row_of_one_temporary_table_into_another`): the same with
`PARTITION 1`, in a procedure called and in a trigger. Through a synonym, to the table itself, and to or from a permanent table it
fails. Both tables are unknown after it. To catch the next such statement, the walk lists the places where naming a temporary table is
modelled, and a table named in any other is unknown after the statement (`OtherTemporaryUses`).
