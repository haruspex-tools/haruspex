# Haruspex.Emit.Zod

Writes a [haruspex IR](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Ir/README.md) document as one TypeScript
module of [Zod 4](https://zod.dev) schemas: a schema and an inferred type for every named object type, every procedure's
results and every procedure's parameters.
It reads only the IR and knows nothing about SQL, which is what keeps it one emitter among several rather than the shape of
the IR.

## How data flows through it

Three stages, each with one job. The plan decides what the module declares, in what order and under what names, asking the
IR's type graph about references and cycles. The lowering turns each IR type into a small model of Zod expressions, records
that compare by value. The printer writes that model as TypeScript, and is the only part that knows TypeScript's syntax.
Why three stages, rather than text written as the IR is walked, is argued in the guide's chapter
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).

```mermaid
flowchart LR
    document["IrDocument"] --> typeGraph["IrTypeGraph"]
    document --> plan["TypeScriptPlanner: a TypeScriptPlan"]
    typeGraph --> plan
    options["ZodOptions: strip or strict objects"] --> plan
    plan --> lower["ZodLowering, TypeLowering and ParameterLowering: a ZodModule"]
    lower --> print["ZodPrinter, with TypeScriptHelpers and TypeScriptText"]
    print --> module["one TypeScript module"]
```

## Example

```csharp
var document = IrJsonReader.Read(File.ReadAllText("haruspex.ir.json"));
var emitted = ZodEmitter.Emit(document, new ZodOptions { Objects = ZodObjects.Strip });
if (emitted is Succeeded<string> { Value: var module })
    File.WriteAllText("haruspex.zod.ts", module);
```

What a module looks like is shown, procedure by procedure, in
[the guide's first chapter](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/01-the-shape-of-the-problem.md).

## What it guarantees

**It claims everything the IR states, and nothing more**
([decision 0005](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0005-claim-everything-the-engine-guarantees.md)).
Each fact the IR carries becomes a Zod check: lengths, integer and decimal ranges, decimal steps, exact
value sets as `z.enum` or `z.literal`, and whether a field may be null or absent. A fact the target can't hold exactly is
left out, and a note above the property says why, in one sentence; a fact many notes rest on is stated once, in the
module's header. For example, the driver may round a wide `decimal` in a rowset past its bounds, so they are left out. A
`bigint` from a rowset arrives from the driver as the string of its digits, so it is checked as text: the digits' form, then
the range, the type's or a CHECK's, compared exactly. In JSON it is a whole number in that range, each end read as
its nearest double. `FOR JSON` writes a float with sixteen digits, so the two greatest floats of either sign, from 1.7976931348623155e308,
arrive as a number past the range of a double. `JSON.parse` reads an infinity, which the schema refuses. A date or time in JSON is held to the form `FOR JSON` writes its type
in: seconds always, and a fraction of exactly its scale or none. A value set that is true only under the database's collation is a note, not an enum, because the value that
arrives may differ in case or trailing spaces. When the IR records the options the callers' sessions were declared to set
(`source.session`: `ansiWarnings`, `arithAbort`, `concatNullYieldsNull`, `numericRoundAbort`), the header says them too, since
the schemas are true only for callers that set them; with none declared, it says nothing, as nothing was assumed. So it is with a
declared compatibility level (`source.compatibilityLevel`), the packages declared builds (`source.builds`) and what the config file has the tool assume (`source.assumptions`).

What a value looks like depends on how it arrives, and the module follows what actually arrives:

- **In JSON** (`FOR JSON` and the JSON functions), SQL Server writes dates, times and GUIDs as strings in fixed formats, so
  they are validated strings (`z.iso.date()`, `z.iso.datetime(…)`, `z.guid()`). They are deliberately not converted to
  `Date`: a `date` has no time zone, and `new Date('2026-11-09')` is UTC midnight, the previous day west of Greenwich. A binary
  value is base64 text, padded, of the length its bytes take (`z.base64().length(44)` for `binary(32)`).
- **XML**, in either encoding, is its text, a string branded Xml (`z.string().brand<"Xml">()`), so that plain text isn't taken
  for it; it isn't parsed, since the server guarantees it is well formed and a parser would be a dependency. A parameter takes
  any string, which the server parses
  ([decision 0133](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md)).
- **A rowset's columns without a name** arrive under the one key `""`, as the mssql driver keys them, by the IR's reader
  convention (`IrKeyedRow`): one column as its own type, several whose first is never null as a `z.tuple` of each in order, and
  several whose first may be null as `z.unknown()`, since the driver drops a NULL before the first value. The comment above the
  key names the columns and says to alias them
  ([decision 0159](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md)).
- **In a rowset**, the types follow the default mapping of the [mssql](https://www.npmjs.com/package/mssql) (tedious)
  driver: dates and times as `Date`, `bigint` as a string, a binary value as a Node `Buffer` of its length
  (`z.instanceof(Buffer).check(z.maxLength(8000))` for `varbinary(8000)`), which is why a module that holds one in a rowset or a
  parameter compiles against Node's types, as the driver does
  ([decision 0082](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md)).
- **A procedure's `FOR JSON` result** is the document, as the mssql driver hands it over with its `parseJSON` option: `null`
  when no rows matched, an array as much as an object, and an array that arrives has at least one item
  ([decision 0048](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0048-an-absent-json-result-reads-as-null.md)).
- **JSON that arrives as text** (a `FOR JSON` result that wasn't embedded) stays a `string`, since that is what arrives,
  and the check parses it and validates its content against the inner schema.
- **Recursive types** (a tree built by a function that calls itself) use Zod 4's getter form, so the inferred type needs
  no casts.
- **Nothing is said twice, and every exported name is its own.** A shape several named types share is declared once, and
  each type is exported under its own name as that schema: under a name the config file gave one of them, or else as a
  constant the module doesn't export, named from a hash of its structure (`const shape3f2a9c = z.object(…)`), so no exported
  name depends on which procedure came first
  ([decision 0071](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0071-a-shared-shape-is-named-by-declaration-or-by-its-structure.md)).
  A check the schema already makes is not repeated:
  `z.int32()` rather than an `int`'s own bounds, and a union without a variant another one already accepts.
- **It passes a linter.** A number a double can't hold is written as the double JavaScript reads it as, which is the check
  it always was, and the tests lint every fixture's module with ESLint's recommended rules and typescript-eslint's strict and stylistic sets, so
  every helper states its return type.

**A procedure's results** are one schema under its name (`GetOrderSchema`, and its type `GetOrder`): its one result set's
schema, a `z.tuple` of several, or, when the config file names its sets, a `z.strictObject` with a property for each set, even
for one ([decision 0070](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)).
That object is strict whatever the `objects` setting, because the generated function builds it from exactly its sets, and the
JSON Schema of it has no other keys.
The types inside are named after the sets: `GetOrderLinesRow` for a set named `lines`.

**A procedure's parameters** are a strict schema of what may be sent (`GetOrderParamsSchema`, and its type `GetOrderParams`),
declared before its results' schema, whatever the `objects` setting: a key it doesn't know is an error
([decision 0009](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0009-parameters-are-strict.md)). Each value is
checked against its declared type's facts, because SQL Server cuts a longer string short and rounds a decimal of more places
without an error
([decision 0054](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md)):
a length in UTF-16 code units, an integer's and a decimal's range, a decimal's places. A date or time is an ISO 8601 string
of exactly the form its type holds, never a `Date`
([decision 0055](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md)):
a `Date` a rowset result handed over is sent back as its `toISOString()` without the `Z`, cut to the digits its type holds,
since a type without an offset would drop the `Z` without an error. A `bigint` is a safe integer, a JavaScript `bigint`, or the
string of digits a rowset hands over. A binary value is a `Buffer` of at most its length, fixed or not, since a shorter one is
padded; the driver refuses a plain `Uint8Array`.
A parameter accepts `null`, since a procedure can't declare one `NOT NULL`, unless the IR says a NULL argument fails every call
(`refusesNull`, IR 0.43): every path a NULL takes through the body ends in an error before the procedure does anything outside
itself, so refusing it at the client changes nothing the procedure would have done, and its schema leaves out `.nullable()`
([decision 0158](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)).
`ParameterLowering.Property` is the one place that reads it, and the generated function's argument, inferred from the schema,
follows. One with a default, or an `OUTPUT` one, may be left out, a refused one with a default too, since the server accepts that
call, unless the IR says that default is refused (`defaultRefused`, IR 0.45): the call then sends a NULL the procedure refuses, so the
schema leaves out `.optional()` as well, and the generated function binds it as one without a default
([decision 0161](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)).
The IR says it only of a refused parameter, so its absence says nothing of what a default is. A `json` one is a string. A
parameter declared to hold JSON takes the value; a number's declared bounds in it are checked exactly on the double a caller
passes, refusing it exactly when the declaration refuses the text `JSON.stringify` writes: `.min`, `.max`, `.gt` or `.lt` of the
bound where its nearest double is written as the bound, and otherwise `.min` or `.max` of the double inside it whose text the
bound allows, which a comment names. In a type a result shares, a declared bound is checked inclusive at its nearest double, as
any bound read from JSON. `pattern` is left to the server
([decision 0189](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md)).
A declared `multipleOf` is checked with `.refine` of `isMultipleOf`, a helper the module defines once, which reads the digits and
exponent of the text `JSON.stringify` writes as whole numbers and divides them as `bigint`, so nothing is rounded; Zod's
`.multipleOf` has a tolerance that takes 1.0500000000000003 as a multiple of 0.01. In a type a result shares, the step is a note
([decision 0194](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md)).
The places of a `decimal` or `money` value a caller sends are checked the same way, since the server rounds one with more without an
error; a result's, already the server's, with `.multipleOf`
([decision 0202](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md)).
Its range is checked exactly too, at the double inside the type's bound where no double is written as the bound, since a number past
the type by less than that is one the server changes or refuses; a result's is checked at the nearest double
([decision 0204](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md)).
A declared `integer` is checked whole with `.refine` of `Number.isInteger`, never `.int()`, which refuses a whole number past
2^53 that the declaration allows
([decision 0190](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)).
Where the parameter is of the `json` type, the text `JSON.stringify` writes is checked with `.refine` of `jsonTypeChanges`, a helper
the module defines once, which refuses a number the type would change or refuse: one below 1e-6 of more than 10
decimal places (the type rounds it to 10), one past 1e28 (error 1007), and one that lies halfway between two doubles and that the type reads as
the other, such as `3.8e+22`. It works out what the type keeps and compares
([decision 0214](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md)).
It reads the text, so it sees every number sent, and the issue
is the parameter's; its verdict was the server's on every double tried. Where the content may pass one of the type's other limits (a scalar
at the top, more than 128 levels of nesting or a key of more than 7998 bytes), as an open object or a part of any JSON may, the same
`.refine` calls `jsonTypeRefuses` too, the helper for text a caller writes
([decision 0210](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md)). A `json` parameter without content is text the caller
writes, checked with `.refine` of another such helper, `jsonTypeRefuses`, for what SQL Server was observed to refuse: text that isn't
JSON, a scalar at the top, more than 128 levels of nesting, a key of more than 7998 bytes, a number of more than 128 characters, and
one past 1e28 with an exponent or in more than 38 digits. It refuses nothing the server was seen to take, and the server may refuse
text it lets through. Its note says what the type changes without an error
([decision 0195](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md),
[decision 0203](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md)). A
`vector(n)` one takes the array, exactly n numbers each within the range a `real` keeps, and sends `JSON.stringify`'s text, so the
parameters' exported type is `z.input`; a vector a result hands over is that text, which a caller passes on with `JSON.parse`
([decision 0188](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md)).

**A table-valued parameter** is an optional array of its table type's rows, never `null`, which the server refuses. A row's schema
is named after the type (`LineListRowSchema`) and declared once for every procedure that takes it, before the first: a strict
object of every column, in the type's order, each a required key checked as a parameter of the column's type, and `null` only
where the column takes it. A `json` or `vector(n)` column is checked and sent as a parameter of its type is: a
`vector(n)` column's array becomes `JSON.stringify`'s text, so the row's exported type is `z.input`, and a `json` column's text is
checked for what the server was observed to refuse, whose refusal, the parameter's own error and then 8061, would end the caller's
transaction
([decision 0196](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md)). A type no row can be sent in (an identity, computed or `rowversion` column) is `z.unknown()`, as its IR
parameter is
([decision 0076](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0076-a-table-valued-parameter-is-an-array-of-strict-rows-of-its-type.md)).

Objects strip unknown keys by default (`z.object`), so a database deployed ahead of its consumers can add a field without
breaking them
([decision 0008](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0008-objects-strip-unknown-keys-by-default.md)).
`ZodObjects.Strict` makes them `z.strictObject`. The setting governs the objects of results and named types only: the
parameters, a table-valued parameter's rows, the objects of JSON inferred for a parameter (a key no read names is lost;
[decision 0181](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md))
and a procedure's named result sets are always strict, the object of what its
`OUTPUT` parameters hold is never strict (`z.object`), and an open type's object accepts any key (`z.looseObject`). The output is deterministic, with stable ordering and LF line endings, so
a CI check can compare it byte for byte.

## Why a field is what it is

A field that would surprise its reader (its nullability, presence or type differs from what its source column declares, or
it is unknown) has a comment above its property saying why. A key `FOR JSON` leaves out only because its column is nullable is
none: the header says once, for every such key, that `FOR JSON`, and `JSON_OBJECT` with `ABSENT ON NULL`, leave out a key whose
value is null. The comment gives each reason's short text and code, the way out when there is one,
and the `haruspex explain` command, in the lines `IrFieldText` gives every emitter. `ZodOptions.Comments` asks for those
(`IrComments.Surprises`, the default), for every field (`IrComments.All`) or for none. A shape several types share is compared and declared without
them, so comments never stop it being shared; each type exported as the shape says its own fields' reasons above its export
([decision 0079](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md)).

## Descriptions

A field, a parameter or a procedure the IR gives a `description` (0.33, the database's own text from an extended property) has
it twice. A property's schema ends with `.describe("…")`, last, after `.nullable()` and `.optional()`, so that `z.toJSONSchema`
and an editor read it for the whole value; `.describe()` rather than `.meta({ description })`, because it states the one thing
written and its type is the schema's own. And the comment above the property or declaration starts with it, a line of the
comment for each of its lines. A description is text from the database: in the string it is escaped as JSON escapes it, and
in the comment a `*/` is written `*\/`, a line break ends a line and each `@` is written `\@`, since TypeScript reads one after
a space as a tag, and `@deprecated` would strike the field out in an editor (observed with TypeScript 6.0.3). A procedure's
description heads the comments of its parameters' and results' declarations. A shape several types share is shared only
where their descriptions agree too, since `.describe()` is part of the schema
([decision 0128](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md)).

## A module split into files

`ZodEmitter.Emit(document, options, modules)` writes the module split into a file per module of an `IrModules`, the
document's objects grouped as the config file's `split` says, with what two or more modules share in one more file, under
`IrModules.Shared`, which each module imports by `ZodOptions.SharedModule` (`./shared.zod.js`). The whole module is planned and
lowered once, as for one file (`ZodLowering.Placed`), so every name and every shared shape is what one file would have; then
`ZodSplit` puts each declaration in the file of the module that alone reaches it, or else in the shared one. A module refers
only to its own declarations and the shared file's, and the shared file only to its own, so no module imports another. A shape
named by its structure is exported from the shared file marked `@internal`, with no type, since it is no public name; each file
defines the helpers it calls and imports only the application's names it uses, so each passes the linter alone
([decision 0075](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md)).

## The mapping helper

`MappingModule` holds `haruspex.mapping.ts`, which `"mapping"` in `"emit"` writes beside the module: TypeScript types, the same
for every module, with which an application's mapper accounts for every key of a row the module declares, at any depth, so
once the module is regenerated, a key the row gains is a compile error in the mapper
([decision 0066](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0066-a-mapper-accounts-for-every-key-of-a-generated-row.md)).
It lives here because what it accounts for is this module's types: a `Date`, which a rowset's date arrives as, is a value
rather than an object with keys.

## What it deliberately doesn't do

- **No config file.** It takes `ZodOptions`. The CLI reads `haruspex.json` and maps its settings across, so the emitter
  works the same wherever it is composed.
- **No naming.** Names come from the IR, where the config's naming rules have already been applied. An IR name that isn't
  a TypeScript identifier is refused with a diagnostic (`TypeScriptCodes`), not something the emitter quietly rewrites.
- **No SQL.** It can't look at a procedure, only at what the IR says about it. Every claim it makes is one the inference
  layer already proved.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API and its output will change. Its
chapter of [the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).
