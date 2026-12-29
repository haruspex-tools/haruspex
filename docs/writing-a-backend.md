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
  than the IR does. `readIr` knows what your version of the package knows, which may be more than your backend does
  ([when the IR changes](#when-the-ir-changes)) ([decision 0168](decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)).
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
   TypeScript, a `default` that assigns the type to a `const` of type `never` makes the compiler stop while a kind is left.
4. **An unknown is an unknown.** Write the target's widest type for it, with its reason beside it.
5. **Escape every text the database gives you**, names and descriptions alike. Either may hold a quote, a line break or `*/`, and what
   follows the end of a string or a comment is code, and runs. How to escape depends on the place:
   - in a JavaScript or JSON string in double quotes, `JSON.stringify` makes a text safe
   - in another language's string, or a template literal, use that language's own escapes, those of `${…}` and the like included
   - in a line comment, take out everything the language reads as a line break
   - in a block comment, break the closing mark too, as haruspex does by writing `*/` as `*\/`.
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

Whatever holds a type says whether the value may be null: a field's `nullable`, an array's
`itemsNullable`, a record's `valuesNullable`, a tuple element's `nullable`. Two kinds of type let a null through whatever their holder
says. Any JSON (`any-json` without `objectOrArray`) may itself be the JSON `null`, and an `unknown` claims nothing, so it doesn't
exclude null either: `rowFields` gives one, not nullable, for several columns without a name. The example writes `true` for both, which
no null fails. A field also says whether its key is always there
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

That holds only of a number `JSON.parse` made. In a rowset the mssql driver works a decimal out by arithmetic of its own, and one of
more than 15 digits may arrive past its bound: the greatest `decimal(16, 2)`, 99999999999999.99, arrives as 100000000000000,
and `Number` of its text is 99999999999999.98. So a check of a rowset leaves out the bounds of a decimal of more than 15 digits, and
says so, as haruspex's own Zod does.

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

## Check it against SQL Server

A backend can read every claim and still be wrong about a value: a `bigint` the driver hands over as a string, a column that is null
in one row of a thousand. The package holds what SQL Server returned for over 300 procedures of haruspex's own test databases, more than
700 runs in all, each procedure with its IR. `conformance` runs your backend over them, with no server and no network:

```js examples/backend/conformance.mjs
import { conformance } from "@haruspex.tools/ir/conformance";
```

It asks two things of a backend:

- **Accept what SQL Server returned**, and hand every key of it back. A result refused fails, with the run, the place and the
  value. So does a key or a row that went missing, and a null, a boolean, a number, a `Date` or bytes that came back as another.
- **Refuse what the IR excludes.** A backend that accepts anything would pass the first alone. So the kit also breaks one claim at a
  time in those same results: a null where the IR says never null, and a key left out that is always there. In a union, each
  variant's claims are broken in a row of that variant.

[`examples/backend/conformance.mjs`](../examples/backend/conformance.mjs) runs it over the backend above. `load` is given each
document, and the text of its file, and answers with a `check` made from what the backend wrote for it:

```js examples/backend/conformance.mjs
    return {
      check: (_, value) => {
        const returned = results.length === 1 ? [value] : value;
        const wrong = returned.findIndex((result, i) => predicates[`is${name}Result${i + 1}`]?.(result) === false);
        return wrong < 0 ? { value } : { issues: [{ message: `is${name}Result${wrong + 1} says no`, path: results.length === 1 ? [] : [wrong] }] };
      },
    };
```

`check` is given a procedure's one result, or a list of them when it returns several. It answers with the value it hands back, or
with `issues`, as the `validate` of a [Standard Schema](https://standardschema.dev) does, so a schema's own answer can be returned as
it is. A Promise is waited for. A `check` that throws, or answers with neither, fails.

`view` says what the value is. `"mssql"` is what that driver hands a Node application: a `Date`, a `Buffer`, JSON already parsed,
and a `decimal` as the driver works it out, which can be a last digit away from the nearest number, and so [past its bound](#a-number).
JSON is parsed only by a pool made with `parseJSON: true`, and there the value is `recordset[0]`. Without that option it is a row holding the text, which is empty when
no rows matched ([the database module](database-module.md) shows how to read both). One thing differs: a `varchar`
byte that its code page gives no character arrives from the driver as U+FFFD, and is a control character here.
`"json"` is the text of the results as JSON, with every digit the server wrote, for a backend whose code runs in another
language. There a number handed back as a bigint or as text must have all its digits; a JavaScript number may be the nearest one,
which is what `JSON.parse` gives. What `check` hands back in this view is values, not text: a backend that runs in another process
parses what that process wrote. Parsing the text the kit gave and handing that back would pass, and show nothing of your backend.
In both views, columns with no name share the key `""`, as that driver's `execute()` gives them, which haruspex's own functions call:
of several, it drops the nulls before the first value. On the driver's default back end, tedious, its `query()` and `batch()` keep them.

### What a target can't refuse

Where your target can't express a claim, `cannotRefuse` says why:

```js examples/backend/conformance.mjs
  cannotRefuse: ({ encoding, inJsonText }) => {
    if (encoding === "rowset") return "It writes no function for a rowset.";
    if (inJsonText) return "It checks JSON text only as a string.";
    return undefined;
  },
```

It is asked only about a value the backend accepted, and the report lists every place it answered for, so a fault can't hide behind
a reason. Read that list: each line is a claim of the IR that your output doesn't hold a value to. The example's report
begins:

```text
Passed: 351 procedures.
  762 of 762 runs' results accepted, with every key kept.
  1328 of 4328 values the IR excludes refused.
  3000 more accepted, which the backend says it can't refuse:
```

A run over no procedure fails, as does a backend that refuses nothing at all.

### What it doesn't check

A pass isn't a proof, and a passing report ends by saying so. The kit never sends:

- a value that breaks a bound, a length, a number of digits, a value set or a type, so a backend that writes none of those checks,
  or lets a string through for a number, still passes
- the greatest or least value of a `decimal` that the driver hands over past its bound, so a backend that refuses one still passes
- a list or a rowset with more or fewer items than `minItems`, `maxItems` or `cardinality` allows
- a null where `FOR JSON` would leave the key out
- a key that the type doesn't list.

Of the value a backend hands back, it doesn't compare the content of a string: one that came back as other text passes. Nor does it
compare a value turned into another form, such as a string made into a date, or a number written as text that isn't a number. An
`undefined` passes for a null, and an added key isn't reported.

It checks nothing a backend does with parameters, `OUTPUT` values or a return code. And the results are those of haruspex's test
databases, which show many of the IR's shapes and not every one.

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

`@haruspex.tools/ir/conformance` holds `conformance` and the types of its options and its report.

The types are generated from the IR's JSON Schema, with its descriptions as their comments. Some rules can't be said in a type,
such as "at least one item". The comment above the type names them, and `readIr` has checked them.

## When the IR changes

The package reads the versions its own version of haruspex reads, so take both from one release. `readableVersions` lists
them. Until 1.0 any release may change the format; from 1.0 a minor version only adds to it
([what an upgrade can change](versioning.md)). An addition may be a new kind of type, a new reason, or an optional property that weakens
what the others claim. A backend meets it when it takes a newer version of the package, whose `readIr` then reads documents the
backend wasn't written for.

The compiler shows only some of it. In TypeScript it stops at a `switch` whose `default` assigns the type to a `never` (rule 3,
above), and nowhere for a new optional property. So have the backend say which versions it was written for, and stop at any other. A document is
labelled with a new version only when it holds something that version added, so this refuses no document that holds nothing new. The
one exception is 1.0, which every document is labelled with from that release on, whatever it holds
([decision 0168](decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)):

```ts
const known: Record<IrDocument["irVersion"], true> = { "0.46": true, "0.47": true, "0.48": true, "0.49": true };
if (!Object.hasOwn(known, document.irVersion)) throw new Error(`This backend wasn't written for IR ${document.irVersion}.`);
```

The type of `known` also stops the compiler when a newer package adds a version. Read [the changelog](../src/Haruspex.Ir/README.md#changelog),
handle what the version added, then add its label. In JavaScript, the second line and a plain object do the same without the compiler.
