# A filter proves the values it compares a column with

**Date:** 29 Nov 2026.

**Decision.** A filter's top-level `col = literal` or `col IN (literal, …)` proves that every non-null value read from the
column, in the rows the filter keeps, is one of the literals, compared as the filter compared them. The forms and the comparison
are a CHECK's (`CheckReader`), read once for both: AND of conjuncts, each on its own; OR of value sets over the column, as their
union; a NULL in a filter's `IN` list left out, since it keeps no row. The set is the IR's existing value set with the new fact
source `filter` (IR 0.41), whose ref is the condition's location:

- **Exact numbers** (`int`, `decimal`, `money`, the other integer types): `exact`, for a literal within the column's scale and
  precision. A literal past them, a `float`, `real`, `bit`, a date or time, a string against a number and a number against a
  string prove no set.
- **Strings:** `padded` under a binary collation (`_BIN`, `_BIN2`) where every text is the same in any code page; `canonical`
  for a code-page column whose collation's fold is proven; `collation` otherwise, and wherever a `COLLATE` is on either side.
  None is `exact`.

A set holds where a non-null fact holds (README, "Where a fact holds"): `WHERE`, `HAVING` and an inner join's `ON`; an outer
join's `ON` for its optional side only; not, in an aggregate without `GROUP BY`, of an enclosing query's column. It meets the
set the column already has. A column the server may compute again after the filter
([decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md)) gets none. `<>`, `NOT IN`, `NOT`, a
parameter, a variable, another column and any expression prove none.

A `CASE` (searched or simple, and `IIF`) whose tests compare such a column is read once for each value of the set, and once for
NULL where the column may still be NULL as read: each test is TRUE, FALSE or either, by refinement's three-valued logic
(`Typer.Possible`, given an assumption about the value instead of only that it is NULL). A comparison with a literal is decided
only where it compares as the filter did: the same comparison, fold and kind of literal, and no `COLLATE` on either. It is TRUE
where it names the value's own text, or under a canonical comparison one of its canonical form, and FALSE where it names none,
under `exact`, `padded` and `canonical` only. A branch no value takes adds nothing to what makes the `CASE` NULL, nor to its set
of literals; where every value takes some branch, `no-branch-matched` goes. The `CASE`'s type is still over every result.

And a filter proves a variable or parameter non-null as a branch does, in `WHERE`, `HAVING` and an inner join's `ON` outside an
optional side, so an inline function's `WHERE @n IS NOT NULL` makes the `@n` it returns never null.

**Context.** Comparing haruspex's output with a real application's hand-written schemas showed filters proving facts haruspex
didn't draw. `select o.status, case o.status when 'open' then o.opened_at when 'shut' then o.closed_at end as since from
shop.orders as o where o.status in ('open', 'shut')` gave `status` the column's whole type and `since` nullable, though every row
kept has one of the two values and takes a branch.

Observed on SQL Server 2025 RTM-CU10, 29 Nov 2026 (`FilterValueObservationTests` keeps each but the soft hyphen and the
zero-width space, which were probed by hand), over rows holding `'a'`, `'A'`, `'á'`,
`'a '`, `'a  '`, full-width `'ａ'`, `'a'` and NUL, `'a'` and a tab, a soft hyphen, a zero-width space and `' a'`:

| Column | Kept by `= 'a'` besides `'a'` |
|---|---|
| any, `_BIN` or `_BIN2`, `varchar`, `nvarchar` or `char` | `'a '`, `'a  '` only (a `char` reads back padded) |
| `Latin1_General_CI_AS` | `'A'`, trailing spaces, NUL; full-width too in `nvarchar` |
| `Latin1_General_CS_AI` | `'á'`, trailing spaces, NUL |
| `Latin1_General_CS_AS`, `nvarchar` | trailing spaces, full-width, NUL (not the soft hyphen or zero-width space) |
| `Latin1_General_100_CS_AS_KS_WS`, `nvarchar` | trailing spaces, soft hyphen, NUL |
| `SQL_Latin1_General_CP1_CS_AS`, `varchar` | trailing spaces; NUL too against `N'a'`, compared by Unicode rules |
| with `COLLATE` on either side | what that collation keeps |

A tab, a leading space and NUL under a binary collation are never ignored. So no collation keeps only the text a literal names:
trailing spaces are ignored under every one, which the `padded` match says. And the literal isn't always the value kept:
`real = 1.0000001` keeps `1.0000001192…`, `datetime = '…23:59:59.999'` keeps the next midnight, `smalldatetime` rounds to the
minute, `datetimeoffset` compares instants (rows at `+00:00` and `+01:00` both kept), `date = '2026-01-01T10:00'` is error 241,
`bit = 2` keeps nothing and `bit = 'true'` keeps 1, `int = '05'` keeps 5, and `varchar = 1` keeps `'1'` and `'01'`. Exact numbers
compare by value: `int = 5.0` keeps 5, `decimal(5,2) = 1.010` keeps 1.01 and `= 1.001` nothing. `IN` with NULL in its list keeps
the others' rows; `NOT IN` keeps no NULL.

A `CASE` read in the rows kept compares as the filter did: under `Latin1_General_CI_AS`, `where c = 'a'` and `case c when 'a'`
(or `when 'A'`) hit every row, `'A'` and NUL included; a `COLLATE Latin1_General_BIN2` on the `WHEN` misses `'A'`; and over a
`varchar` column under `SQL_Latin1_General_CP1_CS_AS`, `where v = N'a'` keeps `'a'` and NUL, which `case v when 'a'` misses. A
`CASE` decided so keeps its type: `case n.i when 1 then 1 when 2 then 2.5 end` under `where n.i = 1` is `numeric(2,1)`, `1.0`.

**Alternatives.**
- *Claim a string set only where the comparison fixes the text.* No comparison does, since trailing spaces are always ignored,
  so this would draw no string set at all, where the IR already has matches that say what holds. A CHECK and a filter compare a
  stored value the same way, so a match sound for one is sound for the other.
- *Reuse the `expression` fact source* (no IR change). It means "every result is a literal", which a filter isn't, and a reader
  of the origins graph would be told the set came from an expression.
- *Decide a `CASE` by a second evaluator* over the set. The three-valued logic is refinement's; a copy would drift from it.
- *Take the decided branch's type.* The server types the expression over every result, observed.
- *Read bounds and lengths too* (`c > 0`, `len(c) > 3`). The reader reads them for a CHECK, but no emitter takes a bound from a
  filter yet; left for a later row.

**Reason.** A filter keeps a row only when its condition is TRUE, a CHECK refuses one only when it is FALSE, and for a non-null
value each form read is TRUE or FALSE, never UNKNOWN. So the two keep the same non-null values, compared the same way, and
reading them with one reader keeps the rules in one place.

**What it costs.** A `CASE` over a CTE's or derived table's column filtered inside it isn't decided outside: the set travels
with the value, but not the comparison the filter made. A string column of a CTE, derived table or temporary table filtered
outside it gets no set, since its collation isn't tracked. A `CASE` testing two filtered columns is decided by the first only.
Under a collation with no proven fold, a test of another text than the filter's is never decided. Each claims less. A
`collation` set is a note, not a constraint, in the emitters.

**In the code:** `CheckReader.ReadFilter` and `FilterValues` (Semantics); `Typer.Refine`, `Typer.FilterSet` and `Typer.Filtered`
(`Typer.Refinement.cs`), `Facts.Sets`, `Typer.Reached` (`Typer.Case.cs`); `IrFactSourceKind.Filter`; `FilterValueTests` and
`FilterValueObservationTests`.
