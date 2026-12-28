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
`\]\]`, or, in the list of files' path, a name after `/`, which no name holds), every other is a run of one class of characters,
the one lookahead with `.*`, in the config file's relative path, is tried once, at the start, and the path's lookahead, tried at
the start of each name, reads at most three characters. So a match takes time in proportion to the text, and the limit is a bound
on a pattern added later, never reached today. A limit rather than none, because a check that can't end would hang the run instead
of refusing the file.

**Context.** The maintainer, 2 Dec 2026, asking whether haruspex has "a JSON writing system that can only write conformant files":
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
That is about 40 ms a mebibyte: under 5% of a run's time on every corpus but that one, and about 26% on it.

Measured again once the writers were built, the command itself, `main` against this change, each as a Native AOT binary, three
runs each: on that largest corpus, `generate` takes 0.63 s and then 0.76 s, and its peak memory grows from about 125 MB to
144 MB; on a corpus of a 145 KB IR, no difference shows beyond the runs' own spread; on one of 148 KB, 0.01 s and 5 MB more,
the validator's own cost of loading.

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

## What the IR's records refuse as they are built

A file is checked when it is written; a record that can't hold a bad state needs no check at all, and the earlier a bad state is
refused, the nearer the message is to the code that made it. The IR's records go part of that way.

- **A flag can't disagree with its reasons.** Each flag is read from its list of reasons, never stored beside it: a parameter
  refuses NULL exactly when its NULL argument is a refusal, which holds at least one (`IrNullRefused`, `IrParameter.RefusesNull`), and a field is nullable, a result absent or
  missing, an array's items or a record's values nullable, exactly when the list says why. So "`refusesNull` without `refusedBy`",
  and its reverse, can't be built, and need no check.
- **A list of reasons holds only the rules the schema allows it.** A result's `absentBecause` holds `no-rows` only; its
  `missingBecause`, `not-run`, `not-in-both` or `declared`; a parameter's `acceptedBecause` (`IrNullAccepted.Because`), `null-accepted`. Each is checked when
  it is set, by the constructor or by `with`, and any other rule throws, naming the record, the list and the rule
  (`IrReasonRules`, `IrRecordRulesTests`).
- **A rule across two properties isn't checked as a record is built.** A `with` sets properties one at a time, and the code that
  combines two databases or applies an override sets two that must agree in one `with` (`IrParameter.HasDefault` and its NULL argument's
  `IrNullRefused.DefaultRefused`), so a check in either setter would refuse a state on its way to a correct one. These are left
  to the check when the file is written, which the table below says covers each. A value set's match and fold were another such
  pair, until the match carried its fold.
  Two of them the file had no place for, since the other field made one moot, and the IR's writer refused those itself; a
  parameter's NULL argument is now one value of three cases, which can't hold either, so the writer's own check is gone. A
  record that can't hold the rest is a matter for types written to hold only what the schema allows, below.

| A record holding | The 0.46 schema | So |
|---|---|---|
| a parameter's `acceptedBecause` beside `refusedBy` | refuses it (`not` both `refusesNull` and `acceptedBecause`) | can't be built: a parameter's NULL argument is one of `IrNullUntested`, `IrNullAccepted` and `IrNullRefused`, and only an acceptance holds reasons |
| `defaultRefused` without `refusedBy` | refuses it (`dependentRequired`) | can't be built: only a refusal holds `IrNullRefused.DefaultRefused` |
| `defaultRefused` without `hasDefault` | refuses it (`dependentSchemas`: `hasDefault` true) | refused when written (HAR6045) |
| a value set's `fold` with a match that isn't `canonical` | refuses it (the match's branches) | can't be built: only `IrCanonicalMatch` holds a fold ([decision 0165](0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md)) |
| a `canonical` match without a `fold` | refuses it | can't be built: `IrCanonicalMatch` requires its fold |
| a fold that names no fold in `folds` | can't say it | can't be built: the match carries the fold itself, and the writer writes `folds` from the matches (`IrDocumentFolds`); two different folds under one name are refused when written |
| a combined field with neither side | refuses it (`sides`: at least one property) | can't be built: `IrFieldSides` is the baseline's side alone, the candidate's alone or both ([decision 0165](0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md)) |
| an object that names some of its result sets and not others | refuses it (named all or none) | refused when written |
| a field that is `unnamed` outside a rowset's row | can't say it | refused by the reader only (a gap) |
| an `OUTPUT` or table-valued parameter's `refusesNull` or `acceptedBecause` | refuses it (`output` true, or `tableType` given, with neither), since 4 Dec 2026 | can't be built: only an input parameter holds a NULL argument (`IrPassing`: `IrPassedIn`, `IrPassedOut`, `IrPassedTable`) |
| an `OUTPUT` table-valued parameter, which SQL Server can't declare (error 352) | refuses it (`tableType` given with `output` true), since 4 Dec 2026 | can't be built: `IrPassing` is one of the three |

`IrRecordRulesTests` builds each state that can still be built and sees it refused by the check when the file is written. A
state that can't be built is shown not compiling: a parameter's NULL argument's and how it is passed by `NullArgumentTypeTests`,
a combined field's sides' by `IrFieldSidesTypeTests`.

Until 4 Dec 2026 the schema allowed all of the last two rows, so the check would have passed a document built so. Of them, only
`refusesNull` on an `OUTPUT` or table-valued parameter was the reader's alone to refuse; the reader read `acceptedBecause` on one,
as a claim no inference made, and read an `OUTPUT` table-valued parameter. So the schema was tightened in place for the first, to
refuse what the reader already refused, and the reader and the schema were tightened together for the other two. The schemas are
the current version's and 0.46's, which the check uses for a document labelled 0.46 ([`schemas/ir/README.md`](../../schemas/ir/README.md)).
Tightening the reader too is allowed only because no document haruspex wrote holds either and no release has carried a reader
that read them ([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)).
`IrReaderSchemaAgreementTests` holds the reader and both schemas to each.

## What this leaves for later

Types that can't hold an invalid value, so that one can't be built at all, are written by hand, not generated from the schemas
([decision 0165](0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md)): a rule within a value held by a
checked constructor, a rule across properties by a closed hierarchy whose cases each hold an allowed combination. The check here
stays as the backstop for every rule a type doesn't hold. Each change that removes a row of the table above by type rewrites its
"So" to "can't be built" and removes what the writer refused for it; 0165 gives their order.

The list of files is the first built so: its paths are held by `OutputPath` and the list by `FilesList`, so a list its schema
refuses can't be built, and the check has nothing left to find in it but what a type might miss later.

A parameter's NULL argument is the second: `IrNullArgument` is untested, accepted with why or refused with what refuses it, so the
table's first two rows can't be built, and `IrJsonWriter.Write` no longer checks them. The table's third row, a refused default
on a parameter with no default, crosses the parameter and its NULL argument and stays with this check (0165, choice 4). A
combined field's sides are the third: `IrFieldSides` is the baseline's side alone, the candidate's alone or both, so a combined
field with neither side can't be built. How a parameter is passed is the fourth: `IrPassing` is input with its NULL argument,
`OUTPUT` or table-valued, so neither an `OUTPUT` nor a table-valued parameter holds a NULL argument, which inference never
tests for either, and no parameter is both, which SQL Server can't declare. The reader refuses each, the server's error named.

**Amended** (4 Dec 2026). A fifth file is checked: what `haruspex explain --json` writes to standard output, against
`schemas/haruspex.explain.schema.json`, new with this amendment, which each document names in `$schema` as the report names its
own ([decision 0121](0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md)). It had no schema, and its `version`, 1,
was called provisional until 1.0; it is now versioned as the report is, so a property may be added without a new version, and one
is removed, renamed or given another meaning only with a new one. It is always one document: the key without a name of a row whose
several columns have none, which wrote a document for each column, now writes one whose `fields` are those columns, settled now
since no release has carried the format ([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)). A
document that breaks its schema is refused as the report is: HAR6045, exit code 3, and nothing written to standard output.
`CheckedWritesTests` holds `ExplainWriter.Json` to
the check as it holds `JsonReport.Write`, and `ExplainSchemaTests` checks every document `explain` writes for every fixture, alone
and combined, in both validators.

**In the code:** `HaruspexSchema` and `Conformance` in `src/Haruspex.Schemas`; `OwnSchemas` in `src/Haruspex.Cli`, and the checks in
`Generate`, `Init`, `JsonReport` and `ExplainWriter`; `HaruspexSchemaTests`, `OwnSchemasTests`, `CheckedWritesTests`,
`ExplainSchemaTests`, and the fence in `ArchitectureTests`.
