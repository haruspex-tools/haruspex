# An expression SQL Server refuses for its type refuses its module

**Date:** 22 Dec 2026

**Decision.** Where a `CAST`, `CONVERT`, `TRY_CAST` or `TRY_CONVERT` is between types that don't convert, SQL Server refuses the whole
module when it is created (529), so nothing of the module is typed: what reads it is unknown, and it gets
[HAR2109](../diagnostics/HAR2109.md) where the refusal is sure, by the rule of
[decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md). It is refused only where it was observed to be and the
value's type is known exactly. Where it isn't, nothing is said.

**Context.** [Decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) and
[decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) did this for the operators and for the conversions the
server makes unasked. A procedure with `CAST(i AS date)` was still typed: the column was unknown, and the ones beside it were claims about a result set
nobody will see.

**What was observed.** Everything here was read from one build, SQL Server 2025 (17.0.5035.5), at every compatibility level from 100 to
170. `CastGridTests` puts each built-in type and the `NULL` literal through each form to every other, and compares what haruspex warns of
with the server at each of those levels. At a level outside them, nothing is said; with no level known, what every level refuses is.

- The five forms refuse the same pairs: `CAST`, `CONVERT` with and without a style, `TRY_CAST` and `TRY_CONVERT`. `TRY_CAST('zz' AS date)` is NULL when it runs, but
  `TRY_CAST(1 AS date)` is refused. At 100 there is no `TRY_CONVERT` (195), which is found first.
- They are the pairs `ConversionChart` refuses, and one more: a `max` string or binary value into `sql_variant`, which the chart, of types without
  lengths, can't say. `ImplicitConversion.KindOf` adds it for both kinds of conversion.
- A `NULL` literal converts to every type.

**Where it is looked for.** Wherever [decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) looks for an operator:
`CastRefusals` is one more `ICreateCheck`. It takes its place in the same order, where the expression ends, so what is inside it comes first
(observed: `RefusedExpressionObservationTests`, which compares whole modules of each kind with the server).

**Left out, and still typed.** Each of these is refused by the server and not checked, so the rest of its module is typed though it can't be created:

- a `geography`, `geometry` or `hierarchyid`, converted or converted to: types haruspex doesn't model
  ([HAR2007](../diagnostics/HAR2007.md));
- a `vector` converted to one of another number of dimensions (42204);
- an argument of a type a built-in function doesn't take (206, 257, 8116, 8117);
- a value of a type that can't be compared, in a `DISTINCT`, `ORDER BY`, `GROUP BY`, `PARTITION BY`, `UNION`, `INTERSECT` or `EXCEPT` (305, 306, 421, 5335 and others).

**Alternatives.**

- *Say it where the cast is typed.* The typer already finds the cast unknown there, but by its own types, which are upper bounds in places,
  and only for the casts it reaches. A refusal needs the type the server gives the value, wherever it stands.
