# An expression SQL Server refuses for its type refuses its module

**Date:** 22 Dec 2026

**Decision.** Where a `CAST`, `CONVERT`, `TRY_CAST` or `TRY_CONVERT` is between types that don't convert (529), or a built-in function or an
aggregate is given an argument of a type it doesn't take (8116, 8117, 206 and others), or values of a type that can't be compared are sorted, grouped, made
distinct or combined by a set operation (305, 421, 5335 and others), SQL Server refuses the whole module when it is created, so
nothing of the module is typed: what reads it is unknown, and it gets
[HAR2109](../diagnostics/HAR2109.md) where the refusal is sure, by the rule of
[decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md). It is refused only where it was observed to be and the
value's type is known exactly. Where it isn't, nothing is said.

**Context.** [Decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) and
[decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) did this for the operators and for the conversions the
server makes unasked. A procedure with `CAST(i AS date)` was still typed: the column was unknown, and the ones beside it were claims about a result set
nobody will see. So was one with `SUM(d)` of a `date`.

**What was observed.** Everything here was read from one build, SQL Server 2025 (17.0.5035.5), at every compatibility level from 100 to
170. `CastGridTests` puts each built-in type and the `NULL` literal through each form to every other, and compares what haruspex warns of
with the server at each of those levels. At a level outside them, nothing is said; with no level known, what every level refuses is.

- The five forms refuse the same pairs: `CAST`, `CONVERT` with and without a style, `TRY_CAST` and `TRY_CONVERT`. `TRY_CAST('zz' AS date)` is NULL when it runs, but
  `TRY_CAST(1 AS date)` is refused. At 100 there is no `TRY_CONVERT` (195), which is found first.
- They are the pairs `ConversionChart` refuses, and one more: a `max` string or binary value into `sql_variant`, which the chart, of types without
  lengths, can't say. `ImplicitConversion.KindOf` adds it for both kinds of conversion.
- A `NULL` literal converts to every type.
- `COLLATE` of anything but a string is refused for itself (447), before what takes the value, so its type counts as unknown.

**A function's arguments.** `ArgumentTypes` is a table of what each argument of each built-in function may be, with the error for what it may not.
It is data: what the server answered, written by a script. `ArgumentTypeGridTests` puts each type and the `NULL` literal in each
argument of a call of every function, at each of the eight levels, and compares every cell.

- The levels from 100 to 170 agree on every cell. What a level refuses whatever the argument is (`REGEXP_LIKE` below 170, a percentile at
  100) comes first.
- A length, precision or scale changes nothing, but `max` does. Where the value comes from (a column, a variable, a call) changes nothing but which of 257 and 260 a
  conversion gives, so the message names both.
- Of several refused arguments, a type the argument can't be (8116, 8117) comes first, wherever it stands; then the first the server can't convert.
  Every pair of types in every two arguments of a call was compared for it.
- An argument's own refusal comes before the call's. What a window holds comes before the function's arguments. `CONVERT`'s conversion comes
  before its style, and `CHOOSE`'s index before its values.

A call is refused only where the type of every argument that may be refused is known exactly. It is silent on these cells, where another argument's
type or the collation changes the answer:

| Function | Argument | Types |
|---|---|---|
| `CHARINDEX` | the first | `binary`, `varbinary` |
| `DATE_BUCKET` with an origin | the date | the date and time types but `date` |
| `EDIT_DISTANCE`, `EDIT_DISTANCE_SIMILARITY`, `JARO_WINKLER_DISTANCE`, `JARO_WINKLER_SIMILARITY` | the first | `nchar`, `nvarchar` |
| `GREATEST`, `LEAST` | any | `date`, `time`, `datetime2`, `datetimeoffset`, `uniqueidentifier` |
| `LAG`, `LEAD` with a default | the value and the default | `date`, `time`, `datetime2`, `datetimeoffset`, `uniqueidentifier`, `xml`, `json`, `text`, `ntext`, `image` and, of the default, `datetime`, `smalldatetime` and `sql_variant` |
| `FIRST_VALUE`, `LAST_VALUE`, `LAG`, `LEAD` with `IGNORE NULLS` | the value | the `NULL` literal, refused without the clause (8117) |
| `JSON_MODIFY` | the value | `json` |
| `PERCENTILE_CONT`, `PERCENTILE_DISC` | the fraction | everything but numbers and strings |
| the percentiles | what they sort by | the `NULL` literal |
| `TEXTPTR` | the only one | the `NULL` literal |
| `UNISTR` | the first | `char`, `varchar`, which it takes in a UTF-8 collation |

**Values compared without an operator.** `xml`, `json`, `vector`, `text`, `ntext`, `image`, `geography` and `geometry` can't be compared, and `ComparedRefusals` finds them where
the server compares values (observed: `ComparedTypeObservationTests`, each type in each place at each of the eight levels):

| Where | Error | When it is found |
|---|---|---|
| `ORDER BY`, `GROUP BY` | 305 (`xml`), 306 (`text`, `ntext`, `image`), 13636 (`json`), 42213 (`vector`), 249 (`geography`, `geometry`) | at each item, left to right |
| the `PARTITION BY` and `ORDER BY` of a window, and `WITHIN GROUP` | the same | after the function's arguments and their types |
| `DISTINCT` | 421 | after the rest of its query, its `ORDER BY` included |
| `UNION`, `INTERSECT`, `EXCEPT` | 5335 | after both queries; a `UNION`'s before the columns of the whole chain are converted to one type (206), and an `INTERSECT`'s or an `EXCEPT`'s after, so that one with a column of a type haruspex doesn't know is said to have either |

- `UNION ALL` compares nothing, and neither does a `COUNT` or an `IS NULL`. A named window is compared only where a function uses it, though what is
  written in it is bound either way, before the select list.
- A name or a position in an `ORDER BY` is the select list's column: `SELECT i AS x … ORDER BY x` sorts by `i`, whatever the source's `x` is.
- `EXISTS (SELECT DISTINCT * FROM t)` is created whatever `t` holds, but with `t.*` or a column named it is refused, and so is a `DISTINCT` in one query
  of a set operation there.
- `DISTINCT` and a set operation have one error for every type, so one column known to be of such a type is enough, whatever the others are.
- A `hierarchyid` can be compared. Beside one that a column takes its type from, `text` isn't compared but converted, which is refused first (206). An `xml` or a `json` beside one is refused as it is compared (5335).

**Where it is looked for.** Wherever [decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) looks for an operator:
`CastRefusals`, `ArgumentRefusals` and `ComparedRefusals` are three more `ICreateCheck`s. They take their place in the same order, where the expression ends, so what is inside it comes first
(observed: `RefusedExpressionObservationTests`, which compares whole modules of each kind with the server).

**Left out, and still typed.** Each of these is refused by the server and not checked, so the rest of its module is typed though it can't be created:

- a value whose type haruspex doesn't know exactly, which is not only a column of a type it doesn't model: an ODBC literal such as
  `{d '2020-01-01'}`, a `CHOOSE` but of a CLR type ([decision 0301](0301-a-value-of-a-clr-type-keeps-its-type.md)), `GREATEST`, a method of `xml`, `CURRENT_DATE`, and a subquery with `FOR XML` or `FOR JSON`;
- a `geography`, `geometry` or `hierarchyid` as an argument of a built-in function (8116, 8117, 6210), but as the index of a `CHOOSE` (206): `ArgumentTypes` has no cells for them. So a
  `MAX` or a `LEN` of a `geography` is typed. One converted, or converted to, is checked: no project can have another type of these names (219);
- a kind `ISJSON` doesn't have (155): only `VALUE`, `ARRAY`, `OBJECT` and `SCALAR` are its keywords, whatever columns there are;
- a `vector` converted to one of another number of dimensions (42204);
- a value converted to `sysname`, which haruspex doesn't read as `nvarchar(128)` there;
- arguments a function takes one by one and refuses together: a `rowversion` beside an `nvarchar` in `CONCAT`, `REPLACE` and others, or a binary
  value beside a `float` in `GREATEST`;
- a call with more than 12 arguments of a function that takes any number, and one with a clause that wasn't observed, such as `RETURNING`;
- what a function refuses for something other than one argument's type: the precision of `DATETIME2FROMPARTS`, or a string a
  percentile sorts by (10760, 402 and others);
- the arguments of `GROUPING`, `GROUPING_ID`, `$PARTITION` and `IDENTITY`;
- a derived table's column of nothing but `NULL`, which the server takes as the literal and haruspex has no type for: `SUM` of one is refused (8117);
- a name in an `ORDER BY` that two columns of the select list have (209).

**Named with another error.** In these the server refuses the module for something that isn't checked, and the warning names the type's error. The module is
refused either way (observed: `A_module_refused_for_more_than_a_type_is_warned_of_with_the_type_s_error`):

- a set operation of a type that can't be compared and one that doesn't convert to it or from it (206): for `UNION` with some
  pairs, such as a `vector` and an `int`, but not an `xml` and an `int`;
- an `EXCEPT` after an `INTERSECT` or an `EXCEPT` of a `geography` or a `geometry` (403), whatever the last query has, or of a `text` where the last has an `xml` or a type of the CLR (402);
- an aggregate over a subquery or another aggregate (130) or over a window function (4109), and a window function outside a select list and an `ORDER BY` (4108).

**Alternatives.**

- *Say it where the cast is typed.* The typer already finds the cast unknown there, but by its own types, which are upper bounds in places,
  and only for the casts it reaches. A refusal needs the type the server gives the value, wherever it stands.
- *Work out an argument's types from what the function gives.* The typer has a rule for each function, but of the types it models, and a call it
  leaves unknown isn't one the server refuses: it takes `FORMAT(1, 'N', NULL)` and `DATETRUNC(day, '2020-01-01')`. Only the server's answer tells the two apart.
- *Report an argument that is refused whatever the others are.* An unknown argument may be refused too, with an error the server gives first, so the
  warning would name the wrong one.
