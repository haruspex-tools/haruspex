# Writing a backend

A *backend* turns haruspex's [IR](../src/Haruspex.Ir/README.md) into code: Zod schemas, as haruspex's own does, or whatever
your application needs, in whatever language. `haruspex generate` writes the IR to `haruspex.ir.json`, a file that holds every
claim haruspex made about every procedure and query, so a backend is a program that reads that file and writes another. It needs
no C#, no SQL and no change to haruspex.

This page is for a backend written in JavaScript or TypeScript, with the npm package that reads the IR. A backend in another
language can validate the file with [the IR's JSON Schema](../schemas/ir/README.md), and must keep the rules below as well
as the ones the specification says only a reader can check.

Before you write one, see whether you need it. [The JSON Schema haruspex writes](../src/Haruspex.Emit.JsonSchema/README.md) holds
the same claims about the values, and many languages have a generator that reads JSON Schema. A backend is worth writing when
what you want isn't a schema, or when you need what JSON Schema can't say: why a value may be null, which column it came from,
or its SQL type.

## The package

`@haruspex.tools/ir` holds the reader, the types of a document and the helpers every backend needs. It depends on nothing. It
isn't published yet: make it from a clone, and install the file it writes.

```sh
node packaging/npm/pack-ir.mjs --out .
```

## Read the file with `readIr`

Read a document with `readIr`, and never with `JSON.parse`:

```js examples/backend/predicates.mjs
const document = readIr(fs.readFileSync(process.argv[2], "utf8"));
```

There are three reasons:

- **`JSON.parse` changes the numbers.** The most a `decimal(38, 0)` holds is 38 nines, which the IR writes out in full. A JavaScript
  number can't hold it, so `JSON.parse` gives the double below it, 99999999999999997748809823456034029568. A backend that wrote
  those digits as a bound, in C#, Python or SQL, would refuse values the database may return. `readIr` gives each number that
  is a fact about a value as its text, `{ text: "99999999999999999999999999999999999999" }`, and the types say so, so the
  compiler stops you from using one as a number by accident. A count, such as a length, is a JavaScript number.
- **A file of another version must be refused.** `readIr` checks the version before anything else, and refuses one it doesn't
  read, newer or older. A backend that read on would miss a claim it doesn't know, and write code that says more or less
  than the IR does ([decision 0168](decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)).
- **A broken file must be refused.** `readIr` checks every rule of the format, those a JSON Schema can't say included, and
  throws an `IrFormatError` that names the place: `$.types.OrderRow.fields[2].type.ref is "Line", which names no type in
  $.types.` Past it, your code can rely on every reference and every flag.

## The rules a backend keeps

The rule haruspex keeps is [never to claim more than the engine guarantees](decisions/0002-unknown-with-a-reason-never-a-guess.md),
and to give a reason where it says unknown. Code written from the IR keeps that promise only if the backend does too.

1. **Claim only what your target checks or says.** Where the target can't say a claim exactly, write a wider one, never a narrower
   one. A wider check lets a wrong value through; a narrower one fails a correct call.
2. **Say what you widened, in the code you write.** A reader of the output can't tell a claim you dropped from one haruspex
   never made unless a comment says so. Go through every property of a type, not only those you use.
3. **Never drop a kind of type you don't handle.** End a `switch` over `type.kind` with every kind named, or with an error. In
   TypeScript the compiler tells you which kinds are left.
4. **An unknown is an unknown.** Write the target's widest type for it, with its reason beside it.
5. **Escape every name you write.** A column's name may hold a quote or a line break. `JSON.stringify` makes it safe inside a
   string, and nothing makes it safe in a comment but taking the line breaks out: what follows one is code, and runs.
6. **Write the same output for the same IR.** A document's parts are in a fixed order, so going through them in order is
   enough. Add no date and no path of your machine.

## A whole backend

[`examples/backend/predicates.mjs`](../examples/backend/predicates.mjs) is a backend in one file. For each JSON result it writes
a JavaScript function that says whether a value is what the database can return there. A test runs it, from the package as npm
would install it, on the IR of [the example application](../examples/greenhouse/README.md).

Run it with the package installed beside it:

```sh
node predicates.mjs haruspex.ir.json > checks.mjs
```

For the procedure `garden.get_plant`, it writes:

```js examples/backend/greenhouse.mjs
export const isGetPlantWaterLogItem = (value) =>
  isObject(value) &&
  (Object.hasOwn(value, "watered_at") && typeof value["watered_at"] === "string") &&
  (Object.hasOwn(value, "litres") && (typeof value["litres"] === "number" && value["litres"] >= 0 && value["litres"] <= 999.99));
```

### The types, in order

A document keeps its object types in `types`, by name, and everything else refers to them by that name. `typeGraph` gives the
names in an order in which each comes after the types it refers to, which many targets need:

```js examples/backend/predicates.mjs
for (const name of graph.dependenciesFirst) {
  if (graph.encodingsOf(name).has("json")) written.push(predicate(name, ["isObject(value)", ...fields(name)]));
}
```

A type may refer to itself, as the node of a tree does. No order puts such a type after itself, so `graph.isRecursive` says
which they are. The functions here call each other only once the module has loaded, so they need nothing more; Zod's schemas
need a getter there.

`encodingsOf` says how a type's values arrive. A *rowset* arrives as the driver makes it, where a `datetime2` is a `Date` and a `bigint`
a string; a *json* result is text that the caller parses. The same claim needs a different check in each. This example
writes only the JSON ones, and says so in its output for each rowset. How each SQL type arrives from the `mssql` driver is in
[the Zod emitter's README](../src/Haruspex.Emit.Zod/README.md).

### A type

One function goes through a type. Its `switch` names every kind the IR has, and stops at any other:

```js examples/backend/predicates.mjs
    case "unknown":
      notes.push(`${at}: unknown (${type.reason}), so any value passes.`);
      return "true";
```

```js examples/backend/predicates.mjs
    default:
      throw new Error(`${at} is of the kind ${type.kind}, which this backend doesn't know.`);
```

Nulls are never part of a type. Whatever holds the type says whether the value may be null: a field's `nullable`, an array's
`itemsNullable`, a record's `valuesNullable`, a tuple element's `nullable`. A field also says whether its key is always there
(`presence`): `FOR JSON` leaves out a key whose value is null, unless the query says otherwise.

### A number

This is where a backend is most likely to claim too much:

```js examples/backend/predicates.mjs
  // Number() rounds the bound as JSON.parse rounded the value, so a value within the bound stays within it. A value below an
  // exclusive bound may round to it, so each bound is written inclusive: wider than the claim, and never wrong.
  if (type.min !== undefined) checks.push(`${value} >= ${Number(type.min.value.text)}`);
  if (type.max !== undefined) checks.push(`${value} <= ${Number(type.max.value.text)}`);
```

The bounds are rounded here on purpose, because the value was: both went through the same rounding, which keeps their order. A
target that holds the value exactly, such as a `decimal` in C#, must take the bound from its text instead.

### A string, and a value set

A length counts UTF-16 code units, bytes or code points, and its `unit` says which. The example checks the first, which is a
JavaScript string's own `length`, and the last, which spreading the string gives, and notes a length in bytes.

A value set lists the values a `CHECK` constraint allows, and its `match` says whether the value that arrives is one of them as
written. Only `exact` promises that. Under a collation that ignores case, `'Open'` passes a constraint that lists `'open'`, so
a check of the list would refuse a value the database returned.

### A result

```js examples/backend/predicates.mjs
    // An absent JSON result reads as null, and so does a missing one.
    const checked = all([check(result.type, "value", name), ...length("value", fewestItems(result), mostItems(result))]);
    written.push(predicate(name, [orNull(checked, "value", result.mayBeAbsent || result.mayBeMissing)]));
```

A JSON result over no rows arrives with no value at all (`mayBeAbsent`), and a result whose statement may not run may not arrive
(`mayBeMissing`). `fewestItems` and `mostItems` give the bounds an array result has once those are accounted for. An object
whose `results` is `null` is one whose results haruspex can't list: that isn't the same as `[]`, which is a procedure that returns
none.

## What the package holds

| Export | What it is for |
|---|---|
| `readIr`, `IrFormatError` | Reading a document, and why one was refused. |
| `readableVersions`, `versionOf` | The versions `readIr` reads, and the version a file says it is. |
| `children`, `within`, `references` | The types directly inside a type, all of them at any depth, and the names it refers to. |
| `typeNamed`, `typeGraph` | The type a name refers to, and the order, the cycles and the encodings of them all. |
| `rowFields` | A row's fields as a driver that keys a row by column name gives them, its columns without a name included. |
| `fewestItems`, `mostItems` | How many items an array result has. |
| `isIdentifier`, `isReserved`, `isUnusableKey`, `isInheritedMember`, `pathKey` | Which names a TypeScript module can use for a binding or a key, and how the IR writes a key in a path. |
| `schemaName`, `parametersName`, `outputName`, `parameterKey` | The names haruspex's own modules use, for a module that stands beside one. |

The types are generated from the IR's JSON Schema, with its descriptions as their comments. Some rules can't be said in a type,
such as "at least one item". The comment above the type names them, and `readIr` has checked them.

## When the IR changes

The package reads the versions its own version of haruspex reads, so take both from one release. `readableVersions` lists
them. Until 1.0 any release may change the format; from 1.0 a minor version only adds to it
([what an upgrade can change](versioning.md)). An addition may be a new kind of type or a new reason, so a backend meets it
when it takes a newer version of the package: the compiler stops at each `switch` that doesn't name it.
