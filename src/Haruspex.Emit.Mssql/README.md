# Haruspex.Emit.Mssql

Writes the database module's functions from a [haruspex IR](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Ir/README.md)
document: one TypeScript function for each procedure and query file, which runs it through the
[mssql](https://www.npmjs.com/package/mssql) driver, the driver most Node applications reach SQL Server with. A function checks its parameters with the procedure's
parameters schema, binds each with the driver's type, executes, and checks each result set and the `OUTPUT` parameters with
their schemas:

```ts
const order = await getOrder(pool, { order_id: 42 })
```

The functions are a file of their own (`haruspex.mssql.ts`), which imports the schemas and types from the schema module beside
it (`haruspex.zod.ts`): so an application's browser code can import the types and schemas (but for a module that names Node's `Buffer`, for a binary value), and the functions stay on the
server, where the connection and its credentials are. `MssqlOptions.ServerOnly` adds `import 'server-only'`, which makes a Next.js build
fail where browser code imports the functions.

## How data flows through it

```mermaid
flowchart LR
    document["IrDocument"] --> plan["FunctionPlanner: a MssqlFunction each"]
    options["MssqlOptions: the schema module, server-only, reserved words"] --> plan
    plan --> print["MssqlPrinter, with TypeScriptText"]
    print --> module["haruspex.mssql.ts"]
```

The plan decides each function's name, how each parameter is bound (`DriverTypes`) and how each result set is read; the printer
is the only stage that knows TypeScript and the driver's API. Two stages, not the Zod emitter's three, because there is no
model of expressions to lower: a function's code is the same for every procedure but for its names, bindings and reads.

## Example

```csharp
var document = IrJsonReader.Read(File.ReadAllText("haruspex.ir.json"));
if (MssqlEmitter.Emit(document, new MssqlOptions { SchemaModule = "./haruspex.zod.js" }) is Succeeded<string> { Value: var module })
    File.WriteAllText("haruspex.mssql.ts", module);
```

## A module split into files

`MssqlEmitter.Emit(document, options, modules, schemaModule)` writes a functions file per module of an `IrModules`: the file this
emitter writes for the module's procedures and query files alone, importing the schemas of its own module's schema file, whose
specifier `schemaModule` gives (`./sales.zod.js`). Each file is self-contained, with its own error classes and helpers, as the
files of several config files are ([decision 0074](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0074-a-config-may-split-its-output-into-modules.md)).

## What it guarantees

- **A function takes a connection; it never owns one.** Its first argument is anything with `request()`, an mssql
  `ConnectionPool`, a `Transaction`, or a test double (`Queryable`). Pooling, retries and transactions stay the application's.
- **A procedure is executed by its name with every part bracketed** (`[sales].[get_order]`, `ProcedureNames`), each `]` doubled,
  since the driver refuses a bare part that holds a space, a quote, a hyphen or a semicolon before it sends anything, and the IR's id
  brackets a part only for a dot or a bracket, or a space at its end. An id that doesn't split into parts is refused (HAR5207)
  ([decision 0222](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md)).
- **Parameters are checked before the connection is touched**, and a failure is thrown as a `ParameterError` naming the
  procedure and each parameter. A parameter left out is not bound, so its default applies: bound as `undefined`, the driver
  would send NULL, which overrides it (observed). An `OUTPUT` parameter without a default is always bound, since SQL Server
  refuses a call that leaves it out.
- **Each value is sent with the driver's type for the declared one** (`DriverTypes`): `nvarchar(40)` as `sql.NVarChar(40)`, a
  decimal of at most 15 digits with its precision and scale, a date or time as text, which SQL Server converts exactly in any session
  ([decision 0055](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md)),
  but for an `OUTPUT` one, bound as its own type so that it comes back as a column's `Date`, its text made a `Date` that no time zone moves
  ([decision 0207](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md)),
  and a binary value as a `Buffer` of `sql.VarBinary(n)`, which the server pads to a fixed length, or `sql.VarBinary(sql.MAX)` with
  none (the driver's types declare `sql.Binary` with no length): the parameters' schema has refused a longer one, which
  `sql.VarBinary(n)` would fail with error 8016
  ([decision 0082](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md)).
  A decimal of more than 15 digits, and `money`, is sent as the text JavaScript writes the number as, since the driver would send some of them as
  another number; a `money` `OUTPUT` parameter as its 8 bytes, since its text comes back cut to two places
  ([decision 0204](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md)).
  JSON text is sent as `sql.NVarChar(sql.MAX)`, a `vector(n)` parameter's among it: the parameters' schema has made its text with
  `JSON.stringify`, and that of 1998 items can be 46,889 characters
  ([decision 0188](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md)).
  XML is sent as `sql.Xml`, text the server parses, and text that isn't XML fails the call with the server's error 9400: the
  parameters' schema takes any string. mssql 12.7.14 can't receive an `xml` `OUTPUT` parameter (it declares `sql.Xml` as
  `nvarchar`, and the call fails with error 257 however it is bound, observed), nor can it receive a `json` one, with the same error,
  and one whose type isn't known (`sql_variant`, a CLR type, an alias the project doesn't define) has no driver's type to be bound as, without which the module wouldn't compile
  ([decision 0133](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)). Such a parameter with a default is left out of the
  function: its type takes no value for it, one that arrives all the same is a `ParameterError`, and neither the binding nor the result has it. Without a default the procedure has no function.
  Both are a warning (HAR5206), and the module's other functions are written
  ([decision 0208](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md)).
- **A table-valued parameter is sent as an `sql.Table` of its type** (`TableValue`, built by the module's `table` helper): the
  type named by its schema and name apart, so that no name needs quoting, and every column declared in the type's order, each
  with the driver's type of a scalar parameter of its type, since the server matches the columns by place. A `char` or `varchar` column is the exception, sent as `sql.NVarChar`: as its own type it would lose what the
  database's code page lacks, whatever its own collation is
  ([decision 0303](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md)). A `bigint` is sent as
  the string of its digits, which the server converts exactly, and a `json` or `vector(n)` column's text as
  `sql.NVarChar(sql.MAX)`, as a parameter's is. A row the server refuses fails the whole call before the procedure runs, and
  ends the caller's transaction whatever the column refused it for (a `vector`'s 42204, an `int` column's 515): the next request
  on that transaction fails with the driver's `ENOTBEGUN`
  ([decision 0196](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md)). Left out, it is not bound, and the procedure reads no rows. A
  column whose type gives no driver type is refused (HAR5204)
  ([decision 0076](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md)).
- **The database's error is the driver's own**, a `RequestError` with its number, state, class, procedure and line, passed
  through unchanged. **A result that breaks its schema** is a `ResultError` naming the procedure, the part (the results, or the
  `OUTPUT` parameters) and each issue's path, as JavaScript reads it (`[0].label`); of several result sets, the set comes
  first, counted from 1 (`result set 2, [0].label`), or named by its name when the config file names the sets (`lines[0].label`). Each error has a stable `name` and `kind`, so code that handles errors from several
  modules tells them apart without importing any
  ([decision 0056](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0056-a-function-throws-three-kinds-of-failure.md)).
- **The shape follows what the procedure hands back**
  ([decision 0060](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0060-a-call-returns-its-one-result-itself.md)):
  its one result set itself, when it has no `OUTPUT` parameter and no return code worth handing back (the IR's `returnsCode`);
  otherwise an object of `result`, or `result1`, `result2` and so on for several, or each set under its name when the config
  file names them (always an object then, even for one set:
  [decision 0070](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)),
  `output` for the `OUTPUT` parameters, and `returnValue` when the code may be other than 0; and nothing, when there is nothing
  to hand back. Those two keys are this emitter's, not the IR's, so a set the IR names `output` or `returnValue`, or `__proto__`,
  which as a key would set the object's prototype, is refused (HAR5203). A `FOR JSON` result is read as
  decision 0048 fixes, whether the pool parses JSON or not, and text that isn't one JSON value is a `ResultError`.
- **The pool's `stream` and `arrayRowMode` don't reach a function**, which turns both off on its own request: under either the driver gives it no rows by name.
- **A row is what the driver builds**, checked as it arrives. Its columns without a name are under the one key `""`, as the
  driver keys them, which the Zod module's schemas state by the IR's reader convention (`IrKeyedRow`): the function reads
  nothing by position, and a test double that stands in for the driver gives `""` too
  ([decision 0159](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).
- **It reads the result sets its procedure lists, and ignores any after them**, so a database deployed ahead of the
  application with a trailing set more doesn't break it; `MssqlOptions.RefusesExtraResultSets`, which `"objects": "strict"`
  sets, refuses them. A set every call returns that doesn't arrive is a `ResultError` either way, since read as `[]` it would
  pass
  ([decision 0063](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0063-a-function-ignores-result-sets-after-those-it-knows.md)).
- **A query file's function runs its text through `sp_executesql`**: the text as the IR holds it, and each parameter declared
  by its name and its type's `sql`, so the query runs with the types it was inferred with, and each value is bound beside them
  by name, converted by the server to its declared type. A parameter with no type to declare, or named `@stmt` or `@params`
  (`sp_executesql`'s own), is refused (HAR5202). Its failures name its path where a procedure's would name the procedure, and
  it has no return code to hand back, since the server refuses `RETURN` with a value in such a batch (error 178, observed).
- **It checks through Standard Schema**, the interface Zod, Valibot and ArkType implement, never through Zod's own methods, so
  the functions are the same whichever validator wrote the schemas, by the names `SchemaModuleNames` gives.
- **It is self-contained.** Its errors and helpers are written into it, so a module needs no package of haruspex's at run time,
  and several modules in one application share nothing.

A function's shape is what its callers are written against, so the emitter also says what it is apart from the module:
`MssqlEmitter.ReturnShape` gives a procedure's `MssqlReturnShape` (its one result itself, an object of named fields, or
nothing), and `MssqlReturnShape.KeepsCallersOf` whether code written against one still reads another. `haruspex check
--baseline` uses it to warn when a change to the database changes the shape (HAR6028). The names come from the plan
(`MssqlFunction.Returned`), which the printer writes too, so the two can't disagree.

## Why a result is what it is

A function's comment says why a result set may be missing, or why its procedure's result sets can't be listed, with the codes
and the `haruspex explain` command; under `MssqlOptions.Comments` of `IrComments.All`, how many rows each returns too. The fields' reasons are
the Zod module's comments
([decision 0079](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md)).

A procedure's description from the database (0.33, the IR's `description`) heads its function's comment, a line of the comment
for each of its lines, with `*/` and `@` escaped as the Zod module's comments escape them
([decision 0128](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md)).

## Testing with a double

A double that stands in for the connection gives `request()`, whose object has `input()`, `output()` and `execute()`. The
functions call `execute()` for a procedure and a query file alike, and read three fields of what it resolves to: `recordsets`,
every result set in order; `output`, the `OUTPUT` parameters by name (`{}` when there are none), where a wide decimal or `money` may be
the plain number, and a date is a `Date`; and `returnValue`, the
return code (0). A double that gives only `recordset`, the first set, fails every call:

```ts
const result = { recordsets: [[{ order_id: 42 }]], output: {}, returnValue: 0 }
const db = { request: () => ({ input() {}, output() {}, execute: async () => result }) } as unknown as Queryable
```

[The database module's page](https://github.com/haruspex-tools/haruspex/blob/main/docs/database-module.md#testing-with-a-double)
has a whole example, typed as the driver's `IProcedureResult` so that the compiler asks for each field, which a test runs
against a generated function.

## What it deliberately doesn't do

- **No naming.** A function's name is its procedure's settled name with a lower-case first word (`GetOrder` is `getOrder`); a
  name that is reserved, or one the module already binds, is refused (`MssqlCodes`). A parameter's key is its declared name
  without its `@`.
- **No connection, no retries, no caching, no transactions.** The application wraps the functions rather than being replaced by
  them.
- **No SQL.** It binds from what the IR says of each type, its kind, format and facets, never from its spelling.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API and its output will change. Its chapter
of [the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).
