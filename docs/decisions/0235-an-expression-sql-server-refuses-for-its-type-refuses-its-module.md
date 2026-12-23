# An expression SQL Server refuses for its type refuses its module

**Date:** 22 Dec 2026

**Decision.** Where a `CAST`, `CONVERT`, `TRY_CAST` or `TRY_CONVERT` is between types that don't convert (529), or a built-in function or an
aggregate is given an argument of a type it doesn't take (8116, 8117, 206 and others), SQL Server refuses the whole module when it is created, so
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
| `FIRST_VALUE`, `LAST_VALUE`, `LAG`, `LEAD` | the value | the `NULL` literal, which `IGNORE NULLS` lets it take |
| `JSON_MODIFY` | the value | `json` |
| `PERCENTILE_CONT`, `PERCENTILE_DISC` | the fraction | everything but numbers and strings |
| the percentiles | what they sort by | the `NULL` literal and, of `PERCENTILE_DISC`, what can't be compared |
| `TEXTPTR` | the only one | the `NULL` literal |
| `UNISTR` | the first | `char`, `varchar`, which it takes in a UTF-8 collation |

**Where it is looked for.** Wherever [decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) looks for an operator:
`CastRefusals` and `ArgumentRefusals` are two more `ICreateCheck`s. They take their place in the same order, where the expression ends, so what is inside it comes first
(observed: `RefusedExpressionObservationTests`, which compares whole modules of each kind with the server).

**Left out, and still typed.** Each of these is refused by the server and not checked, so the rest of its module is typed though it can't be created:

- a value whose type haruspex doesn't know exactly, which is not only a column of a type it doesn't model: an ODBC literal such as
  `{d '2020-01-01'}`, `CHOOSE`, `GREATEST`, `ISNULL` of a `NULL` literal, a method of `xml`, `CURRENT_DATE`, and a subquery with `FOR XML` or `FOR JSON`;
- a `geography`, `geometry` or `hierarchyid`, converted or converted to: types haruspex doesn't model
  ([HAR2007](../diagnostics/HAR2007.md)). The style of a `NULL` converted to one is checked, since no project can have another type of these names (219);
- a kind `ISJSON` doesn't have (155): only `VALUE`, `ARRAY`, `OBJECT` and `SCALAR` are its keywords, whatever columns there are;
- a `vector` converted to one of another number of dimensions (42204);
- a value converted to `sysname`, which haruspex doesn't read as `nvarchar(128)` there;
- arguments a function takes one by one and refuses together: a `rowversion` beside an `nvarchar` in `CONCAT`, `REPLACE` and others, or a binary
  value beside a `float` in `GREATEST`;
- a call with more than 12 arguments of a function that takes any number, and one with a clause that wasn't observed, such as `RETURNING`;
- what a function refuses for something other than one argument's type: the separator of `STRING_AGG`, the precision of
  `DATETIME2FROMPARTS`, or a constant a percentile sorts by (8733, 10760, 5309 and others);
- the arguments of `GROUPING`, `GROUPING_ID`, `NTILE`, `$PARTITION` and `IDENTITY`;
- a constant the server works out when it creates the module and can't convert: `CAST('a' AS int)` (245), `ABS('a')` (8114),
  `CAST('' AS uniqueidentifier)` (8169) or `LOG('')` (3623);
- a derived table's column of nothing but `NULL`, which the server takes as the literal and haruspex has no type for: `SUM` of one is refused (8117);
- a value of a type that can't be compared, in a `DISTINCT`, `ORDER BY`, `GROUP BY`, `PARTITION BY`, `UNION`, `INTERSECT` or `EXCEPT` (305, 306, 421, 5335 and others).

**Alternatives.**

- *Say it where the cast is typed.* The typer already finds the cast unknown there, but by its own types, which are upper bounds in places,
  and only for the casts it reaches. A refusal needs the type the server gives the value, wherever it stands.
- *Work out an argument's types from what the function gives.* The typer has a rule for each function, but of the types it models, and a call it
  leaves unknown isn't one the server refuses: it takes `FORMAT(1, 'N', NULL)` and `DATETRUNC(day, '2020-01-01')`. Only the server's answer tells the two apart.
- *Report an argument that is refused whatever the others are.* An unknown argument may be refused too, with an error the server gives first, so the
  warning would name the wrong one.
