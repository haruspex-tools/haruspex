# Haruspex.Emit.Valibot

Writes a [haruspex IR](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Ir/README.md) document as one TypeScript
module of [Valibot](https://valibot.dev) schemas: a schema and an inferred type for every named object type, every procedure's
results and every procedure's parameters, under the names the Zod module gives them, so the generated functions take either.
It checks what the [Zod emitter](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Emit.Zod/README.md) checks,
from the same IR, and where Valibot's own check of a thing decides otherwise than Zod's, it writes one that decides as Zod's does
([decision 0197](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0197-a-valibot-module-beside-the-zod-one.md)).

## How data flows through it

The Zod emitter's three stages. The plan, shared with that emitter in `Haruspex.Emit.TypeScript`, decides what the module
declares, in what order and under what names. The lowering turns each IR type into a small model of Valibot expressions, records
that compare by value; it is this emitter's own, since the two libraries differ in what a check decides, not only in how it is
spelt. The printer writes the model as TypeScript, with the helpers the two modules share.

```mermaid
flowchart LR
    document["IrDocument"] --> plan["TypeScriptPlanner: a TypeScriptPlan"]
    options["ValibotOptions: strip or strict objects"] --> plan
    plan --> lower["ValibotLowering, TypeLowering and ParameterLowering: a ValibotModule"]
    lower --> print["ValibotPrinter, with TypeScriptHelpers and TypeScriptText"]
    print --> module["one TypeScript module"]
```

## Example

```csharp
var document = IrJsonReader.Read(File.ReadAllText("haruspex.ir.json"));
var emitted = ValibotEmitter.Emit(document, new ValibotOptions { Objects = ValibotObjects.Strip });
if (emitted is Succeeded<string> { Value: var module })
    File.WriteAllText("haruspex.valibot.ts", module);
```

## What it guarantees

**It claims what the Zod module claims, and nothing more.** Each fact the IR carries becomes a Valibot check, inside a
`v.pipe`: lengths, integer and decimal ranges, decimal steps, exact value sets as `v.picklist`, and whether a field may be null
(`v.nullable`) or absent (`v.optional`). A fact the target can't hold exactly is a note, as in the Zod module. Where Valibot's
own check differs from Zod's, the module writes another, each observed in `ValibotObservationTests` on Valibot 1.6.0:

- **Numbers** are piped through `v.finite()`, since `v.number()` takes an infinity. `FOR JSON` writes a float with sixteen digits, so the two greatest floats of either sign, from 1.7976931348623155e308,
  arrive as a number past the range of a double. `JSON.parse` reads an infinity, which the schema refuses.
  A `bigint` in JSON is a whole number in its range. A decimal's step is the shared exact helper
  `isMultipleOf`, since `v.multipleOf` refuses true multiples of a decimal step.
- **GUIDs, dates and times** are held to Zod 4.6.7's own patterns, since `v.uuid()` refuses a GUID that isn't an RFC 4122 UUID and
  Valibot's ISO checks refuse forms `FOR JSON` writes. `ValibotParityTests` holds each to Zod's verdict on over 100,000 strings.
- **Any JSON value** is a schema the module defines, since Valibot has none, of a plain object, an array, a finite number, a
  string, a boolean or null, under a name nothing else in the module takes.
- **JSON text a caller writes** for the `json` type is checked with `v.check` of `jsonTypeRefuses`, the Zod module's helper, for what
  SQL Server was observed to refuse
  ([decision 0203](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md)),
  and so is JSON the schema writes for a `json` parameter where its content may pass one of the type's limits
  ([decision 0210](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md)).
- **A tuple** is `v.strictTuple`, since `v.tuple` drops an item past its own.
- **A string's length** is counted as the IR states it: `v.length` and `v.maxLength` count UTF-16 code units, `v.bytes` and
  `v.maxBytes` bytes of UTF-8, and a length in code points is a check of its own. For a result the Zod module's check counts code
  points, so the two differ on a few strings, none of which the server returns: one of 60 code units in 30 characters fails an `nvarchar(40)` here and passes there
  ([decision 0197](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0197-a-valibot-module-beside-the-zod-one.md)).
- **An object and a record** refuse an array, which Valibot's own may take: through `noArray`, where no required key refuses one already, and
  `plainRecord`, two helpers the module defines
  ([decision 0215](../../docs/decisions/0215-a-valibot-object-refuses-an-array.md)).
- **A value of any keys**, a map, an object declared to allow other keys or any JSON, keeps and checks a key named `constructor` or
  `prototype`, which Valibot's own `v.record` and `v.looseObject` drop unchecked: through `plainRecord`, and `openObject`, a third helper.
  A key named `__proto__` is dropped, as Zod drops it.
- **A recursive type** is written in three parts, since TypeScript can't infer a recursive schema's type: an object of its
  non-recursive keys, a type of those and its recursive keys written out, and the schema annotated with that type. The emit check
  compares every type with the Zod module's of the same name, so a written type wider than its schema fails there.

Every fixture's real output passes the module, strip and strict (`ValibotAcceptanceTests`), and every fixture's runs return
through the generated functions over it (`GeneratedFunctionTests`).

## What it deliberately doesn't do

- **No config file and no naming**, as the Zod emitter: it takes `ValibotOptions`, and names come from the IR.
- **No check Valibot would make on its own where it decides otherwise than Zod.** The limits it states, in decision 0197, are
  where Valibot can't be made to: a rowset's decimal of scale 23 or more has its step as a note; and a recursive type's input type is `unknown`.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API and its output will change. Its
chapter of [the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).
