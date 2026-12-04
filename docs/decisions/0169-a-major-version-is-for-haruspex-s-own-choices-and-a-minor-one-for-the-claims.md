# A major version is for haruspex's own choices, and a minor one for the claims

**Date:** 4 Dec 2026

**Decision.** From 1.0, haruspex's version number says what an upgrade may change in what a team's code compiles against.

- **A major version** for a change to anything haruspex chose that a consumer depends on: an exported name or the module layout,
  what an emitter writes for the same claim, a removed option, exit code or diagnostic (after the warnings that precede a
  removal), or a change to the IR outside the rule of
  [decision 0168](0168-from-1-0-a-minor-version-of-the-ir-only-adds.md).
- **A minor version** for any change to the claims, in either direction: a correction that makes a claim weaker because the old
  one was false (a field becomes nullable), or a new rule that proves more (a field becomes never null, a value set appears). A
  correction is never held back for a major version.
- **A patch version** only where no generated output changes for any source, apart from the build the IR names
  (`source.writtenBy`, [decision 0117](0117-an-ir-document-names-the-build-that-made-its-claims.md)), which records where the
  claims came from and is not a claim. The generated code names the IR's label, never the build
  (`GeneratedBuildTests`).

An addition to the IR within decision 0168's rule changes the output, so it ships in a minor version, never a patch, and isn't a
major one.

Every release's notes have a **"Type changes" section**: each rule that changed, which way, why, and an invented example. They
also say to run `haruspex check --baseline <the IR from your last generate>` before taking the new types, which reports, for the
team's own database, every field that changes and whether the running application still fits.

A **release ledger** makes each change to the claims visible before a release ships: each release's fixture IRs are kept, a CI
step runs `check --baseline` of every fixture's new IR against the last release's, and any change fails the step unless the
release notes' "Type changes" section names its rule. It needs a release to compare against, so it is built with or after 0.1.

**Context.** A team's code compiles against the Zod, JSON Schema and `mssql` module haruspex writes. Those change in two ways:
by haruspex's own choices (names, layout, the shape an emitter writes, options, codes), and by the claims, which change when a
rule is corrected or a new rule proves more. A field becoming nullable breaks a consumer's code even when it fixes a false claim,
and any change to an inference rule can do that.

The IR draws the same line ([decision 0168](0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)): the IR's version is the
format's, and a correction to a rule doesn't move it, since the build that wrote a document says whose rules made its claims
([decision 0117](0117-an-ir-document-names-the-build-that-made-its-claims.md)).

**Alternatives.**
- *Strict: any change to generated output that can break a consumer is a major version.* Every correction that widens a type
  would wait for a major version or force one. Holding back a fix that stops a false claim goes against the soundness rule
  ([decision 0002](0002-unknown-with-a-reason-never-a-guess.md)), and frequent major versions would make the number mean nothing.
- *Corrections behind a flag until the next major version.* The default would go on making a claim known to be false, which the
  soundness rule rules out.

**Reason.** The format and the names are haruspex's promise, and the claims are the truth about the database as well as the
rules can prove it. A team can hold haruspex to the first; the second can only be reported, so every release reports it, by rule
and direction, and `check --baseline` shows what it means for the team's own database.

**See also:** [versioning](../versioning.md), for a user; [decision 0036](0036-diagnostics-have-stable-codes.md), on what a stable
diagnostic code is.
