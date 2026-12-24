# A CASE or COALESCE the server folds is typed as the result it folds to

**Date:** 7 Dec 2026

**Amends** [decision 0088](0088-a-type-that-depends-on-folding-is-typed-where-the-server-never-folds.md), which typed a type that
depends on folding only where the server never folds. This decision models one folding where the outcome is certain.

**Decision.** When SQL Server derives the type of a `CASE`, `IIF` or `COALESCE`, it folds the expression to one result where
constants alone decide the result every row takes. It then describes, and stores, that result converted to the type over
every result (the chain's type, "Combining types" in the Inference README). It leaves the conversion out where it changes
nothing, so the result keeps its own type. Each such expression is now typed in one of three ways:

1. **Folded to a result worked out from its constants.** The type is that result's own where the conversion changes nothing, and the
   chain's type otherwise. The conversion changes nothing from a string or binary value, fixed or varying, to a varying type
   of its kind (national or not), not `max`, at least as long. Nor does it from a decimal to one of the same precision and
   scale, named `decimal` or `numeric`. A string keeps its own type only where no collation can differ: no `COLLATE`, and
   only permanent tables' columns declared without one. The result is worked out only from what is evaluated exactly:
   comparisons of integer and decimal literals and `money` literals of at most four places, of binary literals of one
   length, and of anything with the NULL literal or a NULL cast (UNKNOWN); `IS NULL`, `BETWEEN` and `IN` over these; `NOT`,
   `AND` and `OR`, where `AND` with FALSE and `OR` with TRUE decide whatever the other side. For `COALESCE`: NULL constants
   first are passed over, and the next argument is the result where it is a literal other than NULL or the only one left.
   A NULL constant is also a `COALESCE`, a `NULLIF`, a decided CASE or a `+` of them, but never one of a `max` type; a `COALESCE` of nothing else is folded
   to its last argument, unless that is a bare NULL.
   No row takes any other result, so only this result's reasons to be NULL count.
2. **Never folded**, as observed: a condition or a first argument that reads a column, a variable or a subquery, under any
   operator, cast, function or predicate (`LIKE`, `REGEXP_LIKE`, `IS DISTINCT FROM`), NULL beside it or not, that no constant
   decides past; and `EXISTS`, `IN`, `ANY` and `ALL` over a subquery, even of constants. The type is the chain's, as before.
3. **May be folded**: anything else, such as `LEN(N'') = 0`, a string comparison (decided by the database's collation), a
   cast of a literal, or a constant that raises (`1 / 0 > 0`, which the server does not fold when it derives the type and
   which fails when run). Where folding to each possible result and not folding give one type, that is the type. Elsewhere
   it is unknown, the reason naming what the server may fold.

**Amended** (23 Dec 2026). A call of a user's scalar function over a column or a variable is not always never folded: from level 150, or under a hint that
sets it, the server inlines a simple one, and folds what it returns. `ISNULL(IIF(dbo.two(id) = 2, NULLIF('a', 'a'), 'crate'), 'order')`, over a function whose body is
`RETURN 2`, returned `'o'` where the IR said `'a'`, `'crate'` or `'order'`. Such a call now may be folded unless the function's body shows
otherwise ("A scalar function the server inlines", in the Inference README). Taking every such call as one that may be folded was simpler, but would have made
`CASE WHEN dbo.is_open(@id) = 1 THEN 'yes' ELSE 'no' END` unknown for a function that reads a table, which the server never folds.
The level is the query's: the one its hint names, or the database's ("The level a query is optimised at", there).

A procedure made with `ANSI_NULLS` off takes nothing as worked out, since no folding there was observed.

**Context.** A random query maker, run against the test server, found twelve fields over six seeds where haruspex gave the chain's type and the
server the folded result's: `COALESCE(N'', name)` over a `varchar(11)` column is `nvarchar(1)`, not `nvarchar(11)`;
`IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4)))` is `decimal(19,4)`, not `numeric(19,4)`. None was unsound for values: the
folded type is never wider than the chain's. But the IR's type is the server's type (decision 0088), and here the IR gave a
type the server never gives. About 260 expressions observed at every compatibility level from 130 to 170, as written and
under `OPTION (RECOMPILE)`, described and stored by `SELECT … INTO`, gave the same answer everywhere
(`FoldingObservationTests.FoldedTypes`).

**Alternatives.**
- *Leave every CASE that may fold unknown where the results differ, as 0088 does for an int's digits.* Sound, but it turns
  the twelve cases, and `COALESCE` with a literal default written first, from typed to unknown, where the server's type is
  certain and observed.
- *Evaluate every constant the server folds: arithmetic, casts, string comparisons, functions of literals.* Once haruspex
  claims the folded result's type, a wrong evaluation gives a length or precision narrower than the value's, which is
  unsound. Arithmetic overflows, casts fail, string comparisons follow the database's collation and padding, and a
  constant that raises is not folded at all. Each would need its own observations; until then they stay "may be folded".
- *Follow collations through expressions*, so a string beside a column of another collation keeps the chain's type
  rather than being unknown. The IR doesn't carry an expression's collation, and the cases are rare.

**Consequences.** The twelve cases are typed as the server types them, except
`CASE WHEN CAST(1 AS bit) > CAST(1 AS bit) THEN serial ELSE kind_name END`, whose cast of a literal haruspex doesn't evaluate,
so it is unknown. A literal default written first in a `COALESCE` gives the literal's type where it is of the same kind.
The rule for an int's digits ([decision 0088](0088-a-type-that-depends-on-folding-is-typed-where-the-server-never-folds.md))
keeps its own, narrower test of what is never folded.
