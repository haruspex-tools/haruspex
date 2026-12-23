# A Valibot object refuses an array

**Date:** 14 Dec 2026

**Amends** [decision 0197](0197-a-valibot-module-beside-the-zod-one.md), which stated as limits that an object whose every key is
optional takes an array and that a record does, and said that only an untyped caller could pass one. That was false.

**Decision.** Where the IR says an object or a record, the Valibot module refuses an array, as the Zod module does.

- **An object** is written `noArray(v.object({…}))`, through a helper the module defines, unless one of its required keys is one that no
  array has of itself. Valibot's own check then refuses an array, and the object is written as before. An array that code has given the
  object's own keys, such as `Object.assign([], { id: 1 })`, still gets through there; JSON can't make one. An array has its indexes
  (`0`, `1`), its `length` and the names it inherits from `Array.prototype` and `Object.prototype` (`values`, `map`, `constructor`,
  `toString`). The rule looks at a key's name and not at its type. A key whose schema is the application's own counts as optional, since
  the module can't see whether it is.
- **A record** is written `plainRecord(…)`, of its values' schema, which takes a plain object only, decided as Zod 4.6.7 decides it: by
  what made the object. One with no prototype is plain, and so is one of another realm, as in a test runner. `v.record` alone takes an array,
  a date, a map and a class's instance. The module's schema of any JSON value uses the same check. It compared the prototype with
  its own `Object.prototype` before, and so refused objects of those two kinds that Zod takes.

**A typed caller could send wrong data before this.** A parameter `@lines` is declared to hold a list of lines or one line, where a line is
open and its only key, `qty`, is optional and at most 99. TypeScript takes `{ lines: [{ qty: 500 }] }`, since a type can't state a
bound. The list's schema refused 500, the union then tried the line's, and that took the list as an object of its indexes. The function
sent `{"0":{"qty":500}}`, and the Zod module's refuses the call. `src/arrays.mjs` in the emit check makes this call through the generated
function, and `src/arrays-usage.ts` shows that it compiles.

**Context.** Valibot 1.6.0's `v.object` takes any value of type `object` whose keys fit. With every key optional, a plain object takes any
array and gives `{}`, a strict one takes `[]`, and a loose one gives an object of the array's indexes (`ValibotObservationTests`). SQL Server
never returns an array where the IR says an object, so refusing one refuses no value it returns.

**What it costs.**

- *`v.pick`, `v.omit` and `v.partial` don't take such a schema*, which is a pipe and not an object schema. Its `entries` are there, so
  `v.object({ ...ASchema.entries })` still works, and is how the module itself spreads one.
- *About 220 bytes of JavaScript* where a module has such an object, and nine more for each. In the module for Wide World Importers 48 of 210
  objects are written so, which adds about 0.3% to its 340 kB.

A union's variants keep their order, and each schema its types: the emit check holds them to the Zod module's, as before.

**Alternatives.**

- *Every object through the helper.* It is a simpler rule, and it would take `v.pick` and the others away from every object, most of
  which refuse arrays already.
- *Only an object whose every key is optional.* `{ "length": int }` would still take `[1, 2]`, and `{ "0": string }` would take `["a"]`.
- *Keeping the result an object schema*, with its own check run after the array's. It means replacing the schema's `~run`, which
  Valibot marks `@internal`, so a minor release may change it. The helper uses only what Valibot documents.
- *A check after the object's* (`v.pipe(v.object({…}), v.check(…))`). It sees what the object's schema gives, which is no longer the
  array.

**Reason.** A schema that takes a value the IR refuses is unsound, and here it changed what reached the database. The module
promises Zod's verdicts, and the check costs little.

**In the code:** `ArrayKeys` and `TypeLowering` in `Haruspex.Emit.Valibot`, whose `ValibotPrinter` writes the helpers;
`ValibotArrayTests`.
