# From 1.0 a minor version of the IR only adds

**Date:** 4 Dec 2026

**Decision.** The IR's versions from 1.0 follow five rules.

- **1.0 is a rename, and older labels are still read.** At 1.0 every document is written `1.0`, whatever it holds: the format as
  it stands then, under a new name. The 1.0 reader also reads every 0.x label from 0.46 on, since each document of one is a 1.0
  document that means the same ([decision 0024](0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)'s
  test, which labelling by content already passes). After 1.0 a version is labelled by content again: a version that adds
  something labels only the documents that hold it.
- **A minor version only adds.** A minor version (1.1, 1.2) may add an optional property, or a new value or case of an existing
  one, which a document may lack. A document that holds nothing it added keeps the older label, so an older reader still reads it.
  A minor version never removes or renames anything, makes an optional property required, changes what an existing property
  or value means, or lets an existing property hold a value it couldn't before in a way an older reader would misread. Each of
  those is 2.0.
- **An older reader refuses a newer label.** A reader refuses a document whose label is newer than every version it reads, by the
  label's path (`$.irVersion`), before it reads anything else in the document, and never skips what it doesn't know. Its message
  names the document's label, which is the version the document needs, and the versions the reader reads.
- **A released schema file changes only in its `$id`, or to refuse what every released reader of its version refuses.** A fix to
  a released schema is otherwise a new label. A file's `$id` may change, as every file's did for [decision
  0121](0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md), since it says where the file is found and states
  no rule. A file may also be tightened in place, so that it refuses a document every released reader of its version already
  refuses: then no document that any of those readers reads changes its verdict.
- **A correction to an inference rule doesn't move the IR's version.** The version is the format's, and the build that wrote a
  document says whose rules made its claims ([decision 0117](0117-an-ir-document-names-the-build-that-made-its-claims.md)), as
  since 0.30. [Decision 0169](0169-a-major-version-is-for-haruspex-s-own-choices-and-a-minor-one-for-the-claims.md) says how a
  release announces such a correction.

**Two kinds of tightening, kept apart.** The fourth rule allows a released schema to be tightened in place only where every
released reader of its version already refuses what it newly refuses. Before any release
[decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md) allows more: on 4 Dec 2026 `0.46.schema.json`
was tightened together with the reader, to refuse documents `main`'s reader had read, because no release had carried 0.46 and
haruspex had written no such document ([decision 0164](0164-every-file-haruspex-writes-is-checked-against-its-schema.md)). That
change rests on 0163, not on this decision, and once a version has been released it can't be made to its schema.

**Why an older reader refuses rather than skips.** Most formats let an older reader ignore a property it doesn't know, as
Protocol Buffers do. Here a new case can change what a claim means: a new reason a value may be null, say, or a property that
weakens what the others claim, as `itemsNullable` did. A reader that read past it would claim more than the document does, which
breaks the soundness rule ([decision 0002](0002-unknown-with-a-reason-never-a-guess.md)). So the refusal isn't caution: it is
the only reading that never claims more than the file. Labelling by content keeps its cost low, since only a document that holds
something new carries the newer label.

**Context.** The IR was reset at 0.46 before any release
([decision 0162](0162-the-ir-is-reset-at-0-46-and-read-alone.md)), and labelled by content since: 0.47 labels only a document in
which a side says `optional` ([decision 0166](0166-a-side-may-say-optional.md)). Decision 0024 left open which additions a 1.0
reader may skip. 1.0 is due on 29 January 2027, and a team that runs `check --baseline` checks against an IR written months
earlier, perhaps by a 0.x release, so what 1.0 reads decides whether that baseline still works on the day 1.0 is released.

**Alternatives.**
- *A second reset at 1.0*: tidy names and shapes once more, and read `1.0` alone. It is the last cheap chance to change a name,
  but it refuses the baseline of every early adopter on the day 1.0 asks them to trust the format. Any tidying is better done in a
  0.x release before 1.0, which decision 0163 already allows.
- *Keep labelling by content through 1.0*, with no `1.0` label as such. A 1.0 user's file would say `0.46` and read as old or
  wrong, and "IR 1.0" in the documentation would match no file.
- *Let a minor version change a meaning where it only weakens a claim.* A reader that missed the change would then claim too
  much.
- *Move the IR's version with every correction to a rule.* Every older baseline would be refused at each release, which is the
  case `check --baseline` can least afford, and files written before and after a fix within one version would still share a label
  (decision 0117).

**Reason.** 1.0 is a promise to readers of the file, and the cheapest one that keeps it: every file a 1.0 user writes says
`1.0`, every baseline from a 0.x release since the reset still reads, and nothing a reader reads ever means more than it said.

**Tests.** The rules that hold today are tested. Labelled by content: `IrVersionTests`'
`An_older_readable_version_s_file_passes_the_current_version_s_schema` and
`A_readable_version_s_file_is_read_and_writes_back_byte_for_byte` for the file of each version the reader reads, and, for every
fixture's committed IR, each labelled 0.46, `IrJsonSchemaTests`' `Every_committed_ir_file_passes_the_schema` against the current
label's schema and `IrRoundTripTests`' `A_committed_ir_file_reads_and_writes_back_byte_for_byte`. Labels checked first:
`IrVersionTests`' `A_newer_label_is_refused_by_its_path_before_anything_else_is_read`, for 0.48, 1.0 and 2.0, and
`An_older_version_s_file_is_refused_with_a_message_to_write_it_again`. The `1.0` label itself is written in the 1.0 release.

**See also:** the IR's [specification](../../src/Haruspex.Ir/README.md), "Conformance"; [`schemas/ir`](../../schemas/ir/README.md);
[versioning](../versioning.md), for a user.
