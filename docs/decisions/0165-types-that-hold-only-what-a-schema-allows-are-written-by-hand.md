# Types that hold only what a schema allows are written by hand

**Date:** 2 Dec 2026

**Decision.** A file haruspex writes is made unable to break its schema by the types it is built from, written by hand, not
generated from the schema. Each rule a schema states is held where the value is built: a rule within one value by a constructor or
factory that refuses a value breaking it, a rule across properties by a closed hierarchy of records whose cases can each hold only
an allowed combination. A value that breaks a rule then either doesn't compile or is refused as it is built, nearer the code that
made it than the write-time check of [decision 0164](0164-every-file-haruspex-writes-is-checked-against-its-schema.md), which
stays as the backstop for whatever a type misses. Six choices make this up:

0. **No translation to generated types at the boundary.** The model is kept and no type generated from a schema sits between it
   and the file, now; it can be added later over what this decision builds, without changing it.
1. **Nothing is generated from the schemas.** Neither Corvus.Text.Json's source generator nor a generator of haruspex's own.
2. **The IR's model stays its source.** The IR's schema stays generated from the model (`IrJsonSchema`), as it is today.
3. **The states 0164's table leaves to the write-time check are removed by type, one at a time**, in this order: the list of files
   `generate` wrote (this record, below); an analyser rule that stops an assembly outside a closed hierarchy's own from adding a
   case to it (HX0004, in place: [decision 0031](0031-the-model-is-closed-hierarchies-of-records.md)); a parameter's NULL argument
   as one of three cases (untested, accepted with why, refused with what refuses it; in place, below); a combined field's sides as
   one of three cases (the baseline's alone, the candidate's alone, both; in place: `IrFieldSides`, `IrFieldSidesTypeTests`); how
   a parameter is passed, so that only an input one holds a NULL argument (in place: `IrPassing`, below); a value set's match
   carrying its own fold (in place: `IrValueMatch`, `IrValueMatchTypeTests`); the JSON report's three `oneOf`. None changes a
   file's text. The config file's types are never reshaped so: `init` writes it from a template with comments, which no JSON
   builder writes, and its reader must hold whatever the user wrote, wrong values included, to report them.
4. **A refused default on a parameter with no default stays a write-time check.** Holding it by type would make `IrParameter` a
   class built by a checked constructor, and lose the `with` that combining two databases and the reader use on it.
5. **Inference's own records are reshaped with the IR's** where they hold the same state, a NULL argument's refusals beside its
   acceptance, in the change that reshapes the IR's record.

**The list of files.** `haruspex.files.json` is the first file built this way. `OutputPath` is a path `generate` writes, built
only by `OutputPath.Of`, which refuses any other: relative, names of ASCII letters, digits, `.`, `-` and `_` joined by `/`, no
name `.` or `..`. That is the rule the list's reader already held each entry to before it could remove a file
([decision 0091](0091-generate-removes-only-the-files-its-list-names.md)), moved into the type. `FilesList` is built only by
`FilesList.Of`, which sorts the paths ordinally and takes each once; it is a class, not a record, so no `with` makes one around
the factory. The list's `about` is the writer's constant, not a value of the list's. `OutputList.Text` takes a `FilesList`, so
no caller can hand the writer strings. A list of strings, either constructor, a string where a path goes, an `about` of the
caller's and a list changed once built don't compile, and every path the schema refuses is refused as it is built
(`FilesListTypeTests`).

The schema says the same of a path as the type: its items gained a `pattern` holding the reader's rule, where they held only
`minLength: 1`, so a path the type refuses is one the schema refuses, and the type and the schema are held to agree path by path,
each way. No release has carried the schema, so it is tightened with nothing kept for compatibility
([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)), and every list `generate` has written
passes it, since every path on one passed the reader's rule. A run's path the type refuses, which no input reaches today since
[decision 0074](0074-a-config-may-split-its-output-into-modules.md) holds a module's names to the same characters, is reported
as a file that would break its schema, [HAR6045](../diagnostics/HAR6045.md), a fault in haruspex with exit 3, not as an exception.

**A parameter's NULL argument.** `IrParameter.Null` is an `IrNullArgument`: `IrNullUntested`, `IrNullAccepted` with its reasons
(at least one, each of the rule `null-accepted`) or `IrNullRefused` with what refuses it (at least one) and whether its default is
refused, where `IrParameter` held `IrParameter.RefusedBy`, `IrParameter.AcceptedBecause` and `IrParameter.DefaultRefused` side by
side. So a refused parameter can't say why NULL is accepted, and only a refused one has a refused default: the two states
`IrJsonWriter.Write` refused until then can't be built, and its check is gone; the writer switches over the cases, which HX0001
and HX0002 hold exhaustive. A refusal or an acceptance with nothing in it is refused as it is built. `IrParameter.RefusedBy`,
`IrParameter.AcceptedBecause`, `IrParameter.DefaultRefused` and `IrParameter.RefusesNull` stay as read-only properties read from
`IrParameter.Null`, so the code that only reads a parameter (the comparison, the fit, the Zod emitter, `explain`) didn't change;
every writer of a parameter builds an `IrNullArgument` (inference's `IrBuilder`, the reader, `IrCombination`). Combining two
databases keeps its rule: refused where either refuses, with the candidate's errors where both do and its default refused where
both have one and either refuses it, and otherwise the candidate's. Inference's own `NullArgument` has the same three cases
(`NullUntested`, `NullAccepted`, `NullRefused`), where it held refusals beside an acceptance and a flag for whether the body
tested the parameter, and `IrBuilder` maps case to case (choice 5). `NullArgumentTypeTests` shows each state that can't be built
refused by the compiler, and `IrRecordRulesTests` the one left refused when the file is written. The IR's text is unchanged: no
snapshot changed.

**How a parameter is passed.** `IrParameter.Passing` is an `IrPassing`: `IrPassedIn`, an input parameter, which holds its
`IrNullArgument`; `IrPassedOut`, an `OUTPUT` one; or `IrPassedTable`, a table-valued one, with the key of its type. It replaces
`IrParameter.IsOutput`, `IrParameter.TableType` and `IrParameter.Null` as things set, which stay as read-only properties read from
it, the last untested for an `OUTPUT` or table-valued parameter. Inference never tests the NULL argument of either (the body reads
an `OUTPUT` parameter's caller's value only where it reads it, and SQL Server refuses a NULL table before the body runs, error 206),
so an `OUTPUT` or table-valued parameter that refuses NULL or says why NULL is accepted can't be built, nor can an `OUTPUT`
table-valued one, which SQL Server can't declare (error 352, and `READONLY OUTPUT` is a syntax error). Until then the reader
refused a refused one and read an accepted one, the schema allowed all three, and the write-time check would have passed
them; now the reader refuses each, naming why, and the schema says the same. Combining two databases sends a parameter as
`OUTPUT` only where both do (sent as `OUTPUT`, one not declared so fails the call, 8162), and otherwise as input, its NULL
argument by the rule above with an `OUTPUT` one's untested; a table-valued parameter stays one only where both take the one
table type, and any other pairing is reported and its procedure left out, as before (`IrCombinationTests`). The IR's text is
unchanged for every document haruspex writes.

**Context.** The maintainer, 2 Dec 2026, asking for the write-time check: "In the end I'd really like to generate C# types from the JSON
Schema to make invalid values impossible to represent." A design the same day tried four approaches on a branch never merged:
Corvus's source generator (A), a generator of haruspex's own (B, not built), hand-written types with checked constructors and
closed hierarchies (C), and the maintainer's own, "keep our internal representation, generate the Corvus types, and have translation
functions" (D). The maintainer, 2 Dec 2026, on its six choices, each recommended as above: "Accept all".

What the branch showed:

- **Corvus's generated types don't make a wrong document impossible, or even hard, to build.** They are views over JSON with
  builders. A required property left out, an empty string where `minLength` is 1, a number where a string goes and a path given
  twice were each built without a compile error or an exception; only `EvaluateSchema()`, the same check as 0164's, refused them.
- **Its size is out of proportion.** The four schemas (121 KB) became 780,474 lines of C# in 1,459 files, the IR's alone
  513,303; a clean build of `Haruspex.Schemas` took about 12 to 25 times as long, and its Release assembly grew from 136 KB to
  9.1 MB.
- **The schemas are flat where the rules cross properties.** A schema says "not both" with `not` and `dependentSchemas`, which a
  generator turns into side-by-side properties and a check: Corvus's IR parameter holds a refusal beside an acceptance, the state
  0164's writer refuses. A union in C# needs the union in what it is generated from, and the IR's model is that already.
- **Reshaping the model is cheap.** A parameter's NULL argument as three cases added four files of the model, one for the root and
  one for each case, and changed `IrParameter` and the four files that build or write a parameter, but none of the files that
  only read one, with no change to the IR's text; the two states the IR's writer refused no
  longer compiled in haruspex's code.
- **D works, and adds no guarantee.** What can't be built is decided by the hand-written types on one side; the generated ones
  hold any JSON, so reading through them repeats every rule the reader checks. The branch's translation of a parameter checked
  five of the reader's ten NULL rules, and read documents breaking the other five with another meaning rather than refusing them.
  What D adds is the compiler holding the translation to the schema's property names, which misses an optional property added
  and, with positional arguments, one renamed in place.

**Alternatives.**
- *Corvus's source generator (A).* Above: no value refused as it is built, 780,474 generated lines, a slower build, a package,
  and the generated types kept internal to avoid 108 missing-documentation errors.
- *A generator of haruspex's own (B).* It could give records with validating constructors and unions where a schema is a `oneOf`
  of shapes, but today's schemas have three `oneOf`, none where the IR's rules across properties are, so the schemas would first
  be rewritten as unions for it, and it is a second compiler-facing project to keep. For the IR, the schema is generated from the
  model, so a model generated from that schema would be circular.
- *The maintainer's translation (D), now.* It keeps the model, which is right, but its guarantee comes from the hand-written types
  either way, and it costs the generated code, a translation the size of the writer and the reader, and Corvus's fence moved to
  where the model is. Left for later, if the compiler's hold on property names is wanted; it fits over this without changing it.
- *Keep the files list's schema at `minLength: 1`, the type stricter.* The type would then refuse paths the schema allows, so a
  path refused at run time would be reported as breaking a schema it doesn't break, and the schema would promise a reader less
  than every list holds.

**Reason.** The rules are already in the model's shape where the model is right, and where it isn't, reshaping it is a few files a
rule, while a generator gives types that hold anything and a second copy of the shape to keep in step. Each state removed by type
is one the write-time check no longer has to find, reported where it is made rather than when the file is written; the check
stays for every rule a type doesn't hold yet, and for the rules no type can (the reader's gaps in 0164's table, a path's place on
the disk at the time of a run).

**In the code:** `OutputPath`, `FilesList`, `OutputList`, `StaleFiles` (which holds the last run's entries to
`OutputPath.Refusal`), `OwnSchemas.Fault`, `Generate.Tidied` and `Check.Differences` in `src/Haruspex.Cli`;
`schemas/haruspex.files.schema.json`; `FilesListTypeTests`, `OutputSchemasTests` and `ModuleAssignmentTests`. `IrNullArgument`
and its cases, `IrParameter`, `IrJsonWriter`, `IrJsonReader` and `IrCombination` in `src/Haruspex.Ir`; `NullArgument` and its
cases, `Walker.NullArguments` and `IrBuilder` in `src/Haruspex.SqlServer.Inference`; `NullArgumentTypeTests` and
`IrRecordRulesTests`. `IrPassing` and its three cases, `IrPassedIn`, `IrPassedOut` and `IrPassedTable`, in `src/Haruspex.Ir`.
`IrFieldSides` and its three cases, `IrBaselineOnly`, `IrCandidateOnly` and `IrBothSides`, in
`src/Haruspex.Ir`; `IrFieldSidesTypeTests`. `IrValueMatch` and its four cases, `IrExactMatch`, `IrCollationMatch`,
`IrPaddedMatch` and `IrCanonicalMatch` (which carries its `IrFold`), and `IrDocumentFolds`, which gathers a document's folds
from them, in `src/Haruspex.Ir`; `IrValueMatchTypeTests` and `IrDocumentFoldsTests`.
