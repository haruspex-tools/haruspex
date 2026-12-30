# The IR is reset at 0.46 and read alone

**Date:** 1 Dec 2026

**Decision.** The IR's format is frozen before haruspex's first release under one new label, 0.46, and its reader reads 0.46 alone.
At the reset `IrDocument.CurrentVersion` is `0.46` and `IrDocument.ReadableVersions` lists it alone. Every document is written as 0.46, whatever it
holds, and a document of any other version is refused before anything else in it is read, with a message that names its version
and says to write the file again from its source with `haruspex generate`. Nothing is migrated.

What the format claims doesn't change at the reset. Every claim a 0.45 document makes, a 0.46 document of the same source makes, in
the new shape; what changes is the label, the names of some fields and values, where some rules live, and what the specification
promises a reader.

The labels from 0.23 to 0.45 were chosen by what a document held, so that an older reader went on reading a document that used
nothing newer ([decision 0024](0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)). Each needed a rule in
the reader ("a document labelled 0.27 holds a binary value, and one labelled earlier holds none"), a branch in the schema, a test and
a sentence in the specification. With one label, those rules go: what is left are the rules that hold of a document whatever it
holds, such as that a claim on a declared column names a column the document declares, that `null-accepted` is a parameter's reason
alone, that only a combined document has a field's `sides` or a `not-in-both` result, and that a document naming its baseline's
writer names its own.

**After 0.46, a version is labelled by content.** A version that adds something a document may lack labels only the documents that
hold it; a document that holds nothing it added is written with the earlier label, and a reader reads every older version whose
every document means the same in its own. That is decision 0024's rule, which the reset doesn't change for what comes after it:
it settles, for 0.x, what that decision's last paragraph left open for 1.0. A released reader then goes on reading every document
that uses nothing newer than it knows.

**Amended 4 Dec 2026.** [Decision 0168](0168-from-1-0-a-minor-version-of-the-ir-only-adds.md) settles the rest for 1.0: every
document is written `1.0`, the 1.0 reader still reads every 0.x label from 0.46 on, and labelling by content resumes after 1.0,
a minor version only adding.

**Never `0.1`.** `tests/ir-versions/0.1.ir.json` is a document of 9 Nov 2026, which means something else: a reader that took it for a
document of the reset would read old claims under a new label, the one thing decision 0024 forbids. 0.46 has never labelled a
document before.

**Where the old files go.** The files of 0.1 to 0.45 in `tests/ir-versions` stay as history the reader refuses, each tested to be
refused with the message to write it again. The schemas of 0.29 to 0.45 in `schemas/ir` stay on `main`, since the site serves each at
its address ([decision 0121](0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md)); `schemas/ir/0.46.schema.json` is
generated from the model, as the current version's schema always is.

**The format changes made with it.** Each changes a name, a shape or where a rule is checked, and no claim:

- *A set's name may be `output` or `returnValue`.* They are the keys the `mssql` emitter's functions return beside the sets, so
  that emitter refuses a set of either name (HAR5203), as it refuses `__proto__`; the format allows any identifier, as a front end
  or emitter of another driver would need.
- *Two ways a result may not arrive, in two fields.* `mayBeAbsent` with `absentBecause` held both a set that arrives with no value
  (`no-rows`, a `FOR JSON` over no rows) and one that may be missing, so that the sets after it arrive in its place (`not-run`,
  `not-in-both`), and the claim between them was in the reason, which only explains. They differ for a reader that counts the sets,
  as the `mssql` emitter's functions do. Now `mayBeAbsent` and `absentBecause` hold `no-rows` alone, and `mayBeMissing` with
  `missingBecause` the rest; a declared absence (`declared`), which doesn't say how, is the wider claim, missing. A reader refuses a
  rule in the other list. `check` reports a change of either (`became-may-be-missing` and `became-always-returned` beside the two it
  had), where a change from one to the other was reported as no change of claim. The readers that counted the sets by the rule now
  read `mayBeMissing`; those that took any reason alike read both (`IrResult.MayBeAbsentOrMissing`).
- *A parameter's NULL fields are named for what they claim.* On a field `nullable` is always written and claims a value out; on
  a parameter it was optional, its absence saying nothing, and only `false` claimed anything. So `nullable` false with `refusedBy`
  is `refusesNull` true with `refusedBy`; `nullable` true with `nullableBecause` is `acceptedBecause` alone, which explains and claims
  nothing its absence doesn't; and `defaultNull`, which named an incidental fact where the claim is that leaving the parameter out
  fails, is `defaultRefused`. No field of a parameter keeps the word `nullable`, so no reader takes a missing one for `false`.
  `check` reports `parameter-refuses-null-changed` for what was `parameter-nullability-changed`, its before and after the new flag;
  `explain`'s JSON, whose vocabulary is the IR's, follows; and the C# members are `IrParameter.RefusesNull`,
  `IrParameter.AcceptedBecause` and `IrParameter.DefaultRefused`.
- *The declarations under one key.* `columns`, `endpoints`, `parameters` and `functions` share one shape and were four top-level
  keys, three of which name other parts too: an object's `parameters`, a table type's `columns`, the type owner `function`. They
  are now under `declarations`, each list as it was, left out when nothing is declared; the model follows
  (`IrDocument.Declarations`, an `IrDeclarations`). The config file's override settings (`column-json` and the rest) keep their
  names, since each names which list its `via` points into. `check` still names a changed declaration as the config file does
  (`columns["sales.orders.settings"]`).
- *A maximum in code points from a type.* The specification said only a declaration gives a maximum length in `code-points`; it
  now allows a type whose own maximum its engine counts in code points too. No SQL Server type does, so nothing haruspex writes
  changes; a front end for another engine needs it, and a reader test holds the reader to it.
- *Every value in kebab case.* The presence `omittedWhenNull` is `omitted-when-null` and the cardinality `atMostOne` is
  `at-most-one`, as every other value of the format is written (`nullable-column`, `single-byte`). The property key `tableType`, an
  identity's owner, stays: it sits among the camel-case keys of an identity, as a key rather than a value. The reason page
  `reasons/atMostOne` moves to `reasons/at-most-one`, which generated files and `explain` link to.

**`source.writtenBy` may be left out.** Every document the command line writes names the build that wrote it, as from 0.30. A
document a program writes through the library may name none; under labels such a document was given an older label, and with one
label it is a 0.46 document without a writer. A baseline read from one is warned of, as before (HAR6043).

**Context.** 23 labels in a month of work before any release, each a feature: 0.23 to 0.45 were all readable, and the reader and
the schema carried a rule for each, while every document the command line writes was 0.30 or later. No released reader exists that
would have to go on reading the older files, and the specification already promised no migration. An audit of the IR before the first
release recommended the reset and named the format changes to make with it, so that the snapshots change once; the maintainer
accepted every recommendation, and chose 0.46 as the label.

**Alternatives.**
- *Keep reading 0.23 to 0.45.* Each label's rule stays in the reader, the schema and the specification forever, for files no released
  reader wrote.
- *Reset at `1.0`.* A 1.0 says the format is stable, which a pre-release tool can't yet promise; 0.46 says only that the format moved.
- *Reset at `0.1`.* An old 0.1 document exists, with other claims (above).

**Reason.** Regenerating is cheap and always right; the files of earlier labels are build outputs of a tool not yet released. One
label makes every rule of the reader hold of every document, and leaves labelling by content for what is added after it, where it
spares a released reader's users a rewrite.

**See also:** [The IR as a contract](../internals/10-the-ir-as-a-contract.md); the IR's
[specification](../../src/Haruspex.Ir/README.md), "Changelog".
