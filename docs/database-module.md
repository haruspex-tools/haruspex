# The database module

What `"emit": ["zod", "mssql"]` writes, and how an application uses it: calling a procedure, what a call returns, how its
parameters are checked, how it fails, where it runs, and the functions of the application's own query files. Those are the
essentials. The [advanced features](#advanced-features) follow, for some applications: table-valued parameters, results
named by `WITH RESULT SETS`, a module
that works against two databases, several modules, a test double, and calling the [mssql](https://www.npmjs.com/package/mssql) driver itself,
with the schemas alone. [The configuration](configuration.md#what-is-written-emit)
says how to ask for each file, and the [example application](../examples/greenhouse/README.md) uses both, compiled in CI. What a
function returns is the database's shape; [the application's own types](layers.md) shows the step that makes it the
application's.

## Two files

`haruspex generate` writes the database module as two files beside the IR:

- `haruspex.zod.ts`, a [Zod](https://zod.dev) schema and a type for each procedure's and query file's parameters and results. It imports Zod
  alone, so browser code may import it too, unless it has a binary value in a rowset or a parameter. Such a module names Node's `Buffer`, so it compiles only
  where `@types/node` is installed, and loads only where there is a global `Buffer`; `import type` needs the types alone. [`split`](configuration.md#splitting-the-output-into-modules-split)
  can keep those procedures in a module of their own. A binary value in a `FOR JSON` result is base64 text, and needs neither.
- `haruspex.mssql.ts`, a function for each procedure and query file, which runs it through the mssql driver. It imports the schemas from
  the file beside it, and the driver.

A function is named after its procedure, with a lower-case first word: `Website.GetOrder` is `getOrder`. The functions' file
imports the schemas as `./haruspex.zod.js`, the name of the file it compiles to, which TypeScript and bundlers map to the
`.ts`. Node's own type stripping doesn't, so the functions run where the application's TypeScript is compiled or bundled
([decision 0058](decisions/0058-the-functions-are-a-file-of-their-own-named-for-their-driver.md)).

A config file that splits its output ([`split`](configuration.md#splitting-the-output-into-modules-split)) writes these two
files for each module, named after it: `sales.zod.ts` and `sales.mssql.ts`, whose functions import `./sales.zod.js`, with what
two or more modules' schemas share in `shared.zod.ts`. Import a function from its module's file, and a type from the file of the
module it belongs to; every name is the one the unsplit module gives. A module taken out of the split loses its files on the next
run of `generate`, which removes only the files its list, `haruspex.files.json`, says it wrote
([the files generate removes](configuration.md#the-files-generate-removes)): an application that still imports one then fails to
compile, rather than compiling against a module that is gone.

## Calling a procedure

A function takes anything with `request()` first (an mssql `ConnectionPool`, a `Transaction`, or a test double) and the
procedure's parameters second, as an object keyed by their declared names without the `@`
([decision 0057](decisions/0057-parameter-keys-are-their-declared-names.md)):

```ts
import { getOrder } from './db/haruspex.mssql'

const order = await getOrder(pool, { OrderID: 42 })
```

It owns no connection. Pooling, retries, timeouts and transactions stay the application's, which wraps the functions rather
than being replaced by them. A procedure with no parameters takes the connection alone.

A function returns what its procedure hands back, checked by the procedure's schema
([decision 0060](decisions/0060-a-call-returns-its-one-result-itself.md)). For a procedure with one result set and nothing else,
that is the result itself: an array of rows, or a `FOR JSON` document, which is `null` when no rows matched. A procedure that also
has `OUTPUT` parameters or a return code, that returns several result sets, or whose sets the config file names, gives an object
naming each part:

| Key | What it holds |
|---|---|
| `result` | The one result set. |
| `result1`, `result2`, … | Each result set, for a procedure that returns more than one. |
| each set's name | Each result set, under the name the config file's `sets` gives it, however many there are: `{ order, lines }` in place of `result` or `result1`, `result2` ([decision 0070](decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)). |
| `output` | The `OUTPUT` parameters, by their declared names, for a procedure that has any. One with a default comes back only when the call gives it a value (below). |
| `returnValue` | The procedure's return code, for a procedure whose body has a `RETURN` with a value other than 0 or NULL. Without one, the code is always 0 (observed), so it isn't handed back. |

A procedure that returns no result set has no `result`, and one that hands back nothing at all returns nothing. The shape follows
the procedure: when it gains an `OUTPUT` parameter or a `RETURN` with a value, its function's shape changes, `haruspex check` says
so, and the compiler finds each call to change. So it does when a procedure of one unnamed set gains a second; one whose sets are
named already returns an object, so a set added and named is one more key. A rowset whose statement didn't run, in a branch or after a
`RETURN`, is `[]`. A result set after those the procedure lists, which a database deployed ahead of the application may
return, is ignored, as a key a result's type doesn't list is, unless `"objects": "strict"` asks to refuse both; a set the
procedure always returns that doesn't arrive fails the call either way
([decision 0063](decisions/0063-a-function-ignores-result-sets-after-those-it-knows.md)). A `FOR JSON` result is read the same whether
the pool was made with the driver's `parseJSON` option or not
([decision 0048](decisions/0048-an-absent-json-result-reads-as-null.md)). The pool's `stream` and `arrayRowMode` options change nothing either: each function turns both
off for its own request, because under either the driver doesn't give it rows by name.

## How the parameters are checked

Before it asks the connection for a request, a function checks its parameters with a strict schema of each one's declared
type, because SQL Server doesn't refuse what that type can't hold: a string longer than `nvarchar(n)` arrives cut to `n`
characters, and a decimal with more places than its scale arrives rounded, without an error. For those, the check in the
application is the only one there is ([decision 0054](decisions/0054-a-parameter-is-checked-against-its-declared-type.md)).
The schema checks:

- **names**: a key the procedure doesn't declare is an error, so a misspelt name fails rather than being ignored;
- **lengths**, in the units the type counts: UTF-16 code units for `nvarchar`, bytes for a `varchar` in a UTF-8 collation. A `varchar` in any other
  collation is checked in UTF-16 code units. In a double-byte collation, or one the source doesn't declare, a value that passes may still take more bytes than the
  type holds, and the server then refuses it, unless the characters are ones it replaces (below);
- **ranges and places**: an integer type's range, and a decimal's precision and scale;
- **dates and times**, as an ISO 8601 string of exactly the form the type holds (`2026-11-16` for a `date`,
  `2026-11-16T08:30:00` for a `datetime2(0)`), never a JavaScript `Date`, which the schema refuses because its meaning would
  depend on the time zone of the process and the driver's `useUTC` setting. To send back a `Date` a rowset handed over, the
  application converts it itself. With the driver's default `useUTC`, such a `Date` holds the stored clock time in its UTC
  fields, so the string is its `toISOString()` without the `Z`, cut to what the type holds (`.slice(0, 10)` for a `date`,
  `.slice(0, 19)` to the second); a `datetimeoffset` takes `toISOString()` as it is. With `useUTC` off, that recipe sends a
  shifted time ([decision 0055](decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md));
- **`bigint`**, as a safe integer, a JavaScript `bigint`, or the string of digits a rowset hands over;
- **binary values**, as a Node `Buffer` of at most the type's bytes, which is what a rowset hands over; the driver refuses a plain
  `Uint8Array` ([decision 0082](decisions/0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md)).
- **JSON a parameter is declared to hold** ([`parameters`](configuration.md#json-a-parameter-takes-parameters)), as the value
  itself, an object rather than its text: checked against the declared schema, then serialised with `JSON.stringify`, and the text
  checked as any text sent to that type is, since a text longer than `nvarchar(n)` would arrive cut short, and cut JSON is no JSON.
  The text must be the value checked, so a value with a `toJSON` that `JSON.stringify` would call is refused, wherever in it, a `Date`
  or a class's included, and a string or a bigint whose prototype a global gives one: an object the declaration leaves open keeps keys
  it doesn't list, and an own `toJSON` there would replace every key checked
  ([decision 0218](decisions/0218-json-a-parameter-sends-is-the-value-checked.md)). So is a value `JSON.stringify` can't write: a bigint, a cycle, or a function in place of the whole value. Below
  the top, `undefined`, a function or a symbol under an unlisted key is left out, as `JSON.stringify` leaves it.
  For a `char` or `varchar` parameter every character past ASCII in a string value is written as a JSON escape (`ā` as `\u0101`,
  an emoji as its two surrogates' escapes), which the code page keeps and the server reads back as the character, and the escaped
  text is what is checked. Keys are sent as written, since a path never finds a key written as an escape ([decision 0145](decisions/0145-varchar-json-is-read-through-its-code-page.md)).
  So a character of a key that the code page lacks is replaced without an error, and the procedure may then not find the key. A comment says so where the schema lists a key past ASCII or allows keys it doesn't list. The parameters' type is then what the schema takes (`z.input`), the value, while the function sends the text
  ([decision 0143](decisions/0143-a-parameter-s-json-may-be-declared.md)). A number's declared `minimum`, `maximum`,
  `exclusiveMinimum` and `exclusiveMaximum` are checked exactly: a number is refused exactly when the declaration refuses the
  text the function would send ([decision 0189](decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md)),
  and a declared `integer` is checked whole, of any size
  ([decision 0190](decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)).
- **JSON inferred for a parameter** from the procedure's reads of it, taken and sent the same way. Its objects are strict
  whatever the `objects` setting, since a key no read names is one the procedure loses, and a `bigint` past 2^53 is taken only as
  the string of its digits, since `JSON.stringify` would send such a number as another. A string is refused
  where every read of it is as text too short to keep it, and a number or a boolean where no read of it keeps it. So a key read both as `varchar(3)`
  and as `int` takes any `int` and a number of at most three characters, and no boolean, though a longer `int` is still cut by the text read
  ([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).

**What the check lets through and the database changes:** a character that the code page of a `char` or `varchar` parameter lacks. It becomes `?`, or for
`varchar(max)` the nearest letter the server has for it, without an error: under a Western European collation `Ω` is stored as `?` or `O`, and `ā` as `?` or `a`. A comment on
each such parameter says so. Where a name or an address may hold any letter, declare the parameter or the column `nvarchar`. A UTF-8 collation keeps every letter too.

**A table type's `char` or `varchar` column** is sent as `nvarchar`, so everything the column can hold arrives, whatever the database's code page is. Three things still change a value without an error
([decision 0303](decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md)):

- **A character the column can't hold** arrives as the nearest one its code page has, or as `?`: under a Western European collation `Ω` arrives as `O`. The nearest may be a quotation mark, `;`, `%` or `\`, as `ʼ` (U+02BC)
  arrives as `'`. So a procedure that builds SQL from the column's text must pass it as a parameter of `sp_executesql`, not join it to the SQL: a check in the application doesn't see what arrives.
- **Blanks at the end** that are past the column's length are cut off. Any other value that is too long is refused.
- **With the driver's `enableAnsiWarnings: false`**, a value that is too long is cut short where the schema can't count its bytes, which is so for a double-byte collation and for one the project doesn't declare. Leave the option on, as the driver does.

Each parameter is then sent with the driver's type for the declared one: `nvarchar(40)` as `sql.NVarChar(40)`, a decimal of at most 15 digits with its
precision and scale, `binary(32)` as `sql.VarBinary(32)`, which the server pads to its length. A decimal of more digits, and `money`, is sent as
the text JavaScript writes the number as, because the driver would send some of them as another number: `0.1` to a `decimal(38,30)` would arrive as
`0.100000000000000009025336901632`. A `money` `OUTPUT` parameter is sent as its 8 bytes, since its text would come back cut to two places. What an
`OUTPUT` parameter comes back as is read as a number again ([decision 0204](decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md)).
Sending either to a column encrypted with Always Encrypted has not been tried, and a connection without column encryption, the driver's
default, reads such a column as `varbinary`, not as the type declared ([the known gaps](../README.md#what-it-guarantees-and-what-it-cant-see)).

A date or time is sent as its text, but for an `OUTPUT` parameter, which would come back as text: that one takes the same ISO 8601 string and is bound as its own
type, `sql.DateTime2(7)` for a `datetime2(7)`, and comes back as the `Date` a column of the type gives
([decision 0207](decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md)).

> **Upgrading mssql with a date or time `OUTPUT` parameter.** To send the string's clock time whatever the process's time zone, the function relies on how the driver
> reads a `Date`, which the driver doesn't document. A version that reads one in another way could change what the procedure is given without an error. Every value
> tried arrived right in mssql 10.0.6, 11.0.3, 12.0.0, 12.7.14 and 12.8.4. With another version, call one such procedure in a process whose `TZ` isn't UTC and
> compare what it stores. Input parameters, which are sent as text, don't depend on it.

A parameter accepts `null` unless the procedure refuses it. Where every call that sends NULL ends in an error before the procedure changes anything, as after
`IF @id IS NULL THROW …`, the schema refuses `null` too ([decision 0158](decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)), and `haruspex explain` names the statement
that refuses it. An `OUTPUT` parameter accepts it whatever the procedure does with it. A table-valued parameter never accepts `null`.

A parameter with a default may be left out, and it is then not sent at all, so that its default applies. One whose default is NULL, where the procedure refuses NULL,
must be given, unless it is an `OUTPUT` one ([decision 0161](decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)). An `OUTPUT` parameter that is left out with its default isn't in `output`,
since nothing was sent for its value to come back in. To receive it, give it a value: `null` where its default is NULL.

An `OUTPUT` parameter that the driver can't receive, such as an `xml` or `json` one, must be left out: the function's type takes no value for it, not even `null`, and what it returns
doesn't hold it. It is written so only where the parameter has a default; without one the procedure has no function ([HAR5206](diagnostics/HAR5206.md)). The schemas still describe the
parameter, so what their `parse` returns may hold it and isn't accepted as the argument: pass its other properties
([decision 0208](decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md)).

## When a call fails

A function fails in one of three ways, each thrown
([decision 0056](decisions/0056-a-function-throws-three-kinds-of-failure.md)):

- **The parameters were wrong.** A `ParameterError`, whose `name` is `'HaruspexParameterError'` and `kind` is `'parameters'`, thrown
  before the connection is touched. Its message names the procedure and each failing parameter, and `issues` lists them.
  Nothing was sent, so the fault is in the calling code.
- **The database raised an error.** mssql's own `RequestError`, passed through unchanged, with its `number`, `state`,
  `class`, `procName` and `lineNumber`, so existing handling of the driver's errors keeps working.
- **What came back broke the contract.** A `ResultError`, whose `name` is `'HaruspexResultError'` and `kind` is `'result'`, naming
  the procedure, the part (`the results` or `the OUTPUT parameters`) and each issue's path. In a procedure of several result
  sets the path starts with the set, counted from 1, and a set's count of rows is said in rows:
  `sales.order_sheet, the results: result set 2: Expected exactly one row`. The database and the application are deployed out
  of step, which no retry fixes: it calls for a deployment, not a second attempt.

JSON that doesn't parse is a `ResultError` too, and no deployment fixes it, only a change to the SQL. It comes from a `FOR JSON` query `WITHOUT_ARRAY_WRAPPER` that returned more than one
row, which needs a whole key in its filter, `TOP (1)` or the array wrapper, or from one that failed partway inside a `TRY` whose `CATCH` doesn't throw. Both are among
[the known gaps](../README.md#what-it-guarantees-and-what-it-cant-see). On a pool with `parseJSON` on, the driver parses the text first, so the error is its own `RequestError`, whose
`code` is `'EJSON'` and which has no `number` or `procName`.

Connection failures and timeouts are the driver's, untouched. Each module writes its own error classes, so an application
with several modules tells the errors apart by `name` or `kind`, not `instanceof`:

```ts
try {
  return await getOrder(pool, { OrderID: id })
} catch (error) {
  if (error instanceof Error && error.name === 'HaruspexParameterError') return null   // an id the procedure can't take
  throw error
}
```

## Where the functions run

On the server. They take a connection, and a connection holds the database's credentials. In a Next.js application they are
for route handlers, server actions and server components; the types and schemas, in their own file, may go anywhere, but for a module with [a binary value](#two-files).
[`serverOnly`](configuration.md#what-is-written-emit), in the configuration, makes a build fail where browser code imports
the functions' file.

**In tests.** With `"serverOnly": true`, a test that imports the functions' file, itself or through the code under test,
imports `server-only` too, and a test runner resolves it as Node does: `Cannot find package 'server-only'` when it isn't
installed, and when it is, the package's own error, `This module cannot be imported from a Client Component module`, since
it is empty only under the `react-server` condition, which Next.js sets for server code. So the tests need one of these
(both checked with Vitest 5.1):

- `server-only` installed (`npm install --save-dev server-only`) and resolved under the `react-server` condition, beside
  Vite's own conditions for server code. The condition then applies to every package the tests import, so a package with a
  `react-server` build, React among them, resolves to that build:

  ```ts
  // vitest.config.ts
  import { defaultServerConditions } from 'vite'
  import { defineConfig } from 'vitest/config'

  export default defineConfig({ ssr: { resolve: { conditions: [...defaultServerConditions, 'react-server'] } } })
  ```

- or `server-only`, installed or not, resolved to an empty module of the application's own (`export {}`), which changes
  nothing else:

  ```ts
  // vitest.config.ts
  import { fileURLToPath } from 'node:url'
  import { defineConfig } from 'vitest/config'

  export default defineConfig({ resolve: { alias: { 'server-only': fileURLToPath(new URL('./test/empty.ts', import.meta.url)) } } })
  ```

## Query files

A query file the config file names in `queries` ([the configuration](configuration.md#query-files-queries)) has a function as a
procedure has, named for the file by the same rules: `sql/get_order_card.sql` is `getOrderCard`. Procedures and query files share
the module's names, so one that would take another's is an error naming both ([HAR4303](diagnostics/HAR4303.md),
[HAR5201](diagnostics/HAR5201.md)). It is called the same way, and returns as a procedure's does:

```ts
import { getOrderCard } from './db/haruspex.mssql'

const card = await getOrderCard(pool, { order_id: 42 })
```

The function sends the file's text through `sp_executesql`, unchanged but for its line endings: a CRLF or a lone CR is sent as LF, so a string literal that spans lines holds LF whatever the file has. It declares each parameter with the type haruspex
inferred for it, or the one a comment in the file declares (`-- @param @label nvarchar(40)`), so the query runs with the types
it was typed with. A query file, unlike a procedure, keeps no `ANSI_NULLS` or `QUOTED_IDENTIFIER` from a creation, so it would
run under the session's. It is typed with both on, and the function sends `SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ` before
the text, on its first line, so that it runs so whatever the pool sets, and an error names the file's own line. Neither lasts
past the call. A file that begins with a statement the server runs only first in a batch, such as `CREATE VIEW`, is refused
([HAR1027](diagnostics/HAR1027.md); [decision 0221](decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md)).
Each value is checked and sent as a procedure's is, and the server converts it to that declared type, so a date sent as its
ISO 8601 string is a `date` in the query, not text. A parameter whose type nothing decides can't be declared, and stops the run
until the file declares it ([HAR5202](diagnostics/HAR5202.md)). Every parameter accepts `null`.

What can fail is what a procedure's call can, with a query file's path where a procedure's name would be: a `ParameterError`'s
and a `ResultError`'s `procedure`, and their messages, name the file (`sql/get_order_card.sql: @order_id: …`). The database's
error is mssql's `RequestError`. A query file has no `OUTPUT` parameters and no return code: a batch run through `sp_executesql` may
`RETURN`, but SQL Server refuses `RETURN` with a value there (error 178), so haruspex refuses such a file when it reads it
([HAR1017](diagnostics/HAR1017.md)), the code is always 0, and a query file of one result set returns that result itself. The text is part of the module, so
`haruspex check` fails when a query file has changed since the module was generated.

## Advanced features

The sections from here on are for some applications, not every one, and each opens with the situation it is for.

## Table-valued parameters

**For a procedure that takes a table-valued parameter.**
A `READONLY` parameter of a table type is an array of the type's rows. For this type and procedure:

```sql
create type shop.line_list as table (
    product_id int not null,
    qty smallint not null check (qty > 0),
    note nvarchar(200) null,
    primary key (product_id)
);
create procedure shop.add_lines @order_id int, @lines shop.line_list readonly as
    select l.product_id, l.qty from @lines as l join shop.product as p on p.product_id = l.product_id;
```

the function takes the rows as objects, one key per column:

```ts
const added = await addLines(pool, {
  order_id: 42,
  lines: [{ product_id: 7, qty: 2, note: null }, { product_id: 9, qty: 1, note: 'gift' }],
})
```

The row's schema, `LineListRowSchema`, is named after the type and shared by every procedure that takes it (in the shared file
when two modules do). It checks what a client can, as for any parameter
([decision 0076](decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md)):

- **every column, always**: a row sends every column of the type, so each key is required, even a nullable column's or one with
  a default, which SQL Server never applies to a row sent; `null` only where the column takes NULL. A key the type doesn't have
  is an error, as for the parameters;
- **each value as a parameter of the column's type**: lengths, ranges, places and the forms of dates and times, and the values a
  CHECK of the type allows where it says so (here `qty` above 0);
- **the array itself**: it may be left out, and the procedure then reads no rows, or be empty, but not `null`, which the server
  refuses.

The function sends the rows as the driver's `sql.Table` of the type, named by its schema and name, every column declared in the
type's order, since SQL Server matches the columns by place, not by name. What a row's schema can't check, such as two rows that
share a key, is refused by the server: the driver's `RequestError` then has no number of its own, and the server's errors, the
key's 2627 and then 8061, are in its `precedingErrors`. A type with an identity, computed or `rowversion` column can't be sent at
all, not even with no rows, so its parameter is unknown and can only be left out. `haruspex check --baseline` compares a table
type's definition in the two IR files: a type changed so that a row the running application sends may be refused, or land in
another column, fails the check.

## Naming a call's results with `WITH RESULT SETS`

**For naming a procedure's results in the application's own words without a naming rule, or typing a call whose results
haruspex can't see, such as dynamic SQL.**
A query file can be a single call of a procedure that declares the result sets it wants with `WITH RESULT SETS`. The file's
name names the function, its variables name the parameters, and the declaration names and types the fields. For a library's
loans, `sql/getLoanCard.sql`:

```sql
exec lending.loan_card @loan_id = @loanId
with result sets ((loanId int not null, title nvarchar(200) not null, renewals tinyint not null, shelfMark varchar(12) null));
```

gives a function `getLoanCard` whose parameter is `loanId`, an `int` because the procedure's `@loan_id` is one, and whose rows
are `{ loanId: number; title: string; renewals: number; shelfMark: string | null }`, with each column's range or length:

```ts
const card = await getLoanCard(pool, { loanId: 7 })
```

The declaration is the type, because SQL Server holds the call to it: it converts each value to the declared column, and fails
the call when the procedure returns another number of result sets or a set of another number of columns. A NULL in a column
declared `not null` fails it too, with [a few exceptions](#a-column-declared-not-null). A `TRY` in the procedure may take
such an error, and then the call goes on without the set, so haruspex says of a set that may not fit, and of every set
of dynamic SQL, that it [may be missing](reasons/not-run.md). A call of dynamic SQL
(`exec sp_executesql @sql, … with result sets (…)`) is typed the same way, in a query file or a procedure, with nothing
declared in the config file. Write `not null` where a column is never null: a column declared without it may be null, since
then it depends on the caller's session.

What to know:

- **A conversion is between the procedure's column and yours.** A value too long for a declared string is cut short, and an
  `int` too long for a `varchar` is written `*` (any other number too long fails the call), so declare types that hold what the procedure returns. Where haruspex reads the procedure,
  it warns of a declared column narrower than the procedure's ([HAR2104](diagnostics/HAR2104.md)) and of a declaration the
  procedure never matches, which fails every call ([HAR2105](diagnostics/HAR2105.md)).
- **It renames top-level columns only.** Declaring a `FOR JSON` result as a column gives its text in pieces, a row for each,
  rather than one document, so leave a JSON result's call without the clause and name its keys in the procedure.
- **The procedure keeps its own function** if the config file selects it; the query file's is another, and a name both would
  take is an error naming both. Exclude the procedure in the config file to keep only the file's.

The rules, each observed on SQL Server, are in
[the inference reference](../src/Haruspex.SqlServer.Inference/README.md#result-sets-a-call-declares).

### A column declared `not null`

**A field declared `not null` may still be nullable.** SQL Server doesn't check one of the same type as the query's own column, where it takes that column for never
null, and a few such columns can be null ([decision 0268](decisions/0268-a-declared-not-null-holds-only-where-the-server-checks-it.md)). So the field is nullable:

- where haruspex reads the procedure and finds such a column in it;
- where haruspex can't read what runs, as in dynamic SQL.

[The reason's page](reasons/computed-again.md#a-column-declared-not-null) says how to state that it is never null.

## Working against two databases

**For an application and a database that deploy separately.**
Generated with a baseline (`haruspex generate --baseline`, or `"baseline"` in the config file), the module works against the
database before a change is deployed and after it, so a release of the application can go out before the database's change, or
after it ([Generating against a baseline](command-line.md#generating-against-a-baseline)). Each file's header says so:

```ts
// Combined with a baseline (Shop.dacpac): results accept what either database returns, and parameters take only what both accept.
```

What changes for the code that calls the functions:

- **A key one database doesn't return is optional** (`row.channel` is `string | null | undefined`), and so is a key one leaves
  out when null where the other sends the null. Read it with a default, `row.channel ?? 'web'`, in the step that makes the row
  the application's own ([the application's own types](layers.md)); once the baseline moves on, the key is required again, and
  the compiler shows the defaults no longer needed.
- **A value set, a length or a range is the wider of the two**, and a value of another kind in each database is a union of both.
- **A result set only one database returns may be missing**: `[]` for rows, `null` for a `FOR JSON` result, as a set whose
  statement didn't run is.
- **A parameter only one procedure has is left out** while it has a default there, and a parameter's type is the narrower of the
  two, so the function never sends what one of them refuses.
- **A procedure whose change can't be bridged has no function**, until the change is shipped in two releases: a call of it
  doesn't compile, which the run's error explains (HAR6033).

## Several modules in one application

**For an application whose plugins or sub-applications each need their own interface to the database.** Such an
application gives each its own `haruspex.json`. Each is a module of its own, with its own procedures, names, files and committed contract. No module imports
another, so a procedure two modules select is typed in each, and two modules may each have a `getOrder`.
[The command line](../src/Haruspex.Cli/README.md) says how `generate` and `check` run several at once.

## Testing with a double

**For a test that runs a function without a database.**
A function takes anything with `request()`, so a test can hand it a double rather than a pool. The double's `request()`
returns an object with `input()` and `output()`, whose results the function ignores, and `execute()`, which the function
calls for a procedure and for a query file alike (a query file runs through `sp_executesql`). What `execute()` resolves to
is what the function reads, and it must have all three of the driver's fields:

- `recordsets`: every result set, in order, each an array of rows (or, for a `FOR JSON` result, the one row the driver
  makes of it). The function reads the sets from here, never from `recordset`, the first set alone, which hand-written
  doubles often give instead: with only `recordset`, every call fails before any schema is applied;
- `output`: the `OUTPUT` parameters, by their declared names, `{}` when there are none. The driver hands a decimal of more than 15 digits over
  as text, `'0.50'`, and `money` as a `Buffer` of 8 bytes, which the function reads as numbers. A double may give the plain number.
  A date or time is a `Date`, as in a row;
- `returnValue`: the return code, 0 unless the test is about another.

Typing the result as the driver's `IProcedureResult` makes the compiler ask for each. A double for a procedure with an `OUTPUT`
parameter, as a test in this repository runs it against a generated function:

```ts
import type sql from 'mssql'
import type { Queryable } from './db/haruspex.mssql'

/** A connection whose every call returns these result sets, OUTPUT parameters and return code. */
export function returning(sets: object[][], output: Record<string, unknown> = {}, returnValue = 0): Queryable {
  const result: sql.IProcedureResult<object> = {
    recordsets: sets as sql.IRecordSet<object>[],
    recordset: sets[0] as sql.IRecordSet<object>,
    output,
    returnValue,
    rowsAffected: sets.map((rows) => rows.length),
  }
  const request = { input: (): void => undefined, output: (): void => undefined, execute: async () => result }
  return { request: () => request as unknown as sql.Request }
}

const sale = await ringUp(returning([[{ basket_id: '7', discount: 0, gift: false, token: null, weight: null, ratio: null }]], { sale_id: 12 }), {
  product_id: 1,
  quantity: 2,
  basket_id: 7,
})
// { result: [{ basket_id: '7', … }], output: { sale_id: 12 } }
```

What the double returns is still checked by the procedure's schemas, so a double that drifts from the database fails the
way the database would, with a `ResultError`.

## Calling the driver yourself

**For an application that calls the driver itself**, or through code of its own.
Such an application uses the schemas alone (`"emit": ["zod"]`). It parses
each result with the procedure's schema before using it, so that data which breaks a claim fails at the boundary, loudly,
rather than deep in the code. The parameters' schema (`GetOrderParamsSchema`) checks what it sends, as the functions do. A decimal of more than 15 digits,
or `money`, that passes it should be sent as text with no exponent, as the functions send it, since the driver may change the number on the way.

A query file's schema holds when its text runs with `ANSI_NULLS` and `QUOTED_IDENTIFIER` on. The driver sets both unless the pool
turns one off (`enableAnsiNull`, `enableQuotedIdentifier`), and a query file keeps neither from a creation, as a procedure does.
Send it as the functions do, after `SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ` on the same line, so that an error's line is
the file's:

```ts
const text = 'SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ' + await readFile('sql/stock_of.sql', 'utf8')
const result = await pool.request()
  .input('stmt', sql.NVarChar(sql.MAX), text)
  .input('params', sql.NVarChar(sql.MAX), '@sku char(4)')
  .input('sku', sql.Char(4), sku)
  .execute('sys.sp_executesql')
```

SQL Server splits `FOR JSON` output over rows of about 2,000 characters, and the driver joins them back into one row. With the
driver's `parseJSON` option on, as many applications set it, that row is the parsed document, or `null` when no rows matched,
which the schema reads as it is:

```ts
import sql from 'mssql'
import { GetOrderSchema, type GetOrder } from './db/haruspex.zod'

// pool was made with { ...config, parseJSON: true }.
export async function getOrder(pool: sql.ConnectionPool, orderId: number): Promise<GetOrder> {
  const result = await pool.request().input('OrderID', sql.Int, orderId).execute('Website.GetOrder')
  return GetOrderSchema.parse(result.recordset?.[0] ?? null)
}
```

Without `parseJSON`, the row holds the text, under the name SQL Server gives the column of `FOR JSON` output, and the text is
empty when no rows matched:

```ts
const text: string = result.recordset?.[0]?.['JSON_F52E2B61-18A1-11d1-B105-00805F49916B'] ?? ''
return GetOrderSchema.parse(text === '' ? null : JSON.parse(text))
```

Both read the text with `JSON.parse`, which in some releases of Node 24 and 26 reads a short key holding an escape
as another key; `FOR JSON` writes `/`, `"` and `\` in a column's name as escapes. [The quick start](quick-start.md) says which
releases were seen to.

Either way, a `FOR JSON` result with no rows is `null`, a list as much as one object, and its type says so. A result set
whose statement didn't run, in a branch or after a `RETURN`, isn't sent at all, so `result.recordset` is then `undefined`:
that is what `?.` and `?? null` are for, and a schema whose summary says "when it does not run" needs them. Rows from a plain
`SELECT` are `result.recordset`, or `[]` when it didn't run. A procedure with several result sets has one schema, a tuple:
it parses an array holding each of `result.recordsets`, read as above, and only those the procedure lists: the tuple refuses
any more, so an application that reads the sets itself takes as many as the tuple has, as the functions do, to survive a set
added after them. A test runs both reads against a real server, through
the driver, in each mode (`MssqlDriverAcceptanceTests`).
