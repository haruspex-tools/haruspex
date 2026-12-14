# Haruspex.Emit.TypeScript

What the emitters of TypeScript validators share: the knowledge that belongs to TypeScript and JavaScript rather than to any
one validator. The [Zod emitter](../Haruspex.Emit.Zod/README.md) plans with it and writes its numbers through it. Neither
emitter refers to another, only both to this, so a second validator's module is the same module in its own library's words:
the same declarations, in the same order, under the same names, refused for the same reasons.

## How data flows through it

An emitter hands the planner the IR document, its own settings and the name its validator is imported under. The planner
asks the IR's type graph about references and cycles, refuses what no module could declare, and returns a plan: what the
module declares, in what order and under what names. The emitter lowers and prints that plan in its own library's words;
the settings ride along in the plan untouched.

```mermaid
flowchart LR
    document["IrDocument"] --> planner["TypeScriptPlanner"]
    options["the emitter's options"] --> planner
    library["the validator's import name"] --> planner
    planner --> plan["TypeScriptPlan: entries, imports, names"]
    plan --> emitter["an emitter's lowering and printer"]
    names["TypeScriptNames, TypeScriptModuleNames"] --> planner
    numbers["Doubles, JavaScriptNumbers"] --> emitter
```

## Example

The public part is the list of names TypeScript keeps, which the CLI hands the config file's naming rules:

```csharp
if (TypeScriptNames.IsReserved("class"))
    Console.WriteLine($"\"class\" can't name a binding in {TypeScriptNames.Language}.");
```

## What it guarantees

- **The plan** (`TypeScriptPlanner`, `TypeScriptPlan`): what a module declares, in what order and under what names, and what it
  refuses before anything is built, with the codes HAR5001 to HAR5009 (`TypeScriptCodes`). The plan carries the emitter's own
  settings to its later stages and never reads them; the one thing it asks of the emitter is the name its validator is imported
  under (`z`), which no imported schema may take.
- **The names a schema module binds** (`TypeScriptModuleNames`): `GetOrderSchema`, `GetOrderParams` and
  the helpers a module defines once, which are the names the mssql module's functions import (`SchemaModuleNames` there states
  the same contract from the functions' side).
- **TypeScript's reserved words** (`TypeScriptNames`), which no binding may take and which the CLI hands the config file, and
  the keys an object literal or the mssql driver can't carry.
- **Numbers as JavaScript reads them** (`Doubles`, `JavaScriptNumbers`): every number, in JSON or in source, is the nearest
  double, so a bound is written as the double it means.
- **Comments, keys and strings** (`TypeScriptText`): text from the database made safe for its place, in one copy, which the
  printers of the Zod, Valibot and plain types modules and of the mssql functions all call. A `*/` or a line break can't end a
  comment, a key that is no identifier is quoted, and a string is escaped as JSON escapes it.
- **The names of shapes declared once** (`ShapeNames`), from a hash of the shape's text as the module writes it.

## What it deliberately doesn't do

- **No validator.** It writes no schema and names no library's API; each emitter lowers and prints its own.
- **No SQL, no config file.** Like every emitter, it reads only the IR.

It is part of [haruspex](https://github.com/haruspex-tools/haruspex), and pre-release: its API will change. Its chapter of
[the guide](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/README.md) is
[Emitting code](https://github.com/haruspex-tools/haruspex/blob/main/docs/internals/11-emitting-code.md).
