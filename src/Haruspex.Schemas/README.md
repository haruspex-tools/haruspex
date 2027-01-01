# Haruspex.Schemas

The JSON Schemas of the files haruspex writes, and the check of a document against one. Every writer runs it on the text it is
about to write, and writes nothing that doesn't pass
([decision 0164](../../docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md)). It is the only project
that refers to Corvus.Text.Json, the validator (`ArchitectureTests`). [The guide](../../docs/internals/12-from-input-to-output.md)
shows where a run checks what it writes.

It holds the committed files in [`schemas/`](../../schemas), embedded as they are, so that what is checked is what is published:

| Schema | The file it describes | Written by |
|---|---|---|
| `schemas/ir/<version>.schema.json` | `haruspex.ir.json`, at each version the reader reads, each of which haruspex writes | `generate` |
| `schemas/haruspex.schema.json` | the config file, `haruspex.json`, which may hold comments | `init` |
| `schemas/haruspex.output.schema.json` | the report `--format json` writes, at version 1, whose rule lets a property be added without a new version: so `warnings`, the run's warnings about the command line, was added, written only when there is one ([decision 0171](../../docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md)) | `generate`, `check` |
| `schemas/haruspex.files.schema.json` | `haruspex.files.json`, the files `generate` wrote | `generate` |
| `schemas/haruspex.explain.schema.json` | what `explain --json` writes to standard output | `explain` |
| `schemas/haruspex.graph.schema.json` | what `graph --json` writes to standard output. It passes a field that it doesn't have ([decision 0309](../../docs/decisions/0309-the-graph-has-a-command-of-its-own.md)) | `graph` |

The schema of each IR version the reader reads is held, since haruspex writes each of them and checks a document against the
schema of its own label. The project file names those versions, and `HaruspexSchemaTests` fails until they are the ones the
reader reads, and until the current version's file is the one `IrJsonSchema` generates.

## How data flows through it

```mermaid
flowchart LR
    text["the text about to be written"] --> parse["parsed: JSON, or JSON with comments for the config file"]
    schema["the committed schema, compiled once"] --> check["Corvus.Text.Json's validator"]
    parse --> check
    check --> verdict["Conformant, or a rule broken (where, which rule), or a check that couldn't finish"]
```

## Example

```csharp
var verdict = Haruspex.Schemas.HaruspexSchema.FileList.Check("""{ "about": "the files", "files": ["haruspex.ir.json"] }""");
// Conformant
```

## What it guarantees

- **A check that can't finish is never a pass.** Text that isn't JSON, a schema that doesn't compile (a `$ref` outside the file is
  never fetched) and a `pattern` that runs past its time limit each give `CheckUnfinished`, which the writers refuse as they
  refuse a broken rule.
- **No code is generated at run time,** so the Native AOT binary checks as the tests do. Formats are asserted, as Ajv with
  `ajv-formats` asserts them.
- **A broken rule is named precisely:** the place in the document and the keyword in the schema
  (`/properties/source/properties/dialect/type`), not only the object that holds it.

## What it deliberately doesn't do

- **It doesn't know what a document means,** only whether it conforms: the IR's model, the config file's settings and the
  report's runs are the other layers'.
- **It doesn't write.** The writers in the command line check, then write, so the IR's layer and the emitters stay free of the
  validator; `CheckedWritesTests` holds every writer to the check.
- **It holds no schema of a file haruspex reads but doesn't write,** such as a declared column's JSON Schema; the config layer
  reads those itself.
