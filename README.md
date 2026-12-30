# haruspex

A tool that carries a SQL Server database's types into TypeScript by static analysis. It reads a database project's source
and infers what each stored procedure takes and returns, `FOR JSON` documents included. From that it writes
[Zod](https://zod.dev) schemas and types, and a function for each procedure that checks what goes in before calling it and
what comes back before returning it. It is pre-release: see [Status and roadmap](#status-and-roadmap).

```ts haruspex-call
import { getOrder } from './db/haruspex.mssql'

const order = await getOrder(pool, { OrderID: 42 })   // the order, typed and checked, or null
```

## The problem

Many applications reach their database through stored procedures, and nothing at that boundary is typed. A result arrives
as rows the driver can't describe, or as one string of JSON, however deep the `FOR JSON` document inside it. So developers
write the types by hand, and they drift until a field that "can't be null" is null in production. The way in is no safer:
SQL Server cuts a string too long for its parameter, and rounds a decimal with too many places, without an error.

The tool works from the source alone (a folder of `.sql` files, an SSDT `.sqlproj` or a DACPAC). It never connects to a
database, so it needs no credentials and no data. And it follows one rule: **never claim more than the engine guarantees.**

## What a type means here

A hand-written type describes the values its author expects. A type haruspex writes is a claim about every value the
database can produce: for any rows its tables can hold, and any arguments its parameters accept, under the session the
callers declare and the few assumptions [listed below](#what-it-guarantees-and-what-it-cant-see), which no source can show.
Not today's data, not the usual case, every case. Most of how haruspex behaves follows from that one choice:

- **It is looser than intuition where the engine allows more.** `COUNT(*)` is nullable, because SQL Server returns NULL
  past 2,147,483,647 rows under session options the caller controls.
- **It is tighter where the database promises more.** A `CHECK` constraint becomes a value set or a range, and a query
  that filters on a whole key returns at most one row.
- **What it can't prove, it doesn't claim.** A construct it doesn't model, or a procedure whose results only appear at run
  time, is unknown, with a reason, never a guess.
- **The engine decides, not the documentation.** A rule the types rely on is observed on SQL Server by a test, so a claim
  that SQL Server stops honouring fails in the test suite before it fails in an application. What no test can observe,
  such as the isolation level a caller sets, is assumed, and said so.
- **It is still checked when it runs.** The generated functions validate every value, so a database that has moved on
  from the one the types were made from fails loudly at the call, not deep inside the application.

A type that holds in every case can be trusted without reading the SQL behind it, which is the point.
[What it guarantees](#what-it-guarantees-and-what-it-cant-see) has the limits, what it assumes and the larger gaps known today, and [the guide](docs/internals/README.md)
how the analysis reaches its claims.

## What an application gets

With `"emit": ["zod", "mssql"]` in `haruspex.json`, `haruspex generate` writes the database module: `haruspex.zod.ts`, a schema
and a type for each procedure's parameters and results, and `haruspex.mssql.ts`, a function for each procedure over the
[mssql](https://www.npmjs.com/package/mssql) driver. A function takes a connection it doesn't own and the parameters by their
declared names, checks them against their declared types before anything is sent, so a value the database would silently
cut or round is caught first ([decision 0054](docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md)),
and returns what comes back checked and typed: the result itself, or, for a procedure that also has `OUTPUT` parameters or
return codes, or several result sets, an object naming each.

Queries the application keeps in its own `.sql` files get the same: a function each, named for its file, with its parameters'
types inferred from how the query uses them ([an example](#a-query-file-over-the-same-tables)).

The functions belong on the server, since they take the connection and its credentials; the schemas and types, in their own
file, may go to the browser, unless a procedure of theirs has a [binary value](docs/database-module.md#two-files). [The database module](docs/database-module.md) has the detail: dates, return shapes and
`serverOnly` for Next.js.

The generated types are the database's, not the application's: [the application's own types](docs/layers.md) shows the thin
step, written by hand on them, where an absent list becomes empty, a figure gets its unit and the database's names stop.

## Quick start

`haruspex init` finds the database's files and writes a starter `haruspex.json`; `haruspex generate` writes the schemas and
types, and with `"emit": ["zod", "mssql"]` in that file the functions too. Run again after a change to the database, it says
what changed, and nothing else (an invented kennel database, after a column was made nullable and a procedure added):

```text
$ haruspex generate
haruspex: 3 procedures, 1 unknown. Wrote src/db/haruspex.ir.json and src/db/haruspex.zod.ts.
4 changes since the last run:
  + kennel.count_dogs: added
  ~ kennel.get_dog results[0][].name: became nullable
  ~ kennel.list_dogs results[0][].name: became nullable
  ~ kennel.list_dogs results[0][].name: presence changed from always to omitted-when-null
1 unknown, as before (--verbose lists them).
```

When nothing changed, that is one line: `haruspex: nothing changed since the last run: 3 procedures, 1 unknown (--verbose lists them).` In CI,
`haruspex check` fails when the module in the output folder, the one committed, would change, or when what a selected procedure
returns is unknown and not declared, with annotations in GitHub Actions; [the command line](docs/command-line.md) has the rest. Keep the output folder out of your formatter: in `.prettierignore`, or as an
exclusion in Biome's `files.includes` (`"includes": ["**", "!src/db"]` for `src/db`). Otherwise a formatter (Prettier, Biome,
an editor's format on save) restyles the generated files, and `haruspex check` then fails, since it compares each file with
what haruspex writes.

With haruspex built ([Install](#install)) and run as [the command line](docs/command-line.md) says, the essentials, read in order, give a working setup:
[five minutes with AdventureWorks](docs/quick-start.md), from a fresh clone to the schemas and the function for one of the
sample's procedures; [the database module](docs/database-module.md), how an application calls them;
[the application's own types](docs/layers.md); [the example application](examples/greenhouse/README.md), which calls its
procedures through the functions haruspex wrote for it; and the essentials of [the configuration](docs/configuration.md) and
[the command line](docs/command-line.md), for your own database. [The documentation's index](docs/README.md) lists them, and
says what every other page is for.

## Examples on Microsoft's sample databases

Each example is written for this page over the real tables of a Microsoft sample kept in
[`tests/corpus`](tests/corpus/README.md). A test fails if the code shown differs from what haruspex writes, and the
differential tests call each through its generated function on SQL Server and check what comes back against the claims.

### An order with its lines, from WideWorldImporters

```sql haruspex-example WideWorldImporters
CREATE PROCEDURE Website.GetOrder
    @OrderID int
AS
SET NOCOUNT ON;

SELECT o.OrderID AS id,
       o.OrderDate AS orderDate,
       o.ExpectedDeliveryDate AS expectedDelivery,
       o.CustomerPurchaseOrderNumber AS purchaseOrderNumber,
       sp.FullName AS [salesperson.name],
       sp.EmailAddress AS [salesperson.email],
       (SELECT ol.Description AS description,
               ol.Quantity AS quantity,
               ol.UnitPrice AS unitPrice,
               si.StockItemName AS [stockItem.name],
               si.Brand AS [stockItem.brand],
               si.IsChillerStock AS [stockItem.chilled]
        FROM Sales.OrderLines AS ol
        JOIN Warehouse.StockItems AS si ON si.StockItemID = ol.StockItemID
        WHERE ol.OrderID = o.OrderID
        ORDER BY ol.OrderLineID
        FOR JSON PATH) AS lines
FROM Sales.Orders AS o
JOIN Application.People AS sp ON sp.PersonID = o.SalespersonPersonID
WHERE o.OrderID = @OrderID
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
```

What haruspex writes for it, the module's header left out:

```ts haruspex-zod
export const GetOrderSalespersonSchema = z.object({
  name: z.string().max(50),
  email: z.string().max(256).optional(),
})
export type GetOrderSalesperson = z.infer<typeof GetOrderSalespersonSchema>

export const GetOrderLineStockItemSchema = z.object({
  name: z.string().max(100),
  brand: z.string().max(50).optional(),
  chilled: z.boolean(),
})
export type GetOrderLineStockItem = z.infer<typeof GetOrderLineStockItemSchema>

export const GetOrderLineSchema = z.object({
  description: z.string().max(100),
  quantity: z.int32(),
  /** decimal(18,2) runs from -9999999999999999.99 to 9999999999999999.99, which JavaScript reads as the nearest doubles. */
  unitPrice: z.number().min(-10000000000000000).max(10000000000000000).multipleOf(1e-2).optional(),
  stockItem: GetOrderLineStockItemSchema,
})
export type GetOrderLine = z.infer<typeof GetOrderLineSchema>

export const GetOrderRowSchema = z.object({
  id: z.int32(),
  orderDate: z.iso.date(),
  expectedDelivery: z.iso.date(),
  purchaseOrderNumber: z.string().max(20).optional(),
  salesperson: GetOrderSalespersonSchema,
  /**
   * May be null: it is a subquery, which is null when it returns no rows (empty-subquery).
   * Left out when null, as FOR JSON, and JSON_OBJECT with ABSENT ON NULL, leave out a key whose value is null.
   * To change it: if the data rules it out, declare it in the config file with "nullable": false and why.
   * Why: haruspex explain Website.GetOrder lines
   */
  lines: z.array(GetOrderLineSchema).min(1).optional(),
})
export type GetOrderRow = z.infer<typeof GetOrderRowSchema>

/** Website.GetOrder: its parameters, checked before anything is sent. */
export const GetOrderParamsSchema = z.strictObject({
  OrderID: z.int32().nullable(),
})
export type GetOrderParams = z.infer<typeof GetOrderParamsSchema>

/** Website.GetOrder: returns JSON, null when no rows match. */
export const GetOrderSchema = GetOrderRowSchema.nullable()
export type GetOrder = z.infer<typeof GetOrderSchema>
```

Each line has its reason in the SQL. `email`, `brand` and `purchaseOrderNumber` are optional rather than nullable, because
their columns allow NULL and `FOR JSON` leaves a null key out rather than writing `null`. `lines` has at least one item when
it is there, and is absent for an order with none, because a `FOR JSON` subquery over no rows is NULL, not `[]`. The
salesperson is always there: an inner join keeps only orders that have one. The whole result is one object or null, because
`WITHOUT_ARRAY_WRAPPER` is claimed as a single object, and no order may match.

And its function, after the helpers every module of functions begins with:

```ts haruspex-mssql
/**
 * Calls Website.GetOrder.
 * Its result may be absent: the query returns nothing when no rows match (no-rows).
 * Why: haruspex explain Website.GetOrder
 */
export async function getOrder(db: Queryable, params: types.GetOrderParams): Promise<types.GetOrder> {
  const p = await checked(GetOrderParamsSchema, params, (issues) => new ParameterError('Website.GetOrder', issues))
  const request = db.request()
  request.stream = false
  request.arrayRowMode = false
  request.input('OrderID', sql.Int, p.OrderID)
  const response = await request.execute('[Website].[GetOrder]')
  const sets = response.recordsets as unknown as readonly unknown[]
  if (sets.length < 1) throw new ResultError('Website.GetOrder', 'the results', [{ message: `Expected at least one result set, received ${String(sets.length)}` }])
  const result = await checked(GetOrderSchema, readJson(sets[0], (message) => new ResultError('Website.GetOrder', 'the results', [{ message }])), (issues) => new ResultError('Website.GetOrder', 'the results', issues))
  return result
}
```

### A query file over the same tables

An application's own query, kept in `sql/getOrderLines.sql` and named in `haruspex.json` by `"queries": "sql"`:

```sql haruspex-query WideWorldImporters sql/getOrderLines.sql
SELECT ol.OrderLineID AS id,
       ol.Description AS description,
       ol.Quantity AS quantity,
       si.Brand AS brand
FROM Sales.OrderLines AS ol
JOIN Warehouse.StockItems AS si ON si.StockItemID = ol.StockItemID
WHERE ol.OrderID = @OrderID
ORDER BY ol.OrderLineID;
```

```ts haruspex-zod
export const GetOrderLinesRowSchema = z.object({
  id: z.int32(),
  description: z.string().max(100),
  quantity: z.int32(),
  brand: z.string().max(50).nullable(),
})
export type GetOrderLinesRow = z.infer<typeof GetOrderLinesRowSchema>

/** sql/getOrderLines.sql: its parameters, checked before anything is sent. */
export const GetOrderLinesParamsSchema = z.strictObject({
  OrderID: z.int32().nullable(),
})
export type GetOrderLinesParams = z.infer<typeof GetOrderLinesParamsSchema>

/** sql/getOrderLines.sql: returns rows. */
export const GetOrderLinesSchema = z.array(GetOrderLinesRowSchema)
export type GetOrderLines = z.infer<typeof GetOrderLinesSchema>
```

`@OrderID` is declared nowhere: compared with `ol.OrderID`, it takes that column's type, `int`. `brand` is nullable here
rather than optional: a row holds a NULL as `null`, where `FOR JSON` leaves the key out. The function sends the file's text through
`sp_executesql`, after the two options it was read with, declaring the parameter as it was typed:

```ts haruspex-mssql
/** Runs the query file sql/getOrderLines.sql. */
export async function getOrderLines(db: Queryable, params: types.GetOrderLinesParams): Promise<types.GetOrderLines> {
  const p = await checked(GetOrderLinesParamsSchema, params, (issues) => new ParameterError('sql/getOrderLines.sql', issues))
  const request = db.request()
  request.stream = false
  request.arrayRowMode = false
  request.input('stmt', sql.NVarChar(sql.MAX), 'SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SELECT ol.OrderLineID AS id,\n       ol.Description AS description,\n       ol.Quantity AS quantity,\n       si.Brand AS brand\nFROM Sales.OrderLines AS ol\nJOIN Warehouse.StockItems AS si ON si.StockItemID = ol.StockItemID\nWHERE ol.OrderID = @OrderID\nORDER BY ol.OrderLineID;\n')
  request.input('params', sql.NVarChar(sql.MAX), '@OrderID int')
  request.input('OrderID', sql.Int, p.OrderID)
  const response = await request.execute('sys.sp_executesql')
  const sets = response.recordsets as unknown as readonly unknown[]
  if (sets.length < 1) throw new ResultError('sql/getOrderLines.sql', 'the results', [{ message: `Expected at least one result set, received ${String(sets.length)}` }])
  const result = await checked(GetOrderLinesSchema, readRows(sets[0]), (issues) => new ResultError('sql/getOrderLines.sql', 'the results', issues))
  return result
}
```

```ts haruspex-call
import { getOrderLines } from './db/haruspex.mssql'

const lines = await getOrderLines(pool, { OrderID: 42 })   // the order's lines, typed and checked
```

### A bill of materials as a tree, from AdventureWorks

A function that calls itself builds a tree of any depth, and haruspex types it as a recursive schema:

```sql haruspex-example AdventureWorks
CREATE FUNCTION Production.GetComponents(@ProductAssemblyID int)
RETURNS nvarchar(max)
AS
BEGIN
    RETURN (
        SELECT b.PerAssemblyQty AS quantity,
               b.UnitMeasureCode AS unit,
               p.ProductID AS [product.id],
               p.Name AS [product.name],
               p.ProductNumber AS [product.number],
               p.StandardCost AS [product.standardCost],
               JSON_QUERY(Production.GetComponents(p.ProductID)) AS components
        FROM Production.BillOfMaterials AS b
        JOIN Production.Product AS p ON p.ProductID = b.ComponentID
        WHERE b.ProductAssemblyID = @ProductAssemblyID
          AND b.EndDate IS NULL
        ORDER BY p.ProductID
        FOR JSON PATH);
END
GO
CREATE PROCEDURE Production.GetProductTree
    @ProductID int
AS
SET NOCOUNT ON;

SELECT p.ProductID AS id,
       p.Name AS name,
       p.ProductNumber AS number,
       JSON_QUERY(Production.GetComponents(p.ProductID)) AS components
FROM Production.Product AS p
WHERE p.ProductID = @ProductID
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
```

```ts haruspex-zod
export const GetComponentsNodeProductSchema = z.object({
  /** Primary key for Product records. */
  id: z.int32().describe("Primary key for Product records."),
  /** Name of the product. */
  name: z.string().max(50).describe("Name of the product."),
  /** Unique product identification number. */
  number: z.string().max(25).describe("Unique product identification number."),
  /**
   * Standard cost of the product.
   * money runs from 0 to 922337203685477.5807, which JavaScript reads as the nearest doubles.
   */
  standardCost: z.number().min(0).max(922337203685477.6).multipleOf(1e-4).describe("Standard cost of the product."),
})
export type GetComponentsNodeProduct = z.infer<typeof GetComponentsNodeProductSchema>

export const GetComponentsNodeSchema = z.object({
  /** Quantity of the component needed to create the assembly. */
  quantity: z.number().min(1).max(999999.99).multipleOf(1e-2).describe("Quantity of the component needed to create the assembly."),
  /**
   * Standard code identifying the unit of measure for the quantity.
   * nchar(3) is exactly 3 UTF-16 code units, which is 2 to 3 code points.
   */
  unit: z.string().min(2).max(3).describe("Standard code identifying the unit of measure for the quantity."),
  product: GetComponentsNodeProductSchema,
  /**
   * May be null: it is a subquery, which is null when it returns no rows (empty-subquery).
   * Left out when null, as FOR JSON, and JSON_OBJECT with ABSENT ON NULL, leave out a key whose value is null.
   * Why: haruspex explain GetComponentsNode components
   */
  get components() { return z.array(GetComponentsNodeSchema).min(1).optional() },
})
export type GetComponentsNode = z.infer<typeof GetComponentsNodeSchema>

export const GetProductTreeRowSchema = z.object({
  /** Primary key for Product records. */
  id: z.int32().describe("Primary key for Product records."),
  /** Name of the product. */
  name: z.string().max(50).describe("Name of the product."),
  /** Unique product identification number. */
  number: z.string().max(25).describe("Unique product identification number."),
  /**
   * May be null: it is a subquery, which is null when it returns no rows (empty-subquery).
   * Left out when null, as FOR JSON, and JSON_OBJECT with ABSENT ON NULL, leave out a key whose value is null.
   * To change it: if the data rules it out, declare it in the config file with "nullable": false and why.
   * Why: haruspex explain Production.GetProductTree components
   */
  components: z.array(GetComponentsNodeSchema).min(1).optional(),
})
export type GetProductTreeRow = z.infer<typeof GetProductTreeRowSchema>

/** Production.GetProductTree: its parameters, checked before anything is sent. */
export const GetProductTreeParamsSchema = z.strictObject({
  ProductID: z.int32().nullable(),
})
export type GetProductTreeParams = z.infer<typeof GetProductTreeParamsSchema>

/** Production.GetProductTree: returns JSON, null when no rows match. */
export const GetProductTreeSchema = GetProductTreeRowSchema.nullable()
export type GetProductTree = z.infer<typeof GetProductTreeSchema>
```

`quantity` is at least 1 and `standardCost` at least 0 from the sample's `CHECK` constraints, `name` is at most 50 characters
from its alias type `Name`, and `unit` is exactly three UTF-16 code units because `nchar(3)` arrives padded. Zod counts code
points, of which a character outside the Basic Multilingual Plane (an emoji) is one but takes two code units, so it checks two
to three.

[The harvest](docs/corpus-harvest.md) measures more databases; [what haruspex models](docs/coverage.md) lists every construct.

## Advanced features

What some projects need, each a line here; [the documentation's index](docs/README.md#advanced-features) says which situation
each is for.

- **Separate deployments:** types that work against both databases, and a check of the running application ([a baseline](docs/command-line.md#checking-against-a-baseline)).
- **The callers' session:** more claims when connections set `ANSI_WARNINGS` or hold `UNMASK` ([`session`](docs/configuration.md#the-callers-session-session)).
- **Dynamic SQL:** results declared where the project can't show them ([declared results](docs/configuration.md#declared-results-results)).
- **Names of your own:** a call's results named and typed where it is made, dynamic SQL included ([`WITH RESULT SETS`](docs/database-module.md#naming-a-calls-results-with-with-result-sets)).
- **JSON columns:** JSON stored in a column, typed by a JSON Schema ([`columns`](docs/configuration.md#json-stored-in-a-column-columns)).
- **JSON parameters:** a document a procedure takes, typed by a JSON Schema ([`parameters`](docs/configuration.md#json-a-parameter-takes-parameters)).
- **JSON from CLR functions:** what a CLR function's value or column holds, typed by a JSON Schema ([`functions`](docs/configuration.md#json-a-clr-function-returns-functions)).
- **JSON Schemas in the database:** a column's, parameter's or CLR function's schema named in its scripts and DACPAC ([`haruspex.jsonSchema`](docs/configuration.md#naming-a-columns-schema-in-the-sql)).
- **REST services:** what a procedure reads from a service's reply, typed by a JSON Schema declared for its endpoint ([`endpoints`](docs/configuration.md#calls-to-rest-endpoints-endpoints)).
- **Overrides:** what the team knows and the database can't prove, and other names ([overrides](docs/configuration.md#overrides)).
- **Descriptions:** the database's descriptions under a name of its own ([`descriptions`](docs/configuration.md#descriptions-descriptions)).
- **A DACPAC built by another tool:** its key constraints, on your word ([`builds`](docs/configuration.md#a-package-built-by-another-tool-builds)).
- **Several source folders:** a database kept beside folders that aren't its own ([`source` as a list](docs/configuration.md#several-folders-source-as-a-list)).
- **Several modules:** a module per schema ([`split`](docs/configuration.md#splitting-the-output-into-modules-split)), or per plugin ([`check --all`](src/Haruspex.Cli/README.md)).
- **Why a type is what it is:** a field's derivation from the committed IR ([`explain`](docs/command-line.md#explain)).
- **Tools and CI:** the report as JSON, SARIF or GitHub annotations ([the formats](docs/command-line.md#formats)).
- **Valibot:** the same claims as Valibot schemas, which the functions take as they take Zod's ([the Valibot emitter](src/Haruspex.Emit.Valibot/README.md)).
- **Plain types:** the types without a validator, for an application that checks values elsewhere ([plain types](docs/configuration.md#plain-types)).
- **Other languages:** the same claims as one JSON Schema document ([the JSON Schema emitter](src/Haruspex.Emit.JsonSchema/README.md)).
- **A backend of your own:** a program that reads the IR and writes whatever code you need ([writing a backend](docs/writing-a-backend.md)).
- **The schemas alone:** for an application that calls the driver itself ([reading each result](docs/database-module.md#calling-the-driver-yourself)).
- **Every key accounted for:** a mapper the compiler stops when a row gains a key ([the mapping helper](docs/layers.md#a-mapper-that-accounts-for-every-key)).

## What it guarantees, and what it can't see

Every claim haruspex makes holds for every execution, given what it assumes and except in the known gaps listed below
(both after the run-time checks): a field it calls non-null is never null, and a bound is never exceeded. That makes its types an over-approximation, sometimes looser than intuition (`COUNT(*)` is nullable, because past
2,147,483,647 rows it returns NULL under session options the caller controls). When it can't prove a shape it says the shape
is **unknown, with a reason**, and never guesses. It can't see what isn't in the source: dynamic SQL, `EXEC @procedure`, CLR
and system procedures, and objects outside the project unless their DACPACs are given; a config file can declare their
results. Nor can it see the caller's session `SET` options, unless `session` in `haruspex.json` declares them
([decision 0038](docs/decisions/0038-the-callers-session-is-declared.md)).

Nor can it see what JSON stored in a column holds: another application, an import or a script run by hand may have written
it, so it is typed only when declared ([decision 0017](docs/decisions/0017-stored-json-is-typed-only-by-declaration.md)). A
JSON Schema file declares it once, for the column:

```jsonc
"columns": { "shop.orders.settings": { "jsonSchema": "schemas/order-settings.schema.json" } }
```

The declaration is part of the column's type, so it goes wherever the column's value goes, through views, functions, variables
and temporary tables: read plainly, the column is a string the generated code parses and checks against the schema, and through
`json_query` it is that JSON, nested as JSON; a path into it (`JSON_VALUE(c, '$.address.city')`, `json_query` with a path,
`OPENJSON`) is typed from the schema a step at a time, nullable where a step may find nothing. It is a claim about every writer there ever was, checked at run time like any other
([the configuration](docs/configuration.md#json-stored-in-a-column-columns)).

The more the database declares, the more the types say: a `CHECK` constraint becomes a value set or a range, and a key a
query filters on in full means at most one row. A masked column is the exception: a caller without `UNMASK` reads its mask,
which a `CHECK` doesn't bind, so of it, and of what is computed from it, only the type, nullability and greatest length are
claimed, unless the config file declares that the callers hold `UNMASK`
([the configuration](docs/configuration.md#the-callers-session-session)). Overrides in `haruspex.json` are for what a database
doesn't declare.

At run time the generated functions check both ends, so a wrong parameter or a result that no longer matches its schema
fails loudly, with an error saying which, rather than reaching the application's code; database errors stay the driver's.
[When a call fails](docs/database-module.md#when-a-call-fails) says how to tell them apart.

**What it assumes.** No source can show these, so haruspex assumes them. Each says what goes wrong where it doesn't hold, and how
to check it where a query can.

*How the definitions were created*

- **The database is the one the project deploys**, changed since only by the project's own code. So a `CHECK` constraint is a
  claim only while SQL Server trusts it: a bulk load from outside the project skips the constraint and leaves it untrusted, as
  `ALTER TABLE … NOCHECK` run by hand does. The `bcp` utility, .NET's SqlBulkCopy and the Node driver's bulk load all do so unless
  told to check constraints, and so does a `BULK INSERT` without `CHECK_CONSTRAINTS` run outside the project's code.
  `SELECT name FROM sys.check_constraints WHERE is_not_trusted = 1` lists any such constraint.
- **Every script deploys without an error**
  ([decision 0080](docs/decisions/0080-the-last-definition-in-a-script-stands.md)). A statement the server refuses leaves the
  definition that stood before it, and haruspex describes the one in the script. The same goes for a `CREATE` that a script skips by a `RETURN` or a
  `GOTO`. A database that already has a procedure or a trigger the script creates may run it before that `CREATE` fails, and it may
  undo a key the script adds. A script's guard, a `SET NOEXEC ON` under an `IF` or in a `CATCH`, is
  assumed not to have stopped it: a database where it did wasn't deployed whole. A `RETURN`, `GOTO` or `THROW` under an `IF` counts all the same, and
  the keys the script adds after it in its batch are not claimed.
- **Each script runs on a connection of its own**, as `sqlcmd` runs one file. A transaction that a script leaves open is then rolled back where the script ends, so what it defined
  there is unknown ([decision 0264](docs/decisions/0264-a-definition-counts-only-where-it-is-surely-committed.md)). Where every script runs on one connection, a later script may commit it, and a script that leaves one open takes the
  definitions of those after it with it. The same happens to what a script defines after it runs a procedure inside `TRY`, or fires a trigger, that leaves a transaction open: haruspex doesn't follow that.
- **DDL built at run time keeps the project's definitions true.** What the project's code does to its definitions counts wherever it
  is written: a body, a query file, a script, and dynamic SQL written as literals, the commands of `sp_MSforeachtable` included. A
  `DROP`, `CREATE`, `sp_rename` or `NOCHECK` in a string built when the procedure or the script runs has no text to read, so haruspex assumes it changes nothing a claim rests on. Nor does it look for a
  `ROLLBACK` or a `BEGIN TRAN` in such a string, which may take back a key or a definition that the script made before it.
  It assumes the same of a string that is a SQLCMD variable alone, `EXEC ('$(Command)')`
  ([decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)). The same goes for a body's
  `sp_rename` whose old name is in a variable ([decision 0255](docs/decisions/0255-what-a-script-renames-is-doubted-not-followed.md)). A test framework that fakes
  a table, as tSQLt's FakeTable does, makes claims untrue for the length of a test.
- **Views and inline functions are refreshed when they are deployed, and columns are deployed in their declared order**, as
  SqlPackage does ([decision 0047](docs/decisions/0047-a-star-is-bound-against-the-tables-the-project-defines.md)).
- **In a folder of scripts, a definition is created with `ANSI_NULLS` and `QUOTED_IDENTIFIER` on**, unless its own script sets one
  off before it. A definition keeps both settings from its creation
  ([the guide](docs/internals/02-the-inputs-and-the-model.md#a-script-becomes-the-model-in-three-steps)). The ODBC `sqlcmd` turns
  `QUOTED_IDENTIFIER` off unless it is run with `-I`, and a procedure created so reads `"state"` as the text `state`, not as the
  column. Run it with `-I`, or write the `SET` in the script. This lists what was created with either off:
  `SELECT OBJECT_NAME(object_id) FROM sys.sql_modules WHERE uses_quoted_identifier = 0 OR uses_ansi_nulls = 0`.
- **In a folder of scripts, a name written without its schema is in `dbo`.** A script run by a user with another default schema
  creates its table there, so another table than the one described may be the one a procedure reads.
- **A SQLCMD variable's value stands in its place as one expression.** A value that ends the statement could turn it into any
  other ([decision 0046](docs/decisions/0046-a-sqlcmd-variable-in-a-body-is-unknown.md)). In a name it is a part of one name, such as a
  schema's or a table's, and not `dbo.stock`. The one exception is `sp_rename` of a column or an index, where a variable in
  the last part of the name may hold the table's name too
  ([decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)).
- **A DACPAC named in `builds` was built from a project**, so its primary keys and unique constraints are enforced. Without it,
  only a package Microsoft.Build.Sql or SSDT built keeps them: an extract can't say whether a constraint's index is disabled
  ([decision 0120](docs/decisions/0120-an-extract-s-key-constraints-are-no-key.md)). A package built for a warehouse (Azure
  Synapse, Fabric Warehouse) enforces none, `builds` or not, so none of its keys is claimed, and a key a script declares
  `NOT ENFORCED` is none either ([HAR1026](docs/diagnostics/HAR1026.md)).

*The database's settings*

- **The database has the collation and the compatibility level that its project, package or config file gives.** Publishing with
  SqlPackage's defaults changes neither in a database that exists, and gives a new one the project's collation but the server's
  own level. A column without `COLLATE` takes the database's collation, so where that ignores accents a `CHECK` that lists `'low'`
  admits `'lów'`, which the generated type refuses. To check, run
  `SELECT collation_name, compatibility_level FROM sys.databases WHERE name = DB_NAME()`. Where they differ, correct the project's
  `DefaultCollation` or `CompatibilityMode`, or publish with
  `/p:ScriptDatabaseCollation=True` and `/p:ScriptDatabaseCompatibility=True`.
- **Where the project records no collation, it is one that settles ASCII names one way or the other**, ignoring case or by it,
  and so is the server's, which no project records. A name is otherwise compared as its collation compares it: the database's
  for columns and objects, the server's for variables and temporary tables, and only a space at a name's end counts for nothing.
  A reference the collation may take for more than one name is unknown, naming the collation
  ([decision 0220](docs/decisions/0220-names-are-compared-as-the-collation-compares-them.md)). A collation that ignores accents
  takes a letter for its base (`á` for `a`) only where every such collation of its designator and version does on SQL Server, as
  observed on 2022 and 2025; each collation version is assumed to compare as it does there
  ([decision 0226](docs/decisions/0226-accents-are-folded-as-each-collation-folds-them.md)). Two names in one namespace that
  differ only in case (`[Code]` and `[code]` in one table) stop the run with an error
  ([decision 0119](docs/decisions/0119-names-that-differ-only-in-case-are-an-error.md)).
- **The database compares its names as its source or [`catalogCollation`](docs/configuration.md#the-collation-of-the-databases-names-catalogcollation)
  says.** Most sources don't say, and then haruspex takes one name for another only where each collation the database may have for
  its names does ([decision 0248](docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md)). That was
  observed on SQL Server 2025 alone. To check, run
  `SELECT collation_name, catalog_collation_type_desc FROM sys.databases WHERE name = DB_NAME()`.
- **No query's optimiser level is set where the source doesn't show it.** A `USE HINT` that names a level is read. A Query Store hint
  or a plan guide that names one can't be seen. With a level below 160, a `CASE` over JSON on `IS NOT NULL` may nest as JSON
  where text is claimed. A plan guide naming 150 or above in a database below 150 also inlines a scalar function, whose value may
  then decide a `CASE`, so a string may be cut where all of it is claimed; a Query Store hint doesn't. To list any, run
  `SELECT hints FROM sys.plan_guides WHERE hints LIKE '%COMPATIBILITY_LEVEL%' UNION ALL SELECT query_hint_text FROM sys.query_store_query_hints WHERE query_hint_text LIKE '%COMPATIBILITY_LEVEL%'`.
- **No scan that the source doesn't show reads a row twice, or misses it, because another session moves the row, or gives its key to another, while the scan runs.** At `READ COMMITTED`,
  SQL Server's default level, a query that scans an index can pass a row, and meet it again when an `UPDATE` of a column the index
  is ordered by moves the row ahead of the scan. It meets another row in its place when a session deletes the row and inserts one with its key ahead of the scan, or gives the key to a row there. A row moved the other way is missed. So a query by a whole unique key can return
  two rows where haruspex claims at most one, and `WITHOUT_ARRAY_WRAPPER` then writes text that isn't JSON. The scan may be the
  optimiser's own choice. It was seen where the key is compared with another table's column, so no row, and no array of one item, is claimed by such a key, in a join, an `APPLY`, a subquery or a function.
  Some of these were never seen to repeat a row, and [the claim is given up all the same](docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md): a scalar function that reads a table under an aggregate, or `WITH INLINE = OFF`; a subquery that names the key in a condition
  that doesn't fix it, such as `s.code + 0 = p.code`; one over a recursive CTE, a `DISTINCT` or a `UNION ALL` with a lookup in it; an aggregate over `OPENJSON` joined by a key; one that reads a view, a CTE, a derived table or a function beside any other source; and one over a view or a function with a hint inside it, even a `COUNT(*)`. A lookup in a subquery that reads `NOLOCK` or at `READ UNCOMMITTED`
  loses its bound too, for what a page split may do to it, which the tests don't observe.
  It was also seen where the key is compared with a variable or a literal, over a table that has a columnstore index or that an indexed view reads, and there haruspex claims no row by a key that isn't clustered, nor by one that is where the view reads another table too, but in a plain lookup:
  a query of that table alone, with no subquery. In a plain lookup, and on other tables, the scan wasn't seen, and there haruspex assumes that the server
  seeks the key. A plan guide can make it scan all the same. A scan that a hint asks for is seen too, and drops the claims that rest on a
  key ([decision 0242](docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md)). `READ_COMMITTED_SNAPSHOT` helps only a read that then takes no locks:
  with it on, each such read tried at `READ COMMITTED` returned its one row. A read with `READCOMMITTEDLOCK` or `UPDLOCK`, or at
  `REPEATABLE READ`, takes locks all the same, and still missed a row. To check, run `SELECT is_read_committed_snapshot_on FROM sys.databases WHERE name = DB_NAME()`.
  A project can ask for the claims given up here by accepting the race, with [`"assume": { "scansFindEachKeyOnce": true }`](docs/configuration.md#what-you-accept-assume): this assumption then covers every scan but one that may read uncommitted data or history, and each generated file says so.
- **SQL Server 2025.** The rules are observed on the version the tests run, and an earlier one may differ
  ([which versions and compatibility levels, and what differs](docs/sql-server-versions.md)).

*The caller's session*

- **No caller reads uncommitted data.** A `NOLOCK` hint, or a level the procedure sets itself, is seen, and drops the claims that
  rest on a key or a `CHECK`; the level a caller sets is not
  ([decision 0016](docs/decisions/0016-visible-read-uncommitted-drops-key-claims.md)).
- **No other batch on the same connection writes a query file's temporary table while the file runs.** With MARS (multiple active result sets) on, two batches can run at once
  in one session and share its `#t`, so what is claimed of its columns and of how many rows it has could be untrue. The generated functions don't turn it on.
- **The caller's session sends each result whole, and no other.** `SET TEXTSIZE 10` cuts a `varchar(max)` value, or JSON in a column,
  to 10 bytes without an error. `SET FMTONLY ON` sends every result with no rows, even one of exactly one row, and `SET NOEXEC ON`
  sends none at all. `SET STATISTICS XML ON` adds a result set, the plan, after each query's own.
- **The caller's `ROWCOUNT` is 0**, for the JSON a parameter takes as inferred from what the procedure reads. The generated
  function's is; another caller's may stop a read before the item it would fail on
  ([decision 0181](docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)).
- **A query file runs with `ANSI_NULLS` and `QUOTED_IDENTIFIER` on.** It is no module, so it keeps no setting from a creation:
  its text runs under the session's options. It is read with both on, so `"code"` is a column, not the text `'code'`, and
  `c = @x` is never true of a NULL. Its generated function sets both on before the text, whatever the pool's options; a caller
  that sends the text itself must set them, or the claims may not hold
  ([decision 0221](docs/decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md)).

*Data and objects outside the project*

- **Another database whose DACPAC is given is deployed as that package declares it**
  ([decision 0042](docs/decisions/0042-a-table-of-another-database-is-read-as-its-package-declares-it.md)).
- **The project defines each table, view, synonym, sequence and function that a name without a schema may mean.** In a module of `arch`, `stock` is `arch.stock` where the
  database has it. Where the project defines only `dbo.stock`, haruspex reads that one. It doesn't where the project itself shows that there is an `arch.stock`: by an `ALTER TABLE` of it, a
  `CREATE INDEX` or a trigger on it, a foreign key that references it, or a view or an inline function that reads it by that name. No other statement counts, though it fails without the table too, as
  `TRUNCATE TABLE arch.stock` does ([decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)). To list each name that is in `dbo` and in
  another schema, run `SELECT name FROM sys.objects WHERE type IN ('U', 'V', 'SN', 'SO', 'IF', 'TF') GROUP BY name HAVING COUNT(*) > 1 AND MAX(IIF(schema_id = 1, 1, 0)) = 1`.
- **No DDL trigger on the server returns results for a procedure's DDL**, unless the project has the trigger. A procedure that runs
  `ALTER TABLE … CHECK CONSTRAINT`, `CREATE TABLE`, `ALTER FULLTEXT INDEX` or `DROP LOGIN` fires the DDL triggers for it. The project's
  are read; one `ON ALL SERVER` that isn't in the project can't be seen, and what it returns would arrive among the procedure's results
  ([decision 0216](docs/decisions/0216-a-ddl-trigger-counts-where-the-project-has-it.md)). `SELECT name FROM sys.server_triggers` lists any.
- **Every `INSTEAD OF` trigger is in the project.** One that is only in the database takes the row in place of the table, so
  `OUTPUT … INTO` gives the row the statement proposed, `NULL` in a `NOT NULL` column included, and haruspex describes the one the
  table would store ([decision 0246](docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md)).
  `SELECT OBJECT_NAME(parent_id), name FROM sys.triggers WHERE is_instead_of_trigger = 1` lists each with its table.
- **A stored `vector(n)` was written by something that checks its length.** Text, `json` and a parameter are checked on the way in. One read isn't:
  `OPENJSON(@p) WITH (x vector(2) '$.x')`, where `@p` is of the type `json`, may give an array of another length than 2, which SQL Server then
  stores in a `vector(2)` column, and the generated schema refuses the row. That read itself is unknown, and so is the `OUTPUT inserted` of the statement that stores
  what it gave. But haruspex doesn't follow a stored value to a later read, even one in the same procedure. To avoid it, read
  the document as text, `OPENJSON(CAST(@p AS nvarchar(max)))`, which checks it
  ([decision 0184](docs/decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md)).
- **No query reads 2^63 rows**, which is why a `SUM` of a decimal of at most 19 digits is claimed never to overflow
  ([the inference](src/Haruspex.SqlServer.Inference/README.md#sum-avg-and-the-statistical-aggregates)).

**Known gaps.** In each of these a claim can be wrong though the source shows why.

- **`FOR JSON … WITHOUT_ARRAY_WRAPPER` over a query not proved to return one row at most** is claimed as one object. Over two rows
  the server sends `{…},{…}`, which isn't JSON, so the generated function throws a `ResultError`. `json_query` and `OPENJSON` in the SQL itself read the
  first object and drop the rest without an error. Each such query gets a warning ([HAR2111](docs/diagnostics/HAR2111.md)), except where its text is
  put in an array, or may be, or is only tested. A query by a whole key gets none, and a scan that meets its row twice makes two of it all the same.
- **A columnstore index, an indexed view or a security policy that the source doesn't show**, because it was added on the server or by another project's scripts. Over a table with either of the
  first two, SQL Server can scan for a key that isn't clustered, or for any key where the view reads another table too, with no hint, where the query is more than a plain lookup of that table, such as one with a subquery over another table, or where a security policy on the
  table reads another. A row that another session moves meanwhile is then returned twice, or missed, after a guard that holds it too. Where the source shows the index or the view, haruspex claims no row by such a key; where it doesn't, the claim
  stays. `TOP (1)` keeps the row from being returned twice, and `HOLDLOCK` on the table keeps it from being missed too. To list the tables the server has with one, run
  `SELECT OBJECT_NAME(object_id) FROM sys.indexes WHERE type IN (5, 6)` and
  `SELECT DISTINCT d.referenced_entity_name FROM sys.sql_expression_dependencies AS d JOIN sys.indexes AS i ON i.object_id = d.referencing_id JOIN sys.views AS v ON v.object_id = i.object_id`.
- **A row-level security policy isn't followed.** A guard with `HOLDLOCK` proves that a row is there, and holds it. The policy can
  still hide that row from the next statement, when what its predicate reads has changed in between: the user, after an `EXECUTE AS` in
  the procedure itself, or a table that another session writes to. A value claimed never null is then NULL, and a result claimed to
  have exactly one row has none. A policy whose predicate looks up a value in a
  scalar subquery, by a key and a column of the table, can also give a row twice, by the same scan as such a subquery in the query itself.
- **A column encrypted with Always Encrypted** has the type it is declared with. A connection without column encryption, which is the
  `mssql` driver's default, reads it as `varbinary`.
- **A script that turns a check off and validates it again** has the check's claims back, though something the script runs may undo
  the validation without an error. It may leave a transaction open, so that the script's own `ALTER TABLE … WITH CHECK CHECK CONSTRAINT` is
  never committed, or roll the script's transaction back and begin another. It may run before the validation, or after it and before its
  `COMMIT`, or be a trigger that the validation itself fires. Where a procedure or a trigger of the project may do so, the claims are
  left out. These can do it too, and aren't taken into account:
  - SQL built at run time, as in `EXEC (@s)`
  - a module of another database, even one whose package the project references
  - a CLR module
  - a module that the project doesn't have, such as a trigger `ON ALL SERVER` that an administrator added

  SQL Server then doesn't trust the check, and a value can be outside the claimed set or range. The query above for constraints that
  aren't trusted lists it.

  No call is followed, so a script can also lose a check's claims to a procedure it doesn't run: where it runs one inside `TRY` before the
  validation and any procedure or trigger of the project has a `BEGIN TRAN`, and where it runs one between the validation and its `COMMIT` and any has a
  `ROLLBACK`. To keep the claims, run the procedure outside `TRY`, and validate after everything else that the script runs in that transaction
  ([decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md)).
- **A `FOR JSON` query that fails partway inside `TRY`**, where the `CATCH` doesn't throw, sends the JSON written before the error, and
  the call succeeds. The text doesn't parse, so the generated function throws a `ResultError` and no wrong value arrives. `THROW` in the `CATCH`
  makes it an error of the call.
- **A table that isn't there, though haruspex counts it as created**, can have a procedure over it said to be refused
  ([HAR2109](docs/diagnostics/HAR2109.md)) for an error of its own. The server creates the procedure, and it fails only when it runs.
  Nothing tells haruspex that the table is missing where the server is too old for a type or clause in it, where a DDL trigger rolls its
  `CREATE TABLE` back, where a script drops, renames or creates something by SQL built at run time or by a procedure it runs, or where a
  script's one `USE` names another database than the project's.
- **A view or function the server refuses for an error haruspex doesn't check**, such as a binary column of `FOR XML AUTO` over a table without a key (6831),
  counts as created. A procedure that reads it and has an error of its own can then be said to be refused, though the server creates it, and
  it fails only when it runs.

A case where a claim can be wrong because of how a database is set up, run or loaded,
and which needs a decision or a larger change before the code handles it, is listed here until it is handled. Not every bug
is: a rule of the analysis found wrong is fixed as a bug, in a change of its own, and isn't listed here.

On the two samples above, a test writes [the figures](docs/corpus-figures.md):

- **Typed 32 of 34 fields in AdventureWorks.**
- **Typed 197 of 198 fields in WideWorldImporters; the results of 22 of its 129 procedures can't be described, so they have no fields to count.**

[The harvest](docs/corpus-harvest.md) measures more databases; [what haruspex models](docs/coverage.md) lists every construct.

## Status and roadmap

**Pre-release.** The command line, the generated code and the IR (the record of what haruspex inferred) will change without
notice. Don't depend on it yet. From 1.0, [what an upgrade can change](docs/versioning.md) says what each kind of release may
change.

Available now, as well as procedures: **query files**, queries kept in the application's own `.sql` files
([the configuration](docs/configuration.md#query-files-queries)); and **declared JSON columns**, JSON stored in a column typed by
a JSON Schema ([the configuration](docs/configuration.md#json-stored-in-a-column-columns)).

Next: **packages**, rather than building from source.

Possible later, with no date: checking hand-written schemas against a procedure, and checking each consuming application
before a database change is deployed. Not planned: connecting to a database
([decision 0001](docs/decisions/0001-infer-from-source-never-a-live-database.md)), building SQL at run time, or an API over
the database.

## Install

From its first release, 0.1.0, haruspex is published on npm, with a native binary for each platform and no .NET runtime
needed ([how the packages work](packaging/npm/README.md)). Install it into the application that uses the generated module:

```sh
npm install --save-dev haruspex
npx haruspex --version
```

Until 0.1.0 is on npm, and for a build of a later commit, use [a preview](#a-preview-from-npm-tarballs) or build it from
source. Each release's binaries are also on its [GitHub Release](https://github.com/haruspex-tools/haruspex/releases), with
the licences of what they contain, a bill of materials and a provenance attestation for each.

To build it from source, which needs the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```sh
git clone https://github.com/haruspex-tools/haruspex.git
cd haruspex
dotnet build
```

If the build stops with NU1901, NU1902, NU1903 or NU1904, an advisory has been published against one of the packages haruspex is built with. Pull the latest
`main`, or set `NuGetAudit=false` in the environment to build the commit you have
([why it stops](CONTRIBUTING.md#building-and-testing)).

### A preview from npm tarballs

**This is a preview**, of a commit on `main` rather than a release, for trying a change before a release carries it. A CI
run that the maintainer starts by hand on `main` builds the packages as tarballs and keeps them for 30 days as its artifact
`haruspex-npm`: the command, `haruspex-0.0.0-preview-<commit>.tgz`, and a binary for each platform, with the licences of what
it contains, `haruspex.tools-<platform>-0.0.0-preview-<commit>.tgz`, where the platform is `linux-x64`, `linux-arm64`,
`darwin-arm64`, `darwin-x64` or `win32-x64`. Only those runs' tarballs are the project's. Every other run keeps its tarballs a
day, under a name of its own: `unreviewed-pr-haruspex-npm` for a pull request, built from code no one has reviewed, and
`ci-haruspex-npm` for any other run. There may be no preview: none has been started, or the last one's 30 days are up. Find the
latest successful run started by hand on `main`, with the `gh` CLI:

```sh
gh run list --repo haruspex-tools/haruspex --workflow CI --branch main --event workflow_dispatch --status success --limit 1
```

If it prints nothing, or the download below finds no artifact, there is no preview: [build it from source](#install) instead.
Otherwise, download the run's tarballs:

```sh
gh run download <run id> --repo haruspex-tools/haruspex --name haruspex-npm --dir haruspex-preview
```

To try it on one machine, install the command and the binary for that machine:

```sh
npm install --save-dev ./haruspex-preview/haruspex-0.0.0-preview-<commit>.tgz ./haruspex-preview/haruspex.tools-darwin-arm64-0.0.0-preview-<commit>.tgz
npx haruspex --version
```

In an application that others install too, or that CI installs with `npm ci`, keep the tarballs in the repository (say in
`vendor/haruspex`), install the command as before, and every platform's binary as optional, so that npm installs only the one
for the machine it runs on and the lock file covers them all:

```sh
npm install --save-dev ./vendor/haruspex/haruspex-0.0.0-preview-<commit>.tgz
npm install --save-optional ./vendor/haruspex/haruspex.tools-linux-x64-0.0.0-preview-<commit>.tgz ./vendor/haruspex/haruspex.tools-linux-arm64-0.0.0-preview-<commit>.tgz ./vendor/haruspex/haruspex.tools-darwin-arm64-0.0.0-preview-<commit>.tgz ./vendor/haruspex/haruspex.tools-darwin-x64-0.0.0-preview-<commit>.tgz ./vendor/haruspex/haruspex.tools-win32-x64-0.0.0-preview-<commit>.tgz
```

Then `npx haruspex generate` and `npx haruspex check` run it, and so does a package script (`"db": "haruspex generate"`). The
package holds the JSON Schema of `haruspex.json`, so the config file can name it as
`"$schema": "./node_modules/haruspex/haruspex.schema.json"`. The Linux binaries need glibc 2.34 or later, which CI checks;
[packaging/npm](packaging/npm/README.md) says what else they need of the processor.

pnpm installs the tarballs the same way (`pnpm add`). Yarn 1 can't: it looks for every optional dependency on the registry,
where a preview's are never published. Yarn 4 can when `package.json` names every platform's tarball in `resolutions` before the command
is added:

```jsonc
"resolutions": {
  "@haruspex.tools/linux-x64": "file:./vendor/haruspex/haruspex.tools-linux-x64-0.0.0-preview-<commit>.tgz",
  "@haruspex.tools/linux-arm64": "file:./vendor/haruspex/haruspex.tools-linux-arm64-0.0.0-preview-<commit>.tgz",
  "@haruspex.tools/darwin-arm64": "file:./vendor/haruspex/haruspex.tools-darwin-arm64-0.0.0-preview-<commit>.tgz",
  "@haruspex.tools/darwin-x64": "file:./vendor/haruspex/haruspex.tools-darwin-x64-0.0.0-preview-<commit>.tgz",
  "@haruspex.tools/win32-x64": "file:./vendor/haruspex/haruspex.tools-win32-x64-0.0.0-preview-<commit>.tgz"
}
```

and then `yarn add -D ./vendor/haruspex/haruspex-0.0.0-preview-<commit>.tgz`, with either of its linkers.

The application installs [Zod](https://zod.dev) 4.6.7 or a later 4.x, and [mssql](https://www.npmjs.com/package/mssql),
itself; the package declares that range of zod as an optional peer dependency. 4.6.7 is the least release the tests check, and
4.4.3 is known not to be enough: it counts a string's length in UTF-16 code units, so it refuses values a length declared in
code points allows. The tests compile
every generated module in strict mode with zod 4.6.7, mssql 12.7.14 and TypeScript 7.0.2. With `"valibot"` in `"emit"` in place
of `"zod"`, the application installs [Valibot](https://valibot.dev) 1.6.0 or a later 1.x instead, which the package declares as an
optional peer dependency too; 1.6.0 is the release the tests check, and compile the Valibot modules with.

## How it is built

This project is built by agentic engineering. AI coding agents write each change, in small slices, and a second agent reviews
each slice adversarially, trying to break its claims. A person decides what is built and merges every change. Each rule
haruspex relies on about SQL Server is observed on a real server by a test, and the code that relies on it names that test;
what no test can observe is [stated as an assumption](#what-it-guarantees-and-what-it-cant-see).
[The guide](docs/internals/README.md) explains how it works and why a static analyser is built this way, and
[the decision log](docs/decisions/README.md) records each decision with the alternatives.

## Who it is not for

- **Applications that own their schema.** An ORM such as EF Core, Prisma or Drizzle fits better: there the application
  owns the model, and here the database does.
- **Anyone wanting an API generated over the database**: Data API Builder, PostGraphile or Hasura.
- **Databases other than SQL Server.** [Other tools to consider](#other-tools-to-consider) says which databases each works with.
- **Code that builds its SQL at run time.** A typed query builder such as Kysely types it where it is built, and
  `kysely-codegen` writes its types from the database.
- **Databases with no project and no DACPAC.** Extract a DACPAC first, with SqlPackage's `/Action:Extract`. An extract can't
  say whether a primary key's or unique constraint's index is enabled, so its keys give no "at most one row"
  ([decision 0120](docs/decisions/0120-an-extract-s-key-constraints-are-no-key.md)); a package built from the project keeps them.
- **Anyone who needs a supported tool.** This is a personal open-source project with
  [no support commitment](SUPPORT.md).
- **Anyone who won't use code written by AI.** Better to know before you start.

## Other tools to consider

The question haruspex answers is what a query returns, for SQL Server. For other questions about your SQL, or for another
database, these may serve you better. Several work with databases haruspex doesn't read. Each is described from its own
documentation, as it stood in December 2026.

- **Follow a column through procedures, triggers and temporary tables:** [`tsql-lineage`](https://github.com/tarodo/tsql-lineage).
  It follows values through variables, cursors and dynamic SQL the code itself builds, lists its limits, and has a benchmark whose
  expected answers a real server confirms.
  *Databases:* SQL Server.
- **See what fails when a column is dropped, or what nothing uses:**
  [`static-sql-lineage`](https://github.com/piotr-yuxuan/static-sql-lineage). It answers from a folder of SQL in one command,
  reports what it couldn't trace, and documents the exceptions.
  *Databases:* Databricks, DuckDB, PostgreSQL, Redshift, Snowflake and SQL Server.
- **Compare two versions of a schema by how breaking each change is:** [InfoTracker](https://pypi.org/project/InfoTracker/). It
  grades each change, and writes column lineage in the open OpenLineage format.
  *Databases:* SQL Server, and the SQL that dbt compiles.
- **Let an agent map which objects depend on which:** [`sql-spider`](https://github.com/royashbrook/sql-spider). It is an agent
  skill, and its check passes once every object the SQL names has been found and all of them connect.
  *Databases:* SQL Server and SQLite.
- **Build an editor or a tool over SQL:** [`sqllens`](https://github.com/NiclasOlofsson/sqllens). It is a TypeScript library that
  reads unfinished SQL, infers types and follows columns, and leaves unknown what it can't derive.
  *Databases:* BigQuery, Databricks, DuckDB, MySQL, PostgreSQL, Redshift, Snowflake, SQL Server, SQLite and
  Trino, and [engines derived from them](https://github.com/NiclasOlofsson/sqllens#dialects).
- **Hold SQL to a set of rules:** [`T-SQL Analyzer`](https://github.com/ErikEJ/SqlServer.Rules). It has over 140 rules, and checks
  them in an editor, in a database project's build, at the command line or when an agent calls it.
  *Databases:* SQL Server and Azure SQL.
- **Get types for a TypeScript application's queries on PostgreSQL:** [PgTyped](https://github.com/adelsz/pgtyped). It types queries
  in `.sql` files and in the code.
  *Databases:* PostgreSQL.
- **Generate code from the queries you write:** [sqlc](https://sqlc.dev). It writes type-safe code in Go, Kotlin, Python and
  TypeScript, and in other languages through plugins.
  *Databases:* MySQL and PostgreSQL; for Go also SQLite, ClickHouse, DuckDB, Spanner and SQL Server, in beta.

Is yours missing, or described wrongly? Please open an issue.

## Licence

[Apache 2.0](LICENSE). Contributions are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md). Report a vulnerability
privately, as [SECURITY.md](SECURITY.md) says.
