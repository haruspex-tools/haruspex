# A backend outside haruspex reads the IR through a package

**Date:** 13 Dec 2026

**Decision.** An npm package in `packaging/npm/ir` reads the IR for a backend written outside this repository. It holds a full
reader (`readIr`), the TypeScript types of a document and the helpers every emitter here has needed. The types and the schema the
reader checks against are generated from the IR's JSON Schema by `packaging/npm/generate-ir.mjs`, and committed. The reader
gives a number that is a fact about a value as `{ text }`, its exact decimal text. The package has no dependency and no install
script, and no workflow publishes it yet.

**Context.** The IR is a file so that each side can be written in whatever language suits it
([decision 0003](0003-an-ir-of-its-own.md)), but until now only C# code in this repository could read it safely. Its JSON Schema
catches most of a broken file. It can't compare one place in a document with another, so it accepts a reference that names
nothing, and the specification leaves such rules to a reader. A backend that called `JSON.parse` and trusted the result would
also lose digits: 14 of the IR documents committed here hold the bound 99999999999999999999999999999999999999, which a double
rounds to 99999999999999997748809823456034029568, inside the range the column allows.

**The reader gives haruspex's own verdict.** `IrPackageReaderTests` asks both readers about the same texts: every committed
document, every broken file of `IrReaderSchemaAgreementTests`, and two samples with each value replaced, removed or given twice,
about 17,000 texts. The test allows no exception: of each text it asks about, both read it or both refuse it. At first haruspex's reader took three kinds of
document the format refuses, and since 14 Dec 2026 it refuses them too: an empty map of `assemblies`, a reason of the rule `null-accepted`
among the reasons of a combined field's side, and an endpoint's `method` that is none of the five.

**What a type can't say.** A keyword with no counterpart in a TypeScript type, such as `minItems`, leaves the type wider, and the
comment above it names the keyword. A keyword the script doesn't know stops it, so a rule of a new kind is never left out
unnoticed. An object's `anyOf` becomes a union, so that `nullable: true` gives a field whose `nullableBecause` is there.

**A limit.** The package reads a document nested 500 levels deep, where haruspex's reader reads 1,000. The checks call themselves
once or more at each level, and about 1,000 is as far as they go on the stack Node gives by default. A deeper document is refused
by name rather than by a stack overflow. The package also refuses a file that starts with a byte order mark, which the format
doesn't allow and haruspex's command passes over. The deepest in haruspex's own tests nests 15.

**Alternatives.**

- *The types alone, with `JSON.parse`.* It's the least code, and every backend would read a rounded bound and a broken file
  without knowing.
- *The types and a validator from npm.* Ajv checks the schema, but not the rules a schema can't say, nor the digits, which
  `JSON.parse` has lost before it starts. It would also be the package's one dependency.
- *Numbers as strings.* A string is also what a string member of a value set is, so the two would look alike there, and
  comparing two bounds as strings would compile. An object with one key does neither.
- *Numbers as `bigint` or a decimal type.* A `bigint` has no fraction, and JavaScript has no decimal of its own.
- *Types written by hand.* They would be easier to read in places, and would drift from the format with nothing to say so.
- *The C# reader compiled to WebAssembly.* It would be one reader in place of two, at some megabytes and a .NET runtime in each
  backend. The agreement test gives the same assurance.
- *A plug-in that `haruspex generate` runs.* The command would then run code the config file names. A backend is a program the
  user's own build runs after it, which needs nothing from haruspex.
