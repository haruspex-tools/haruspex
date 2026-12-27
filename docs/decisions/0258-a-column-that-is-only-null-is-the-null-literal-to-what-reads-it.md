# A column that is only `NULL` is the `NULL` literal to what reads it

**Date:** 26 Dec 2026

**Decision.** A column of a query that is only `NULL` has no type in SQL Server. What reads it through a derived table, a CTE, a `VALUES` list, a set
operation, a `PIVOT` or an `UNPIVOT` takes it for the `NULL` literal, and so does haruspex: each rule for a `NULL` written holds for the column too, those
for what the server folds and what it refuses included. A column beside a group is the exception (Consequences).

- **`BareNull` says which expressions count.** It answers yes, no or not known, form by form, from what was observed. A form that wasn't is not known. The README's section
  "A column that is only `NULL`" lists them.
- **Something may give the column a type:** one query or row of a set operation with a type gives it that type. A view, an inline function, a scalar
  subquery and a recursive CTE make it an `int`, as a result set does.
- **Beside a value with a type, `NULL` is of that type**, a string's or a binary value's of length 1. An operator then gives what it gives two such values.
- **A function of `NULL` is typed only where its type was observed:** those that take any number take it for a `float`, and those that change a string
  for a `varchar(1)`. The others stay unknown.
- **`CONCAT` tells the two apart:** it counts one character for the column and none for a `NULL` written.
- **What is always `NULL` is never cut and never fails to fit the type a result set is declared with**, so [HAR2104](../diagnostics/HAR2104.md) says neither of it. Only its type can be
  refused (11538), as that of `UPPER(NULL)` is for a `varbinary`. The empty string `CONCAT` makes of `NULL`s alone is never cut either. It fits no decimal and no `uniqueidentifier` (8114) and no `json`
  (13609), and its type can be refused too. Nothing is said of the `json`.

**Context.** The column was read as the `int` a result set sends it as. Over `(SELECT NULL AS n) AS d`, `ISNULL(d.n, 'abc')` was claimed an `int` where SQL Server returns
`'abc'`, so the generated schema refused the row, and `ISNULL(d.n, 5.25)` was claimed an `int` where it returns 5.25. `ABS(NULL)` was claimed an `int` where it is a `float`.

**What was observed.** Everything here was read from SQL Server 2025 at compatibility 100, 130 and 170, where it is the same. `NullColumnObservationTests`
and `OperandTypeObservationTests` compare haruspex's types and refusals with the server's over every source, operator and function above.

**Alternatives.**

- **To leave every expression over such a column unknown.** It is sound, and loses types the server gives by one rule that was observed to hold.
- **To give such a column no type in the results too.** A result set sends an `int`, which is what a caller reads.
- **To take a form that wasn't observed for the literal.** A wrong "yes" types the other argument of an `ISNULL`, which is the untrue claim this removes.

**Consequences.** Such an expression changes type, or is typed where it was unknown. A module that uses such a column where SQL Server refuses a `NULL`
written is refused, and named by [HAR2109](../diagnostics/HAR2109.md). Nothing is said of a refusal over a `PIVOT` or an `UNPIVOT`.
Beside a group or an aggregate the column is refused where it stands alone in the select list (8120), though a `NULL` written is taken there, and in the `ORDER BY` (8127), where a
`NULL` written is refused too (408). Nothing is said of it inside an expression
([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)).
