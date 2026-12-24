# The IR's JSON Schema, one file per version

Each file here is the JSON Schema of an IR file, `haruspex.ir.json`, named for the IR version whose reader it describes
(`0.46.schema.json`). Its `$id` is its own address, `https://haruspex.tools/schemas/ir/<version>.schema.json`,
so a file checked against it is checked against what that version's reader reads, whatever `main` holds later. A schema allows
in `irVersion` every version its reader reads: up to 0.45, the current one and the older ones whose documents mean the same
([decision 0024](../../docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)); 0.46's,
0.46 alone, since the format was reset there and its reader reads no other
([decision 0162](../../docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md)); 0.47's, 0.46 and 0.47, each held to what
its document holds ([decision 0166](../../docs/decisions/0166-a-side-may-say-optional.md)); 0.48's, 0.46, 0.47 and 0.48, the
last only for a document that holds a user type's definition
([decision 0170](../../docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md)); 0.49's,
0.46 to 0.49, the last only for a document in which a parameter's JSON is inferred from what the procedure reads, or says why it
isn't ([decision 0181](../../docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)), a number is
whole ([decision 0190](../../docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)), has a step
([decision 0194](../../docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md)), or a value or a result is unknown
because the database refuses its SQL ([decision 0247](../../docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md)). 0.49 is
provisional until the maintainer settles it at the merge. Each IR haruspex writes is checked
against the schema of the document's own label, so a document labelled 0.46 is checked against `0.46.schema.json`.

- **The current version's file** is generated from the model by `IrJsonSchema` and never edited by hand
  ([decision 0023](../../docs/decisions/0023-the-ir-schema-is-generated-from-the-model.md)). `IrJsonSchemaTests` fails when it
  is not what the generator writes; rewrite it with `HARUSPEX_ACCEPT=1 dotnet test --filter IrJsonSchemaTests`.
- **A correction within a version** (a rule the schema could state and didn't) changes in place the file of every version whose
  reader reads documents the rule is about, the current version's through the generator and an older one's by hand, and only
  ever refuses what that version's reader already refused. Once a version is released, its file changes only to refuse what
  every released reader of its version refuses
  ([decision 0168](../../docs/decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)); any other fix to it is a new
  label. So a correction changes no document any of those readers reads, and a program that checks against the file loses
  nothing it could read. The write-time check uses the schema of a document's own label, so a
  correction left out of an older version's file would leave the rule unchecked for that version's documents. A file is never
  loosened in place, and no rule a reader doesn't hold is added to one. The one exception is a version that no release has
  carried. Its reader and its schema may be tightened together, to refuse a document that reader read, when haruspex has written
  no such document ([decision 0163](../../docs/decisions/0163-what-no-release-has-carried-changes-without-compatibility.md)).
  That was done for 0.46 and 0.47 on 4 Dec 2026: `acceptedBecause` on an `OUTPUT` or table-valued parameter, and an `OUTPUT`
  table-valued parameter ([decision 0164](../../docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md)).
  It rests on 0163 alone, and can't be done to a released version's file. On 14 Dec 2026 0.46's to 0.49's readers were tightened to
  what these files or the IR README already said (an empty map of definitions, an endpoint's method, `null-accepted` in a side, an
  assembly the document doesn't hold), and these files to what the readers already refused (`null-accepted` anywhere but a
  parameter, a table type's row with a field that is neither a scalar nor JSON text, and in 0.49's `mayBeRequired` and
  `itemsMayBeNonNull` where they say nothing). The rule on assemblies is in 0.48's and 0.49's where it can be stated: `clrTypes`
  and `assemblies` are given together. No release carried any of the four.
  `IrReaderSchemaAgreementTests` holds 0.46's file to give every broken 0.46 document the current schema's verdict.
- **An older version's file** stays as it was when its version was current, but for such corrections. The generator writes only the current version's,
  so when the version moves on, the file of the version left is kept and a new one is written beside it, as
  [`tests/ir-versions`](../../tests/ir-versions/README.md) keeps a file of every version. `IrJsonSchemaTests` checks that each
  still validates that version's file there. The first version kept this way is 0.29. The files of versions no reader reads,
  up to 0.45, aren't corrected, since the reader refuses every document of theirs: only their `$id` has changed since, every
  file's moved from GitHub to haruspex.tools together, because the site serves each of them and an `$id` is where a file is
  found, not a rule it states ([decision 0121](../../docs/decisions/0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md)).

To check a file, use the schema of the version of haruspex that will read it: a program that pins a release checks against
that release's version. The format itself is specified in [the IR README](../../src/Haruspex.Ir/README.md).
