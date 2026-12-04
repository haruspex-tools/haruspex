# Haruspex.Config

The config file, `haruspex.json`: reading it, selecting procedures and finding query files, and applying overrides and naming
to the IR that inference produced. The format is documented for users in [docs/configuration.md](../../docs/configuration.md) and
published as a JSON Schema in [schemas/haruspex.schema.json](../../schemas/haruspex.schema.json).

## How data flows through it

The config file is read once. It decides which procedures inference is asked for, then transforms the document inference
returns: claims a person makes first, names last.

```mermaid
flowchart LR
    file["haruspex.json"] --> reader["ConfigReader"]
    reader --> config["HaruspexConfig"]
    config --> selection["ProcedureSelection: which procedures are the interface"]
    config --> queries["QuerySelection: which query files are this module's"]
    config --> declared["DeclaredSchema: declared results, as IR results"]
    config --> session["SessionOptions: the callers' session, handed to inference"]
    inferred["IrDocument from inference"] --> apply["ConfigApplication.Apply"]
    config --> apply
    apply --> overrides["OverrideApplier, ResultsComparison"]
    overrides --> names["NameSettler, with NamingRules"]
    names --> applied["Outcome: the document with any warnings, or every problem"]
```

| File | What it does, and why it is so |
|---|---|
| `ConfigJson.cs` | Reads JSON with comments into a tree that remembers each value's line and column. `JsonDocument` forgets positions, and every error must name its line. |
| `Deprecations.cs`, `Deprecation.cs`, `DeprecatedKind.cs` | The table of deprecations: every key, value, command, option and variable renamed and still read, with its replacement, the version that first warned, and the one that removes it, computed so it can't disagree with the rule. The reader and the command line take a table, so tests prove the mechanism on invented names; what ships is `Deprecations.Shipped` ([decision 0171](../../docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md)). |
| `ConfigRenames.cs` | Renames each old key and value in the parsed file to its new name before the reader checks it, warning (HAR3026) where it is written, so a file under an old name gives exactly what the new name gives. A renamed key keeps the name it was written with (`JsonMember.Written`), which every problem's path names. |
| `ConfigReader.cs` | Finds the file (walking up) and checks every setting; an unknown key is an error, never ignored. The same checks as the JSON Schema, plus what a schema can't say (a pattern, a path or a regular expression that doesn't parse, a reserved word). |
| `ConfigReader.cs`, the `session` block | The options the callers' connections set, read into the model's `SessionOptions` and handed to inference with the declared results, since the rules that depend on them are inference's ([decision 0038](../../docs/decisions/0038-the-callers-session-is-declared.md)). Only the options a rule reads are settings; one left out is not known. |
| `NamePattern.cs`, `ObjectPattern.cs`, `ProcedureSelection.cs` | Selection per schema (`schemas["sales"].include`, matching names only), and the CLI's one-off `--include schema.pattern`. A pattern or a schema key that matches nothing is reported. |
| `QueryPattern.cs`, `QuerySelection.cs`, `QueryFileFound.cs` | The query files `queries` names: folders, files and patterns below the config file's folder, each file this module's only when no `haruspex.json` lies between, so that each file has one module. An entry that names none is reported. |
| `DeclaredSchema.cs` | A procedure's declared results (`results`): the JSON Schema of each, inline or in a file, translated into IR results. A keyword it doesn't read is a warning and is not checked, so a declared type is never narrower than its schema. |
| `ResultsAnnotations.cs` | A procedure's results declared in the SQL (`haruspex.results`), in a file read by `ConfigReader`'s own code for `results` and joined to the config file's `procedures` before inference, so that every rule of declared results holds of it alike; where both declare one procedure they must say the same ([decision 0152](../../docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md)). |
| `ResultsComparison.cs` | A declaration of results that inference can infer is compared with them: an error where they differ, a warning where they agree. |
| `OverrideApplier.cs` | Path overrides as transformations of the IR. Each claim is listed in the IR's `overrides`; a path that doesn't exist is an error, an override the inference agrees with a warning. |
| `NamingRules.cs` | `replace`, then the schema's `prefix`, then `case`; a schema's `naming` merges over the top level's. |
| `NameSettler.cs` | Settles every name, replacing inference's provisional keys: a procedure's from its own name and its schema's rules, a query file's from its file's name and the top-level rules. Clashes between objects are errors, a query file and a procedure alike; a number is added only between two types of one object. A named set's types are named after it, whatever the number of sets, and a type a `name` in `paths` named is marked so in the IR (`nameDeclared`), for an emitter that declares a shared shape once ([decision 0071](../../docs/decisions/0071-a-shared-shape-is-named-by-declaration-or-by-its-structure.md)). |
| `ConfigApplication.cs` | The order: overrides and declared results first (their paths are in terms of the inferred document), then names. It also warns of a selected procedure whose results only a declaration could give, naming the statement. |
| `ConfigApplying.cs` | One application, as named steps over the state they share (`ConfigApplying.Apply`): each procedure's overrides and its sets' names, the warnings for what only a declaration or a path override can type, then the names. A procedure's `sets` name its inferred or declared result sets, all or none, after its other overrides, since its sets are known only then ([decision 0070](../../docs/decisions/0070-a-procedure-s-result-sets-are-named-all-or-none.md)). |

## Example

```csharp
var applied = ConfigReader.Read("haruspex.json")
    .Then(config => ConfigApplication.Apply(document, config, procedures));
foreach (var problem in applied.Diagnostics)
    Console.Error.WriteLine(problem);       // haruspex.json:4:14: error HAR3005: objects: must be "strip" or "strict", not "loose".
if (applied is Succeeded<IrDocument> { Value: var named })
    Console.WriteLine(IrJsonWriter.Write(named));
```

## What it guarantees

- **Every claim a person makes is visible and checked.** An override is listed in the IR's `overrides` with its reason,
  and the generated code still checks the value at runtime, so a wrong override fails loudly rather than casting. A
  declaration of results inference can infer is compared with what it infers.
- **Nothing the file says is ignored.** An unknown key, a pattern that matches nothing, or an override whose path doesn't
  exist is reported, since each would otherwise drop something silently.
- **A name depends only on its object and the settings**, never on which other objects exist
  ([decision 0011](../../docs/decisions/0011-generated-names-leave-the-schema-out.md)).

**Why naming lives here, not in inference.** Names are generated from config, so they can't be settled before it is
read. Inference keys each type by its identity (the object and the path that own it, also written to the IR as
`identity`), and leaves each procedure's name as its id; this layer replaces both. Inference settling names itself would mean
breaking clashes with numbers, which would make names depend on which other objects exist.

**Why a clash's hint is built and checked.** A clash is an error the reader resolves in the config, so its hint must work.
For procedures of one schema, the clash names every one that would take the name, and `ReplacementHint` builds the `replace`
rule from the runs of separators in their names, after the rules already written (`order$lines` against `order#lines`:
`{ "pattern": "#", "with": "_hash_" }`). It suggests a rule only once the rules with it added part them all and give no other
name of the module one it didn't have before, and otherwise says why no single rule can. A fixed example rule matched neither name of
the clash a real application met.

**Why overrides come before naming.** A path override is written in terms of the shape, which doesn't depend on names,
and a `name` override must be known before the types under it are named, since their names build on it.

**Why declared results reach inference.** A declaration is applied to the procedure itself here, like an override. But a
procedure that calls it needs the declared result sets placed among its own, through its branches and loops, which only the
statement walk can do. So the declarations, translated into IR results here, are also handed to inference by the CLI
(`SqlProject.Infer`), which takes them as given facts about procedures, as it takes the model; it never sees this file.

## What it deliberately doesn't do

- **No SQL syntax.** It knows the IR and the model's object names, and not ScriptDom, as the layer table in
  [docs/architecture.md](../../docs/architecture.md) says.
- **No reaching into inference.** Overrides transform the finished document, so they work the same however it was
  produced. The two things it hands inference beforehand, declared results and the callers' session, are inputs to it,
  not changes made inside it.
- **No emitters.** The CLI maps `objects` to the Zod emitter's own options.

How haruspex works, layer by layer, is in [the guide](../../docs/internals/README.md); the decisions this layer rests on
are [0008](../../docs/decisions/0008-objects-strip-unknown-keys-by-default.md),
[0010](../../docs/decisions/0010-procedures-are-selected-per-schema.md),
[0011](../../docs/decisions/0011-generated-names-leave-the-schema-out.md),
[0013](../../docs/decisions/0013-results-that-cannot-be-inferred-are-declared.md) and
[0038](../../docs/decisions/0038-the-callers-session-is-declared.md).
