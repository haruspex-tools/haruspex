# Every file haruspex writes is checked against its schema

**Date:** 2 Dec 2026

**Decision.** Each file haruspex writes that has a schema of its own is checked against that schema before it is written, on
every run, and one that breaks it is not written: the IR (`haruspex.ir.json`, against `schemas/ir/<version>.schema.json`), the
config file `init` writes (`haruspex.json`, against `schemas/haruspex.schema.json`), the report `--format json` writes (against
`schemas/haruspex.output.schema.json`) and the list of the files `generate` wrote (`haruspex.files.json`, against
`schemas/haruspex.files.schema.json`, new with this decision). The text is checked whole and only then written, so no file is
ever written in part. A file refused is reported as [HAR6045](../diagnostics/HAR6045.md), naming the file, the schema, where in
the file and the rule broken, and the run exits with 3, a fault in haruspex: the file was made by haruspex from a model that
should not allow it, so the message asks for a report rather than telling the user to change anything. What is left in place
follows the file: a refused IR leaves the output folder as it was, the folder included; a refused list leaves the module written
and the last run's list in place; a refused config file is not created; a refused report writes nothing to standard output.

The check is [Corvus.Text.Json](https://github.com/corvus-dotnet/Corvus.JsonSchema)'s run-time validator, version 5
(`Corvus.Text.Json.Validator`), in one project, `Haruspex.Schemas`, which no other project may bypass (`ArchitectureTests`). It
holds the committed schema files themselves, embedded from `schemas/`, so what is checked is what is published; the IR's is the
current version's, which `IrJsonSchema` generates from the model, and a test fails if the two part. A check that can't finish,
because the text isn't JSON, the schema doesn't compile or a `pattern` runs past its time limit, refuses the file as a broken
rule does: it is never taken for a pass.

The writers check the text, not the IR's writer: `Haruspex.Ir` stays free of the dependency, and each caller checks the text it is
about to write, then writes it. So that no path can write without the check, `CheckedWritesTests` reads the compiled code of every
assembly the command ships: each method that writes a file's contents (`System.IO.File.WriteAllText`, a `System.IO.FileStream`, a
`System.IO.StreamWriter` and the like) must also call the check, `OwnSchemas.Refusal`, or be listed in the test with why it needs none, and the method that
writes the JSON report to standard output must call it too. A new path that writes one of the four files, or any other file, fails
the build's tests until it checks or says why it doesn't; the test finds a write planted in a method, a lambda and a local function,
so it can't pass by seeing nothing.

A `pattern` is matched with a time limit of 5 seconds. None of today's patterns backtracks more than once a character: each
repetition's alternatives begin with different characters (a name part `[^\[.]` or a bracketed one `\[`, inside which `[^\]]` or
`\]\]`), every other is a run of one class of characters, and the one lookahead with `.*`, in the config file's relative path, is
tried once, at the start. So a match takes time in proportion to the text, and the limit is a bound on a pattern added later, never
reached today. A limit rather than none, because a check that can't end would hang the run instead of refusing the file.

**Context.** Richard, 2 Dec 2026, asking whether haruspex has "a JSON writing system that can only write conformant files":
"Corvus JSON would seem useful here", then "Yes, please. In the end I'd really like to generate C# types from the JSON Schema to
make invalid values impossible to represent." Until now nothing checked a file when it was written. The IR's conformance rested on
tests over the fixtures, the corpora and the samples (`IrJsonSchemaTests`, `IrReaderSchemaAgreementTests`), so a writer's fault on
input no test had seen would have reached the user's repository; `init`'s config file was checked against its schema by no test
found; and the list of files had no schema. Every one of these files is read by something else that trusts its schema: the next
run, `check`, an editor, another tool.

Measured before the writers were built on it, with Native AOT on x86-64 Linux, against `main` at `bdd95278`: the validator
publishes with no AOT or trimming warnings and validates in the native binary; compiling the IR's schema takes about 4 ms; the
338 fixture IR documents (2.2 MiB) are checked in about 0.1 s in all, 2 ms at most; the IR of the nine corpora `generate` writes
with every procedure selected (4.7 MiB) in 0.2 s, of which 0.18 s is one corpus's 4.4 MB IR, whose `generate` takes 0.69 s.
That is about 40 ms a mebibyte: under 5% of a run's time on every corpus but that one, and about 26% on it. Memory stays below
`generate`'s own peak.

**Alternatives.**
- *Check only in the tests, as before.* Cheaper by the figures above, but it proves conformance only for the inputs the tests
  hold; a user's database is the input the tests don't hold.
- *A switch to turn the check off, or a check only in `check` and CI.* The cost doesn't call for one (the maintainer, 2 Dec 2026,
  on the figures above: no opt-out), and a file written without the check is the case this decision exists to rule out.
- *The check inside the IR's writer.* It would hold every caller to it, but put the validator in `Haruspex.Ir`, which every layer
  that reads the IR depends on; the architecture test above holds the callers instead.
- *Corvus's version 4 packages (`Corvus.Json.*`).* Their run-time validator generates C# and compiles it with Roslyn, a large
  dependency, and code compiled at run time can't run under Native AOT.
- *Corvus's source generator, compiling the schemas into the build.* It generates types and validates through them, which is the
  direction [types generated from the schemas](#what-this-leaves-for-later) may take; for checking text before it is written, the run-time validator needs
  nothing generated and works from the same committed files.
- *Another .NET validator.* None was measured. Corvus's version 5 states that it publishes under Native AOT without warnings,
  the measurement above saw it do so, and the maintainer approved it as the one new dependency.
- *Keep the tests' hand-written validator of the keywords the schemas use, and use it in the writers too.* It was written for the
  tests, and a keyword it read differently from a real validator would pass both a schema and its writer. It is gone from the
  tests too: they ask the writers' validator, which implements the whole of draft 2020-12, and Ajv, a validator a consumer would
  use; two validators written apart that agree are the evidence.

**Reason.** A schema that is published is a promise to every reader of the file, and only a check at the moment of writing keeps
it for input the tests never saw. Refusing the file is the soundness principle applied to haruspex's own output: what can't be
shown to conform isn't claimed to. The check is cheap enough to be always on, and one place holding the schemas keeps the files
checked against exactly what is published.

## What this leaves for later

Types generated from the schemas, so that an invalid value can't be built at all, are a design not yet made. Holding every
schema in one project, as the files committed in `schemas/`, is meant to leave that easier: the generator would read them where
the validator reads them now.

**In the code:** `HaruspexSchema` and `Conformance` in `src/Haruspex.Schemas`; `OwnSchemas` in `src/Haruspex.Cli`, and the checks in
`Generate`, `Init` and `JsonReport`; `HaruspexSchemaTests`, `OwnSchemasTests`, `CheckedWritesTests`, and the fence in `ArchitectureTests`.
