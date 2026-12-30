# A sort by a constant the server works out refuses its module

**Date:** 29 Dec 2026

**Decision.** A query or a window sorted by a whole number that SQL Server works out when it creates the module, such as `ORDER BY 1 + 1`, counts as sorted by a constant, as one sorted by a literal does
([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). The module gets [HAR2109](../diagnostics/HAR2109.md), and what it gives is unknown. The forms are a closed list.

**Context.** The server looks at what a sort is by after it has worked constants out. `ORDER BY 1 + 1` is refused with 408, and no position: only a literal is one. A window's `ORDER BY`, a `WITHIN GROUP`'s and
`JSON_ARRAYAGG`'s are refused with 5308 or 5309. haruspex typed the modules, a percentile sorted by `NULLIF(70000, 4)` among them, though none can be created.

**What is a constant** (observed: `RefusedConstantObservationTests`, at levels 100, 130, 160 and 170, and in each place a sort may stand at every level from 100). Each has a type, `tinyint`, `smallint`, `int` or `bigint`, and a value or `NULL`:

| Form | Its type |
|---|---|
| a whole number that fits an `int`, `-2147483648` among them | `int` |
| `+`, `-`, `*`, `/`, `%`, `&`, `^` or a bar between two | the higher of the two |
| `~`, or a minus before one | its own; a minus before a `tinyint` gives a `smallint` |
| `CAST`, `TRY_CAST` or `CONVERT` of one, or of `NULL`, to one of the four types | that type |
| `NULLIF` of two | the first's, but of a literal the smallest type that holds it |
| `COALESCE` up to its first value that isn't `NULL` | the highest of its values' |
| `IIF` and `CASE` whose conditions, up to the one that holds, compare two | the highest of its results' |

- **A step whose own type doesn't hold its result is kept,** and the module is created: `2147483647 + 1 - 1`, or two of `tinyint` that add up to 300. So is a division by 0.
- **A sign before a product is worked out after it,** as the server reads `-a * b`. `-CAST(200 AS tinyint) * CAST(2 AS tinyint)` is created: 400 is no `tinyint`, though -400 is a `smallint`. A `~` before such a sign is
  worked out after the product too. Nothing is said of a sign inside a chain of products.
- **5308 is for an `int` from 1,** which could be a column's position. Any other constant gets 5309: `0`, a `NULL`, a `bigint`, and `NULLIF(300, 1)`, which is a `smallint`.
- **A choice may have a column or a variable in it,** where it isn't the one taken: `COALESCE(1, id)` is a constant. Its type still counts, so `COALESCE(1, b)` gets 5309 where `b` is a `bigint`.
- **The rest reads something:** `id * 0`, `@v + 1`, `(SELECT 1)` and a derived table's column that is a literal are created.

**Left out.** The server works these out too, and nothing is said of them (`What_else_the_server_works_out_is_refused_and_nothing_is_said_of_it`): most functions, a number with a fraction, joined strings, a string converted to a number,
`NULL` written in arithmetic, and a condition that isn't one comparison of two constants. A `SELECT DISTINCT` sorted by a step that is kept is refused for that (145), and nothing is said of it either.

**Alternatives.**

- *Take any expression that reads no column, variable or subquery.* The server keeps `ISNULL(1, 2)`, `CHOOSE(1, 1, 2)`, `UPPER('a')`, `RAND(1)` and `ISJSON('{}')`, so the warning would be untrue of them.
- *List the functions it works out.* `LEN` and `ABS` are among them. Nobody was seen to sort by one, and each needs its own arithmetic to choose between the two errors.

**In the code:** `WorkedConstant`, which `ClauseRefusals`, `ComparedRefusals` and the typer, for a percentile, ask beside `SortConstant`.
