# Haruspex.Emit.Types

Writes a [haruspex IR](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Ir/README.md) document as one TypeScript
module of types: one for every named object type, every procedure's results and every procedure's parameters. The module holds no
code and checks no value. It is for an application that validates with a tool of its own, or not at all. Each type is the one the
[Zod emitter](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Emit.Zod/README.md)'s module exports under the
same name, with the differences that
[decision 0205](https://github.com/haruspex-tools/haruspex/blob/main/docs/decisions/0205-plain-types-for-teams-that-validate-elsewhere.md)
lists.

## How data flows through it

The Zod emitter's three stages. The plan, shared with that emitter in `Haruspex.Emit.TypeScript`, decides what the module declares,
in what order and under what names. The lowering turns each IR type into a small model of TypeScript types, records that compare by
value, and what a type can't hold into a note. The printer writes the model.

```mermaid
flowchart LR
    document["IrDocument"] --> plan["TypeScriptPlanner: a TypeScriptPlan"]
    plan --> lower["TypesLowering, TypeLowering and ParameterLowering: a TypesModule"]
    lower --> print["TypesPrinter, with TypeScriptText"]
    print --> module["one TypeScript module"]
```

## Example

```csharp
var document = IrJsonReader.Read(File.ReadAllText("haruspex.ir.json"));
var emitted = TypesEmitter.Emit(document);
if (emitted is Succeeded<string> { Value: var module })
    File.WriteAllText("haruspex.types.ts", module);
```

A procedure that returns plants, and takes the height to look for, is three declarations:

```typescript
export interface TallPlantsRow {
  plant_id: number
  name: string
  planted: Date | null
}

/** garden.tall_plants: its parameters. Nothing here checks them. */
export interface TallPlantsParams {
  /** decimal(5,2): at most 2 decimal places. A value with more may lose them without an error. */
  height: number | null
}

/** garden.tall_plants: returns rows. */
export type TallPlants = TallPlantsRow[]
```

## What it guarantees

- **Each type is identical to Zod's**, not only compatible with it: whether a field may be null or absent, which values an exact value set
  holds, what the mssql driver gives for each SQL type. `EmitCheckTests` compiles the comparison for every type of every fixture.
- **What a type can't hold is in a comment** (`ScalarNotes`): the length, range or places a parameter's type holds, and what SQL Server may
  do with a value outside it without an error. Each such sentence rests on an observation that decision 0205 names.
- **A name from the database takes nothing's place.** A procedure named `Date` is exported as `Date`, and the module then writes
  `globalThis.Date` where it means JavaScript's. `GlobalType` lists every global type the module may name, and a test names a procedure
  and a type after each.
- **No comment holds a tag**, such as `@deprecated` or `@maxLength`, which an editor or a compiler of validators would act on, but for
  `@internal` on a shape that a split module's files share. A description's `@` is written `\@`.

## What it deliberately doesn't do

- **No check, and no functions over it.** The mssql functions check what they send and read, so they need a module of schemas.
- **No type that claims a check.** XML is a `string`, without Zod's brand. A value set that is true only as the database compares strings
  is a `string` too, its values in the comment.
- **No config file and no naming**, as the Zod emitter: it takes `TypesOptions`, and names come from the IR.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API and its output will change. Its
chapter of [the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).
