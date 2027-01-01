# What each construct gives in the IR

What the IR holds for each construct, in the format's terms: which null reasons, facets, unknown reasons and node kinds
SQL Server's constructs give. The format itself, and what each of those means, is specified in
[the IR's README](../src/Haruspex.Ir/README.md); the rules in
[the inference reference](../src/Haruspex.SqlServer.Inference/README.md) say why each is sound.

## Null reasons and the constructs that give them

The IR names each reason a value can be null for the reason, not the construct
([decision 0025](decisions/0025-null-reasons-in-neutral-terms.md)); `at` points at the construct. These are the
constructs this front end gives each reason for:

| Reason | SQL Server constructs |
|---|---|
| `nullable-column` | a column declared nullable (or not declared `NOT NULL`), read directly or through a view, CTE, temporary table or table-valued function; `RANK` of `CONTAINSTABLE` and `FREETEXTTABLE`, which the server declares nullable |
| `unmatched-row` | the optional side of a `LEFT`, `RIGHT` or `FULL OUTER JOIN` |
| `unmatched-lateral-row` | the right side of an `OUTER APPLY` whose query may return no row |
| `empty-subquery` | a scalar subquery, NULL when it returns no rows; a `FOR JSON` subquery over no rows |
| `all-fields-null` | a nested object `FOR JSON PATH` builds from dotted aliases, left out when every value in it is null |
| `empty-aggregate` | an aggregate without `GROUP BY`, NULL over no rows: `MIN`, `MAX`, `SUM`, `AVG`, `PRODUCT`, the statistical aggregates, the approximate percentiles, `STRING_AGG`, `json_arrayagg` and `json_objectagg`; a `PIVOT`'s column but `COUNT`'s, NULL where its group has no matching row |
| `function-result` | a scalar user function typed from its declared return type; what `EXEC @r = …` assigns where the call isn't known to run a procedure, since it may run such a function |
| `parameter` | a function's or procedure's parameter, which a caller may pass as NULL, until a guard proves it ("Guards") |
| `null-input` | a call of a function declared `WITH RETURNS NULL ON NULL INPUT` with an argument that may be null |
| `no-rows` | a top-level `FOR JSON` result over no rows, which returns no row at all |
| `not-run` | a result inside a branch, or after a `RETURN` that may be taken; a result set a call declares that the server may refuse |
| `variable` | a variable until a value never null is assigned on every path, or a guard proves it ("Guards") |
| `count-overflow` | `COUNT` (an `int`) under a caller's `ANSI_WARNINGS` and `ARITHABORT` off; never when either is declared on |
| `arithmetic-overflow` | arithmetic, `SUM`, `AVG`, `PRODUCT`, numeric functions and conversions that can overflow or divide by zero, under the same session options |
| `precision-loss` | a decimal rounded to fewer places by a conversion (`OPENJSON … WITH`'s too), an assignment, a common type, arithmetic whose scale is cut, `AVG` or `PRODUCT`, under a caller's `NUMERIC_ROUNDABORT` on with `ANSI_WARNINGS` and `ARITHABORT` off, and under `TRY_CAST` with `NUMERIC_ROUNDABORT` on |
| `failed-conversion` | `TRY_CAST`, `TRY_CONVERT` and `TRY_PARSE` |
| `subtotal-row` | a grouped column or expression of a query with `ROLLUP`, `CUBE` or `GROUPING SETS` |
| `missing-for-action` | a column of a `MERGE`'s `OUTPUT` that some of its actions don't set |
| `no-branch-matched` | `CASE` without `ELSE` |
| `null-literal` | a `NULL` literal, bare, converted, or a result of `CASE`, `IIF` or `CHOOSE`; a JSON `null` in a JSON literal |
| `out-of-range` | `CHOOSE` with an index that may be out of range; a string function given a code, position, count or length it can't use (`CHAR`, `ASCII`, `STUFF`, `QUOTENAME`, …); `PARSENAME` given a part the name doesn't have, `DB_NAME` an id of no database the caller can see; `REGEXP_SUBSTR` given an occurrence or group past the matches |
| `read-twice` | `COALESCE` whose argument holding a subquery or a call is read a second time; an inline function's parameter that the function tests, given such an argument |
| `null-when-equal` | `NULLIF` |
| `json-null-or-absent` | a column `OPENJSON` reads, `JSON_VALUE` |
| `empty-frame` | an aggregate, `FIRST_VALUE` or `LAST_VALUE` over a `ROWS` frame that may leave out the current row |
| `window-edge` | `LAG` and `LEAD` without a default |
| `domain-error` | `SQRT`, `LOG`, `LOG10` and `POWER` given a value outside their domain, under the session options the inference reference gives |
| `too-few-values` | `STDEV` and `VAR` over fewer than two values |
| `unknown` | a value of unknown type |
| `declared` | a value the config file declares may be null, in declared results |
| `null-accepted` | a procedure's input parameter the body tests for NULL, where a NULL argument may still not fail the call ("Parameters a guard refuses NULL") |
| `key-unusable` | an encryption, decryption or signature with a key that may not be open in the session, or not the key, passphrase, password or authenticator the bytes need ("Cryptographic functions") |
| `proposed-row` | a column of `inserted` in an `OUTPUT … INTO` whose write an `INSTEAD OF` trigger runs in place of |

## Facets from types and constraints

The SQL Server front end derives them from types (`tinyint`'s range, `decimal(p, s)`'s digits and range,
`money`'s, string lengths and, from the collation, their encoding), alias types (`CREATE TYPE … FROM`, and
`sysname`), and CHECK constraints on one column: `IN`, `=` and OR-ed equalities give a set; `BETWEEN` and
comparisons combined by AND give bounds; `len(col) > n` and `col <> ''` give a minimum length. Anything else is
ignored, which is always safe. `Haruspex.SqlServer.Semantics` (`CheckReader`) says why each form is sound.

Only a **trusted** constraint is read. One disabled by `ALTER TABLE … NOCHECK CONSTRAINT` checks no row, and one
added `WITH NOCHECK` never checked the rows already there, so neither guarantees anything; they are ignored, as is
`NOT FOR REPLICATION`. A NOCHECK counts wherever it is in a script, under IF or in a procedure body
(the bulk-load pattern) included, and when its table has no schema it may mean a table of that name in any schema;
when it names a constraint the table doesn't declare, it may mean an unnamed one by its generated name. A disabled
constraint counts again only when `WITH CHECK CHECK CONSTRAINT`, which validates every row, follows it in the same
script as a statement of its own, naming the table with its schema (across scripts the order isn't known, and inside
a body it may not run), and nothing the script runs may undo it: a procedure or a trigger of the project that leaves a transaction
open or rolls one back ([decision 0217](decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)).

**Why a bound or a set isn't there.** No message reports a constraint that is turned off, or a validation that doesn't count, and none reports a SQLCMD variable that
nothing sets in a folder's script: a facet it would have given is only absent. Look in the scripts for `NOCHECK`, `BULK INSERT` and
`IGNORE_CONSTRAINTS`, in strings too. A statement whose table is written `[$(Schema)].stock` counts for every table called `stock`; write
the schema, or set the variable with `:setvar` in the script, and it counts for that one alone. A table altered so gives
[HAR2006](diagnostics/HAR2006.md) or [HAR2003](diagnostics/HAR2003.md) at each read, and in a deployment script the variable is
[HAR1021](diagnostics/HAR1021.md).

**The facts are about the project, not about a live database.** They hold for a database deployed from the project
and not changed since. A database can drift from its project, for example through a constraint disabled by hand on
the server, a column altered outside a deployment, rows written while a constraint was off, or a NOCHECK run from
dynamic SQL built at run time (`EXEC` of a variable), whose text isn't visible. Static analysis can't see any of that. Dynamic SQL
written as literals is read as the statements it runs, in a body, a query file or a deployment script with its names the caller's
(`LiteralDynamicSql`; observed: `An_exec_or_dynamic_sql_in_a_procedure_follows_the_caller`), and DDL built at run time is assumed
to keep the definitions true ([decision 0217](decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)). Comparing a deployed database with its project is a job for a schema-compare or a later haruspex check,
not for these facts.

- **Where facts come from** (`from`): `{ "engine": "$action" }` for a `MERGE`'s `$action` (0.9) and `{ "engine": "OPENJSON type" }`
  for `OPENJSON`'s `type` (0.13), and `{ "engine": "ASCII" }`, `"ISDATE"` and `"ISJSON"` for the range each gives; `{ "expression": "<location>" }` for the literals a `CASE`, `IIF` or `CHOOSE` gives (0.12) or
  a set operation's queries give (0.13).
- **A length's encoding** is left out when the collation is unknown: none declared, since a folder of scripts doesn't record
  the database's default.
- **A `padded` value set** is what a binary collation gives: it compares exactly but, like every comparison in SQL Server,
  ignores trailing spaces. String items of a `CHECK`'s set never end in a space: SQL Server pads the shorter side before
  comparing, so `'a'` passes `IN ('a ')`, and the front end removes an item's trailing spaces. On a `NOT NULL` `char(n)` or `nchar(n)` column each
  value has one form, so the set is `exact` and each item has its padding, counted as the column counts its length. Those of an `expression`'s set
  (0.12) are the values written, trailing spaces and all.

## Results, presence and JSON

How SQL Server's results meet the format's rules for results, presence and JSON text ("Results" and "Decisions" in the IR's
README):

- **Dates, times and identifiers are kinds, not strings.** Inside JSON they arrive as strings in a known
  format, and in a rowset as the driver's native values, so an emitter can only validate them if it knows
  which kind each one is: `date` (no time, no zone), `time` (no date, no zone), `datetime` with `local` (no
  offset: `datetime`, `datetime2`, `smalldatetime`) or `offset` (`datetimeoffset`), and `uuid` (8-4-4-4-12
  hex, not necessarily an RFC 9562 UUID). JSON *text* in a column (`json-text`) is unaffected: it is a
  string to parse.
- **A rowset under the name of `FOR JSON` or `FOR XML` output is unknown.** SQL Server names the one column of top-level
  `FOR JSON` output `JSON_F52E2B61-18A1-11d1-B105-00805F49916B` (`XML_…` for `FOR XML`), and the mssql driver takes any result
  set whose one column has that name, matching case, for that output: it joins the rows into one, in either mode, and with
  `parseJSON` parses a JSON one (`A_rowset_whose_one_column_is_named_as_for_json_output_is_joined_into_one_row_in_either_mode`,
  `So_is_one_named_as_for_xml_output`, `The_name_must_match_with_its_case`). So a rowset whose one column is given the name,
  from a `SELECT` or an `OUTPUT`, doesn't arrive as rows: it is `unsupported-query`, saying why
  (`A_rowset_whose_one_column_the_driver_takes_for_for_json_or_for_xml_output_is_unknown`).
- **A result can be absent.** A top-level `FOR JSON` query that matches no rows returns a result set with no
  row in it, not `[]`, `{}` or a NULL (observed, with and without `WITHOUT_ARRAY_WRAPPER` and
  `INCLUDE_NULL_VALUES`), so a JSON result has `mayBeAbsent: true` with the reason `no-rows`. A rowset is always
  present (with no rows, it is an empty result set). **Reader convention:** a reader that finds no row for
  a JSON result that may be absent yields `null`, whatever its type, as the mssql driver does
  ([decision 0048](decisions/0048-an-absent-json-result-reads-as-null.md)). Emitters rely on it: a JSON
  result that may be absent is nullable.
- **A result can be missing.** A result returned inside a branch, or after a `RETURN` that may be taken, may not run,
  and then its result set is not there at all, not empty; a result after it arrives in its place (observed). Results
  are listed by position: `results[k]` is everything a successful path can return k-th, a `union` of the whole results when
  paths differ (a rowset is then a union of arrays: every row of one result set comes from one statement). A position some path does not reach
  has `not-run` in `missingBecause`, at each statement that can return it there, and so does every position after it:
  the result sets a client receives are always the first ones listed. **Reader convention:** a reader pads the
  missing ones as it reads an absent one, `[]` for a rowset and `null` for a JSON result, as for a JSON result with no row.
- **The IR describes calls that succeed.** A path that ends in an error the caller sees (`THROW`, `RAISERROR` of
  severity 11 or more, observed to fail the call even where the procedure goes on) describes no call that returns,
  and is left out: `IF @x IS NULL THROW …` is a guard, after which the results always run.
- **A result says how many rows it returns** (`cardinality`): `one`, `at-most-one` or `many`, counting a rowset's
  rows, or a `FOR JSON` result's objects (its array's items, the items of the array under its key with `ROOT`, or its one
  object without the array wrapper). It is how many
  the query returns when it runs; whether the result set may be missing is `missingBecause`. `one` is an aggregate query
  without `GROUP BY` or `HAVING`, or a query with no `FROM` and no filter; `at-most-one` adds `TOP (1)`, `FETCH NEXT 1`, and
  a filter that fixes every column of a primary key or unique constraint with `=` in the key's own type (or `IS NULL`: a
  key holds one NULL at most), and a read of a body's own temporary table or table variable that one statement filled with one row at most
  ([decision 0262](decisions/0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md)); `many` claims nothing. A generated client can return one row, or a row or null, rather
  than a list. Emitters bound an array result by it: a rowset that may be missing reads as `[]`, so only from above, and a
  `FOR JSON` array, which reads as `null` when there is no row, from one item up. A `FOR JSON` query that always returns exactly one row is never absent (observed).
- **`WITHOUT_ARRAY_WRAPPER` is claimed as one object** even where the query is not proved to return at most one row
  (`cardinality` is `many`). The claim is accepted because a caller that parses it cannot be silently wrong: several rows produce
  `{...},{...}`, which is not valid JSON, so parsing fails loudly before any schema is applied. `json_query` and `OPENJSON` read the
  first object and drop the rest, so the query is warned of
  ([HAR2111](diagnostics/HAR2111.md), [decision 0240](decisions/0240-json-without-its-array-wrapper-is-claimed-as-one-object.md)). Where `cardinality` is
  `one` or `at-most-one`, it is proved and the caveat does not apply.
- **Filters refine.** A column is non-null where a `WHERE`, an inner join's `ON` or a `HAVING` keeps only rows in which
  it cannot be null, by three-valued logic (`@x IS NULL OR c = @x` does not narrow `c`); an outer join's optional side
  is not null-extended where a filter proves its row matched; an aggregate query's scalar subquery is never empty;
  `COUNT_BIG` is never null, and `COUNT` only for `count-overflow`. The rules, each observed, are in
  the inference reference, "Refinement". A `FOR JSON` subquery that is not null has at least one item,
  since over no rows it is NULL, not `[]`.
- **Changes after a definition withdraw claims.** A table altered (other than by adding or checking
  constraints) or dropped after its `CREATE TABLE` becomes unknown (`redefined`), as does what a procedure, function or view
  altered or dropped by another script than its definition returns, because haruspex doesn't apply the change, and which
  script runs first isn't known. Within one script, the definition that stands is read. A CLR procedure's results are unknown (`external-code`).
- **Live JSON versus JSON text.** A `FOR JSON` subquery with its array wrapper, a JSON constructor, `json_query`
  over any JSON, and a value of the native `json` type nest as JSON, in `FOR JSON` and in the constructors, also
  through a scalar subquery. Any other string is escaped as text, even one holding JSON: a `FOR JSON` subquery
  `WITHOUT_ARRAY_WRAPPER` nests as a string (`{"a":"{\"x\":1}"}`, so `json-text`) until `json_query` makes it JSON
  again, and JSON passed through a variable is text too (all observed). Once JSON is returned as a column it is a string holding JSON (`json-text`), which the
  consumer must parse; a `json` column and a `json` parameter are `json-text` too, unless the project has
  a type of its own called `json` ([decision 0297](decisions/0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md)), when what is written `json` is unknown. A `json` value inside JSON is
  live but of unknown shape (`json-shape-unknown`): its shape is in the data.
- **A nested object that may be absent.** `FOR JSON PATH` builds nested objects from dotted aliases. Without
  `INCLUDE_NULL_VALUES` an object whose values are all null is left out, so it is `omitted-when-null` with the
  reason `all-fields-null` when every field in it can be null. With `INCLUDE_NULL_VALUES` it is always
  written, its keys null, however deeply nested: `{"a":{"b":{"y":null}}}`. Both observed (see "Scalars in JSON").
  An object's keys come from adjacent columns; a key reused after another column, or both a value and an object, is refused
  (13601), so it is `duplicate-column`. Keys are compared exactly, whatever the collation: `a` and `A`, or `b.x` and `B.x`,
  are two keys, two objects (`For_json_keys_that_differ_only_in_case_are_two_keys`).

## Scalars in JSON

What each kind claims about a JSON value, which the differential tests' validator checks:

| Kind | JSON value |
|---|---|
| `string` | a string, within its length facets (counted in their unit) and `values` |
| `number` | a number; with `uint8`, `int16`, `int32` or `int64`, an integer in that range (read exactly, not as a double); within its `min`, `max`, `digits` and `values` (compared exactly) |
| `boolean` | `true` or `false` |
| `date` | `"YYYY-MM-DD"` |
| `time` | `"hh:mm:ss"`, optionally with a fraction of a second |
| `datetime`, `local` | `"YYYY-MM-DDThh:mm:ss"`, optionally with a fraction, never an offset |
| `datetime`, `offset` | the same followed by `Z` or `+hh:mm`/`-hh:mm` |
| `uuid` | `"xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"` in hex digits |
| `bytes` | base64 text, padded with `=`, as long as its bytes take within its length facet: four characters for every three bytes or part of three |

The IR does not claim a precision. SQL Server's exact output was observed on SQL Server 2025 (RTM-CU10) and
is kept as tests in `tests/Haruspex.DifferentialTests/ForJsonObservationTests.cs`:

- A fraction of a second has exactly the type's scale in digits (`time(3)` gives `.100`, `datetime2(7)`
  `.1000000`, `datetime` three), and is **left out entirely when it is zero**: `datetime2(7)` can give
  `"2026-03-04T05:06:07"`. So a fraction may be absent whatever the scale; scale 0 never has one.
- `smalldatetime` always has `:00` seconds and no fraction.
- `datetimeoffset` writes a zero offset as **`Z`**, any other as `+hh:mm` or `-hh:mm`.
- `uniqueidentifier` is written in upper case.
- `decimal`, `numeric`, `money` and `smallmoney` keep their scale (`12.50`, `12.5000`); `bigint` is written in
  full, beyond 2^53; `float` and `real` in exponent form (`1.000000000000000e+000`). All are JSON numbers.
- `char(n)` and `nchar(n)` arrive padded with spaces to `n`: UTF-16 code units for `nchar`, bytes for `char`, so
  in a UTF-8 collation `char(3)` holding `é` arrives as `"é "` (kept as a test in `CheckConstraintObservationTests`). A nullable
  `char(n)` column of a table created while `ANSI_PADDING` is off is the exception: its values arrive with their trailing
  spaces cut (`A_nullable_char_column_created_with_ansi_padding_off_cuts_trailing_spaces_but_nchar_and_not_null_pad`), so it is
  at most n, as a nullable `binary(n)` column is ("Binary values"). A computed value is n long only where something padded it: a `binary(n)`
  or `nchar(n)` that `OPENJSON … WITH` reads, or that a parameter holds, is at most n ([decision 0285](decisions/0285-an-exact-length-is-a-fact-of-the-value.md)).
- A binary value is base64 text of the standard alphabet, padded, on one line, `""` for no bytes, whatever its length
  (`For_json_writes_a_binary_value_as_padded_base64_on_one_line`, in `BinaryObservationTests`).

## JSON constructors

What each constructor gives, every rule observed on SQL Server 2025 RTM-CU10 and kept as a test in
`tests/Haruspex.DifferentialTests/JsonConstructorObservationTests.cs`:

| Constructor | Default null option | IR |
|---|---|---|
| `json_object('k': v, …)` | `NULL ON NULL`: a null value's key is kept, with null | an object; each field's presence is `always`, or `omitted-when-null` under `ABSENT ON NULL`. Never null. Keys must be literals: a key that is an expression makes the keys data (`unsupported-expression`), and a repeated key is written twice (`duplicate-column`). Keys differing in case are two keys |
| `json_array(v, …)` | `ABSENT ON NULL`: a null element is dropped and the rest close up | under `NULL ON NULL`, or when no element can be null, a tuple; otherwise an array of the elements' types (a union when they differ) with `minItems` the elements never null and `maxItems` all of them. Never null |
| `json_arrayagg(v [ORDER BY …])` | `ABSENT ON NULL` | an array of v; items nullable only under `NULL ON NULL`; `minItems` 1 when no item can be dropped |
| `json_objectagg(k: v)` | `NULL ON NULL` | a record of v; values nullable only under `NULL ON NULL`. Every key is a string, whatever k's type; a repeated key is written each time |

- **The aggregates over no rows are `NULL`**, not `[]` or `{}`, so without `GROUP BY` they are nullable with the reason
  `empty-aggregate`. Under `GROUP BY` (with `ROLLUP` and `GROUP BY ()` too) no rows give no groups at all, so there
  they are never null. A correlated subquery around one without `GROUP BY` always has its one row, so it adds nothing
  (0.8; it added `empty-subquery` before); with `GROUP BY` it adds `empty-subquery`.
- **Scalars are written as `FOR JSON` writes them** ("Scalars in JSON" below holds for the constructors too): the
  same strings for `date`, `time(n)`, `datetime2(n)`, `datetimeoffset(n)`, `datetime`, `smalldatetime` and
  `uniqueidentifier`, `true`/`false` for `bit`, decimals and money with their scale, `bigint` in full, `char(n)`
  padded. A value keeps its facets while it passes through unchanged.
- A constructor is of the SQL type `json`, not `nvarchar(max)`, where it says `RETURNING json` or any value given to it is of that type.
  That changes nothing of what is written, but it does change how a choice over the constructor nests
  ("Expressions, table-valued functions and read-uncommitted", below).
- **Availability:** `json_object` and `json_array` exist from SQL Server 2022, `json_arrayagg`, `json_objectagg` and
  the `json` type from SQL Server 2025 and Azure SQL. Since haruspex does not yet know the target's version, it types
  them whatever the target; a procedure using one the target lacks fails when it is created.

## Scalar functions

A call of a scalar user function is typed from the function. Observed on SQL Server 2025 RTM-CU10 and kept as tests
in `tests/Haruspex.DifferentialTests/JsonFunctionObservationTests.cs`:

- **A function returning JSON** (`nvarchar(max)` or `json`) whose body is `RETURN (SELECT … FOR JSON …)`,
  `RETURN json_object(…)` (any constructor, or `json_query`), or a variable assigned one of them and returned, carries
  that JSON's shape. A plain call returning `nvarchar(max)` is text, escaped wherever it nests (`{"x":"[{\"id\":2}]"}`):
  `json-text` with the shape as `content`. `json_query(f(…))` embeds it as JSON, and so does a call of a function
  returning `json`, without `json_query`.
- **Its nullability is the body's.** FOR JSON over no rows returns NULL from the function (so a FOR JSON PATH key
  holding it is left out: `omitted-when-null`, `empty-subquery`); a constructor never returns NULL.
- **Parameters** inside the body are nullable (`parameter`), since the shape is the same for every call, and keep their
  type's facets: an argument is converted to the parameter's type (a string cut short, a decimal rounded). With
  `RETURNS NULL ON NULL INPUT` they are non-null, because a null argument makes the call NULL without running the
  body; such a call is nullable (`null-input`) when an argument may be null.
- **Any other function** gives its declared return type, nullable (`function-result`): a scalar function may return
  NULL from any body. That includes a JSON body returned as a type shorter than `nvarchar(max)` (observed:
  `nvarchar(10)` cuts the text to `[{"id":1,"`), and any body with control flow. A T-SQL body's value is converted to that
  type as a variable's is (cut short, rounded, padded; an overflow is an error, or NULL with `ANSI_WARNINGS` and
  `ARITHABORT` off), so the type keeps its length, digits and range (`A_scalar_functions_value_is_converted_to_its_declared_return_type`),
  but a `binary(n)` or `nchar(n)` is at most n, since a short value of that type isn't padded.
  A CLR function's keeps them too (the inference reference, "CLR functions").
- **A function that calls itself**, directly or through others, gives a recursive type named after it
  (`<Function>Node`): its object, or the object items of its array. It is found as a least fixed point, starting from
  no information and reading every body again until nothing changes, at most 4 steps per function in the cycle plus 4.
  A cycle that reaches no fixed point by then, or a function every return of which calls itself again, is unknown
  (`unresolved-recursion`). `Haruspex.SqlServer.Inference/FunctionSummaries.cs` says why the method is sound.
- A function altered or dropped by another script than its definition is unknown (`redefined`), as a procedure is; a function not in the project, or a
  table-valued one called as a scalar, is unknown (`unsupported-expression`).

## Statement flow

A procedure's statements are read in order, through temporary tables (`#t`), table variables (`@t`),
variables, `IF`, `WHILE`, `TRY … CATCH` and CTEs, recursive ones included. What each gives, and why each join is
sound, is in the inference reference; the engine rules are observed and kept as tests in
`tests/Haruspex.DifferentialTests/StatementFlowObservationTests.cs`. What it means for the IR:

- A value that passes unchanged through a temporary table or a CTE keeps its facets and its origins: `nullable-column`
  still names the base column, and a facet's `from` still names the base table's CHECK. A temporary table's or table
  variable's own CHECK is named by its table: `{ "check": "#totals.ck_amount" }`, and its nullable columns as
  `#totals.amount`.
- A variable has its declared type, with the type's facets, and is nullable (`variable`) until a value that is never
  null is assigned on every path. A procedure's parameter read in its body is nullable (`parameter`). Either is never null
  where a guard proves it, until it is assigned again (the inference reference, "Guards").
- A `#t` the procedure does not create on every path before it reads it is the caller's, if any: unknown,
  `caller-temp-table`. Results that cannot be lined up by position are unknown, `varying-results`.

## Calls and declared results

A procedure's `EXEC` of another of the project is followed: the callee's result sets are its caller's at that
point, as if its statements were there, so they carry the callee's locations (a `not-run` or `no-rows` reason, an unknown's
`at`). What the engine does across a call is in the inference reference ("Calls"). For the IR:

- Calls whose results the project cannot show give the unknown reasons `dynamic-sql`, `procedure-variable`,
  `system-procedure`, `missing-procedure` and `ambiguous-procedure` (and `external-code` for a CLR procedure, as before).
- **Declared results.** The config file can declare a procedure's results where they can't be inferred. A selected
  procedure's own declared results are its `results`, with an override `{ "object", "path": "results", "setting":
  "results", "why" }`; a caller whose results include a declared callee's lists the same override with `"via"`, the
  callee's name. So every result that rests on a person's word, not the database's, is listed.
- Inside declared results, a value that may be null, or a key that may be left out, or a result that may be absent, has the
  reason `declared`, at the procedure declared. A declared scalar has no SQL type, so it has no `sql`: that key is the
  database's type, which other dialects and backends read, and a JSON Schema type is not one.

## Writes, triggers and cursors

Statements that write tables are read; the engine rules, each observed, are in the inference reference ("DML", "Triggers", "Cursors"). For
the IR:

- A write returns no result set, on any table, unless it has an `OUTPUT` without `INTO`, which is a rowset result of
  `cardinality` `many`, always there (with no rows when nothing was written).
- In a `MERGE`'s `OUTPUT`, `$action` is a string whose `values` are the actions the statement has, `match` `exact`, from
  `{ "engine": "$action" }`; a column with no value for some of its actions (`deleted` for rows inserted, `inserted` for
  rows deleted, the source's for rows not matched by the source) has the null rule `missing-for-action`, at the statement.
- A write or a DDL statement that fires a trigger that may return result sets makes the results unknown,
  `trigger-results`, its detail naming the trigger and the statement in it.
- `FETCH` without `INTO` makes the results unknown, `hidden-column`: its row carries `ROWSTAT`, a column the server marks
  hidden, which some drivers list and others leave out, so the row's keys depend on the client.
- A declared column of a temporary table or table variable the body writes is read with what was stored ("What a declared
  column stores"): its null reasons are those of the values written (`null-literal` for a NULL written, `nullable-column` at
  the column for one an insert leaves out), and a value set's source is that of the value written, `expression` at a literal.
  No new rule or source: the facts are those of the values, carried through the table.

## APPLY and views

`CROSS APPLY`, `OUTER APPLY`, `VALUES` lists, `PIVOT`, `UNPIVOT` and views of the project are read; the engine rules, each observed,
are in the inference reference ("APPLY", "PIVOT and UNPIVOT", "Views"). For the IR:

- A column from the right side of an `OUTER APPLY` has the null rule `unmatched-lateral-row`, at the right side, unless the
  applied query always returns a row (an aggregate without `GROUP BY`, a query without `FROM`, a `VALUES` list) or a filter
  proves the row matched. It is the lateral counterpart of `unmatched-row`, kept apart because the fix differs: an applied
  query that always returns a row removes it.
- A view's columns carry their reasons from its definition: a `nullable-column` names the base table's column, an
  `unmatched-row` or `unmatched-lateral-row` inside the view points into the view's file.
- A `PIVOT`'s `IN` column has `empty-aggregate` at its aggregate, but for `COUNT` and `COUNT_BIG`, which are 0 where no row
  matches. An `UNPIVOT`'s value column has no null rule, but for `computed-again` and the reasons beside it where a listed column may be computed again, and its name column carries its `IN` columns' names as a value set
  from the engine.

## Expressions, table-valued functions and read-uncommitted

The common expressions, table-valued functions as table sources, and visible read-uncommitted are read; the engine
rules, each observed, are in the inference reference ("Expressions", "Table-valued functions",
"Cardinality"). For the IR:

- An expression's scalar has the SQL type SQL Server gives it (`decimal(38,2)` for `SUM` of a `decimal(10,2)`,
  `nvarchar(15)` for `CONCAT` of a `varchar(5)` and an `nvarchar(10)`), with that type's facets only: a column's `CHECK` set or
  bounds do not survive an expression, except a conversion to the column's own type or `ISNULL` of a value never null, which
  give the value unchanged. The differential tests compare each rowset column's `sql` with the server's own description.
- **`arithmetic-overflow`**: arithmetic, a `SUM`, or a conversion (`CAST`, `CONVERT`, an assignment, a function's argument,
  and a value converted to the type of a set operation's column, `COALESCE` or `CASE`)
  that can overflow its type, or a division that can divide by zero. By default that is an error, which fails the call; under
  a caller's `ANSI_WARNINGS` and `ARITHABORT` off it is NULL, and a procedure cannot prevent that, as for `count-overflow`. So
  `CONVERT(decimal(19,2), SUM(amount))` is nullable for it, and `COALESCE(SUM(amount), 0)` is not. A conversion that cannot
  overflow (to a wider type, a string long enough, a date into a string) does not have it.
- **`failed-conversion`**: `TRY_CAST`, `TRY_CONVERT` or `TRY_PARSE` of a value that may not convert, which is NULL rather than an error.
- `COALESCE` and `ISNULL` are never null when an argument is never null, except that `COALESCE` reads an argument with a
  subquery or a call twice, so one before the never-null argument keeps its reasons, and that `ISNULL` keeps `computed-again` where its first argument may be null and may be computed again, and that both can be null over a row an
  `INSTEAD OF` trigger took: `ISNULL` keeps `proposed-row` where its first argument has it, and `COALESCE` where an argument that
  has it holds an `ISNULL`. `CONCAT` and `CONCAT_WS` are never null.
  String `+` is null when an operand is, which holds whether or not the session concatenates NULL as empty.
- A table-valued function's columns carry their reasons from its body or its return table: a `nullable-column` names the base
  table's column, or `<function>.<column>` for a multi-statement function's declared table; an argument that may be null keeps
  its reasons through the body, and one not modelled is `parameter`. A result may be `at-most-one` through a function's key or
  its one row per call.
- A `NOLOCK` or `READUNCOMMITTED` hint, or `READ UNCOMMITTED` set in the procedure or a caller, removes the keys of what it
  reads, except a body's own temporary table or table variable, so a result once `at-most-one` by a key is `many`, and what a `CHECK` proves of it. A hint that has a table scanned, such as `INDEX(…)` or `HASH JOIN`, removes the keys alone, and so does a join, an `APPLY`, a subquery or a scalar function
  that looks a row up by a key it compares with a column, itself or in a view or a function it reads (HAR2112 says where). A `FOR JSON` subquery that does has no `maxItems` instead. An isolation level the outermost caller sets is not seen: the
  IR assumes it does not read uncommitted.
- `FOR SYSTEM_TIME`, in any form, `AS OF` included, removes the keys of what it reads, and leaves its columns their type, length and `NOT NULL` alone: a history
  row may be older than a `CHECK`, a key or a computed column's expression. Put `TOP (1)` in a lookup `AS OF` for `at-most-one`.

## CASE, IIF, CHOOSE, NULLIF and COALESCE over JSON

`CASE`, `IIF`, `CHOOSE` and `NULLIF`, and `COALESCE` and `ISNULL` over JSON, are read; the engine rules, each
observed, are in the inference reference ("CASE, IIF, CHOOSE and NULLIF", "COALESCE and ISNULL over JSON").
For the IR:

- A `CASE`, `IIF` or `CHOOSE` has the SQL type SQL Server gives it, with that type's facets. When every result other than
  `NULL` is a literal, it has a `values` facet of those literals, `match` `exact`, `from` `{ "expression": "<location>" }`.
  These are values the procedure writes, so they are exact, not compared under a collation, and a string item keeps its
  trailing spaces: `CASE … THEN 'a ' …` gives `"a "` (a literal is `varchar`, never padded). The inference reference's rule that string items
  never end in a space is about the sets a `CHECK` gives.
- New null rules: **`no-branch-matched`** (a `CASE` without `ELSE`, NULL when no `WHEN` holds), **`null-literal`** (a result that is the
  `NULL` literal, at it), **`out-of-range`** (a `CHOOSE` whose index may be below 1 or above its count, or a string function given an argument it can't use), **`null-when-equal`** (a
  `NULLIF`, NULL when its arguments are equal; otherwise it is its first argument with its facets).
- **`read-twice`**: a `COALESCE` whose argument holding a subquery or a call, before one never null, is read a second time
  after it was tested, and may then be NULL. It replaces the reasons that argument had: an argument tested NULL is passed
  over, so only its second read can make the `COALESCE` NULL. In 0.11 the argument's own reasons were given, which was
  sound but named the wrong cause. No seed can reach it, as for `arithmetic-overflow`. An inline function's parameter that the function tests has it too, beside its own
  reasons, where the caller gives it such an argument: SQL Server writes the argument out for each place the parameter is.
- A branch knows its condition: in `CASE WHEN x IS NULL THEN 0 ELSE x END` the `ELSE`'s `x` is never null, whatever made it
  nullable (a column, an outer join, a `ROLLUP`), so the `CASE` is not.
- **A choice of the type `json`** (a `CASE`, `IIF`, `COALESCE` or `UNION ALL` with any result of that SQL type) is JSON where it nests, of what
  its results hold, where each is JSON or NULL. Beside text that may not be JSON, or where a result only may be of the type, it is
  unknown (`unsupported-expression`), and a `CHOOSE` is too. The two points below are about JSON held as text.
- `COALESCE` over JSON is `json-text` wherever it nests, its `content` what the arguments hold (a fallback `'[]'` removes the
  array's `minItems`, `'{}'` adds the empty object as a variant of a `union`); `ISNULL` over JSON is JSON where it nests, with
  the same content, and never null with a literal fallback. A `CASE`, `IIF`, `CHOOSE` or `NULLIF` over live JSON is unknown
  (`unsupported-expression`): whether it nests as JSON depends on whether the server folds it. The exceptions: a `CASE` or `IIF`
  on a table's stored columns whose last result is NULL or a literal, and `NULLIF` over JSON text, are `json-text` ("What the
  server folds"); under `json_query` or assigned to a variable or column, and when every result is JSON text, `CASE`, `IIF` and
  `CHOOSE` hold the join of their results' JSON, and any literal that is a JSON document counts as JSON, not only `'[]'` and
  `'{}'` ("JSON built here, traced" below). A `UNION` over JSON with a query built from rows is `json-text` of every query's
  content joined; any other set operation over live JSON is unknown.

## Set operations, CROSS JOIN, FULL OUTER JOIN and OPENJSON

`UNION`, `UNION ALL`, `INTERSECT`, `EXCEPT` and parenthesised queries, `CROSS JOIN`, `FULL OUTER JOIN` and `OPENJSON` are read;
the engine rules, each observed, are in the inference reference ("Set operations", "CROSS JOIN and
FULL OUTER JOIN") and its [`OPENJSON`](../src/Haruspex.SqlServer.Inference/README.md#openjson). For the IR:

- A set operation's column is named by its first query and has the SQL type SQL Server gives it, the one of highest
  precedence over every query's. Its facets are those every query whose values come out shares when each is already of
  that type, and otherwise the type's ("Types combined by precedence" below); its `values` are the union of those queries' sets (a `CHECK`'s, or the literal a
  query gives, `from` `{ "expression": "<location>" }` as for `CASE`), each converted to the column's type, left out when any has
  none or they are of different `match`. `INTERSECT` and `EXCEPT` give the left side's values only.
- Its nullability: `UNION` and `UNION ALL` give every query's reasons (a `NULL` literal as `null-literal`), `INTERSECT` none
  when either side has none and otherwise the left side's, `EXCEPT` the left side's. An `INTERSECT` whose right side alone has none gives the left side's with `computed-again`, where that value may be computed again. Its `cardinality` is `many` for a
  `UNION`, at most the left side's for `EXCEPT` and the fewer side's for `INTERSECT`; no key passes through one.
- A `FULL OUTER JOIN` makes both sides' columns nullable with **`unmatched-row`**, at each side, removed by a `WHERE` that proves
  the side's row, as for a left join; such a query is `many`. A `RIGHT JOIN` makes its left side's columns nullable with
  `unmatched-row`, as a left join does its right side's. A `CROSS JOIN` reads both sides as they are; it is `one` when
  both sides are one row.
- New null rule **`json-null-or-absent`**: a column `OPENJSON` reads, NULL where the JSON holds `null` (under a `strict` path too) or,
  under a lax path, where nothing is there. `OPENJSON` without `WITH` gives `key` (`nvarchar(4000)`, never null), `value`
  (`nvarchar(max)`, `json-null-or-absent`) and `type` (`tinyint`, never null, `values` 0 to 5 `from` `{ "engine": "OPENJSON type" }`);
  with `WITH`, each column of its declared type with that type's facets and `json-null-or-absent`; an `AS JSON` column is JSON text
  in a rowset and unknown (`json-shape-unknown`) where it nests, since its shape is in the data.

## Built-in and window functions

Date and string functions, `STRING_AGG`, `JSON_VALUE`, window functions, arithmetic and precedence over `float`, `real`,
`money`, `smallmoney`, `datetime` and `smalldatetime`, the bare `NULL` and `GENERATE_SERIES` are read; the engine
rules, each observed, are in [built-in functions](built-in-functions.md) and the inference reference ("Window functions", "Expressions"). For the IR:

- Each has the SQL type SQL Server gives it, with that type's facets; `MIN`, `MAX`, `FIRST_VALUE`, `LAST_VALUE`,
  `PERCENTILE_DISC` and `LAG`/`LEAD` without a default give their argument's values and keep its facets. `DATENAME` has no
  `values`: the names depend on the session's language.
- New null rules: **`empty-frame`** (an aggregate, `FIRST_VALUE` or `LAST_VALUE` over a `ROWS` frame that may leave out the
  current row, NULL there over a column never null too) and **`window-edge`** (`LAG` or `LEAD` without a default, NULL past
  the partition's edge). `json-null-or-absent` also names a `JSON_VALUE`, always nullable; `null-literal` also names a bare `NULL` (an
  `int`) or a converted one; `arithmetic-overflow` also names arithmetic over `float`, `real`, `money`, `smallmoney`,
  `datetime` and `smalldatetime`, unary minus over `money`, and a `LAG`/`LEAD` default that may not fit.
- The date functions never have `arithmetic-overflow`: their overflows are errors under any session options. Ranking
  functions are never null; `COUNT` over a window keeps `count-overflow` as `COUNT` does.
- `GENERATE_SERIES` is a table source of one column, `value`, never null, of its arguments' type.
- `STRING_SPLIT` is a table source of `value`, never null, of its string's type, and `ordinal`, a `bigint` from 1, when asked
  for; unknown in a project whose compatibility level is known to be below 130.
- `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` are table sources of fixed columns, never null, with `match_id` and `ordinal`
  `bigint`s from 1 and `substring_matches` JSON of content not modelled; unknown in a project whose compatibility level is
  known to be below 170.

## Decimal arithmetic, `AVG` and the numeric functions

Decimal arithmetic in full (the cap at 38 digits, `%`, a `bit` beside a number), `AVG`, `STDEV`, `STDEVP`, `VAR`, `VARP`
(with and without `OVER`) and `ROUND`, `FLOOR`, `CEILING`, `ABS`, `SIGN`, `POWER`, `SQRT`, `SQUARE`, `LOG`, `LOG10`, `EXP` are
read; the engine rules, each observed, are in the inference reference ("Decimal arithmetic",
"`SUM`, `AVG` and the statistical aggregates", "Numeric functions"). For the IR:

- Each has the SQL type SQL Server gives it, with that type's facets (a decimal's digits and bounds, as for any decimal).
- `arithmetic-overflow` also names a decimal result capped at 38 digits whose integer digits may not fit, a division or modulo
  that may divide by zero, `AVG` (as `SUM`), a statistic over `float`, and `ROUND`, `FLOOR`, `CEILING`, `ABS`, `POWER`,
  `SQUARE` and `EXP` where they may overflow. A division or modulo by a number literal of at least 1 no longer has it, for
  any type, nor a decimal division by any literal other than 0 whose result fits.
- New null rules: **`domain-error`** (`SQRT`, `LOG`, `LOG10` or `POWER` given a value outside its domain: an invalid floating
  point operation, error 3623 by default and NULL under the caller's `ANSI_WARNINGS` and `ARITHABORT` off) and
  **`too-few-values`** (`STDEV` or `VAR`, NULL over fewer than two values, with `GROUP BY` and over a window too).
- In 0.18, **`precision-loss`**: decimal arithmetic whose scale is cut, a quotient below its threshold and `AVG` of a decimal,
  and every conversion that rounds (the inference reference, "Precision lost"). With nothing declared, a value 0.17 claimed never null for these
  is nullable.

## Types combined by precedence

A set operation's column, a `VALUES` list's, `COALESCE`, and `CASE`, `IIF` and `CHOOSE` over values of different types are
typed by one rule, data type precedence over every value, for every pair of the types the expressions model; the engine
rules, each observed, are in the inference reference ("Combining types"). For the IR:

- The column has the SQL type SQL Server gives it. Pairs it used to leave unknown (decimals past 38 digits, a string beside a
  number, a date or a `uniqueidentifier`, `bit` beside a number, the date and time types with each other, `float` beside a
  date) now have one.
- `arithmetic-overflow` also names a value converted to that type that may not fit it (`bigint` into `smallmoney`, `date` into
  `smalldatetime`, a string into a number), at the value's set operation query or at the `COALESCE` or `CASE`. Such a column
  used to be unknown.
- A `VALUES` list's column of rows of different types, unknown before, has the type a `UNION ALL` of its rows has, with
  the same facets, `values` and reasons to be null.
- A set operation's facets: a query whose values convert unchanged keeps its facets, any other brings the type's, and the
  column has the looser of each, so a range or a length covers every query. Its `values` are kept only when every query's set
  still holds converted.
- Types SQL Server refuses to combine (an operand type clash, 206) stay unknown (`unsupported-expression`), the detail naming
  both types. So does a column whose scale turns on whether the server folds an int expression to a constant (a `CASE` or
  `IIF` of int literals beside a decimal past 38 digits), the detail naming the expression.


## JSON built here, traced

JSON built in the project keeps its shape on the way to where it is read: through variables, table variables, temporary tables,
multi-statement functions' return tables, JSON literals, `COALESCE`, `CASE`, `IIF` and `ISNULL`, and into `OPENJSON` and
`JSON_VALUE`. The engine rules, each observed, are in the inference reference ("JSON built here, traced"). For
the IR:

- More values are `json-text` with `content`, and more `json_query` results are JSON of a known type, where they were unknown
  (`json-shape-unknown`) before. Where a place may also hold text that is not JSON built here, `json_query` over it is still
  `json-shape-unknown`, located at the write that made it so and naming it.
- A JSON literal's content is exact: an array is a `tuple` (`'[]'` the empty one), an object's keys are `always` present, a
  JSON `null` is `null-literal`, and a string's or number's `values` is the literal's own, with the fact source `expression`
  at the literal. Its scalars have no `sql` (they are JSON, not a SQL type), as 0.7 allows. JSON that may be either of two
  shapes that do not join is a `union`.
- `OPENJSON` and `JSON_VALUE` over such JSON can be never null, and keep the facets and `values` the JSON's own type proves.
  `OPENJSON`'s `key` and `type`, and `JSON_VALUE` of `true` or `false`, have `values` from the fact source `engine`, its ref
  naming the function.

No record, rule or reason was added, and every meaning stays as 0.15 describes it, so the version is unchanged: a 0.15 reader
reads these documents as they are.
